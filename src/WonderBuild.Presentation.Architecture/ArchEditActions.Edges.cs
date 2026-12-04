using System;
using System.Linq;
using WonderBuild.Architecture;

namespace WonderBuild.Presentation.Architecture;

/// <summary>
/// Hand corrections of a Level 1 flow's transitions, made from a selected edge: its label, whether it is an error path,
/// whether it runs in parallel, or removing it. Each marks the flow so an Update keeps the correction (<see cref="ArchStepEdge.IsUserEdited"/>,
/// <see cref="ArchLevel1Graph.RemovedEdgeKeys"/>).
/// </summary>
internal sealed partial class ArchEditActions
{
    /// <summary>The shown flow's transition with <paramref name="edgeId"/> (a <c>flow:</c> id) and its subsystem.</summary>
    public (ArchSubsystemNode Subsystem, ArchStepEdge Edge)? FindFlowEdge(string edgeId)
    {
        if (_store.Current is not { } arch || !ArchEdgeIds.TryParseFlow(edgeId, out string stepEdgeId)) return null;
        if (ArchRecordQueries.FindSubsystem(arch, _view.ActiveSubsystemId) is not { Level1Graph: { } l1 } sub) return null;
        var edge = l1.Edges.FirstOrDefault(e => string.Equals(e.Id, stepEdgeId, StringComparison.OrdinalIgnoreCase));
        return edge == null ? null : (sub, edge);
    }

    /// <summary>Renames the transition's condition label; empty clears it.</summary>
    public void SetFlowEdgeLabel(string edgeId, string? label)
    {
        string? text = string.IsNullOrWhiteSpace(label) ? null : label.Trim();
        if (UpdateFlowEdge(edgeId, e => string.Equals(e.ConditionLabel, text, StringComparison.Ordinal)
                ? null
                : e with { ConditionLabel = text, IsUserEdited = true }))
        {
            _view.StatusMessage = text == null ? "Label removed." : $"Label set to \"{text}\".";
        }
    }

    /// <summary>Flips whether the transition is taken only on failure.</summary>
    public void ToggleFlowEdgeErrorBranch(string edgeId)
    {
        // A pair has at most one edge per branch: toggling onto the branch the pair already has would make two.
        if (FindFlowEdge(edgeId) is { } found &&
            found.Subsystem.Level1Graph?.Edges.Any(e => !ReferenceEquals(e, found.Edge) &&
                                                         string.Equals(e.PairKey, found.Edge.PairKey, StringComparison.OrdinalIgnoreCase) &&
                                                         e.IsErrorBranch != found.Edge.IsErrorBranch) == true)
        {
            _view.StatusMessage = found.Edge.IsErrorBranch
                ? "This transition already has a normal path; edit or delete that one instead."
                : "This transition already has an error path; edit or delete that one instead.";
            return;
        }
        bool nowError = false;
        if (UpdateFlowEdge(edgeId, e =>
            {
                nowError = !e.IsErrorBranch;
                return e with { IsErrorBranch = nowError, IsUserEdited = true };
            }))
        {
            _view.StatusMessage = nowError ? "Marked as an error path." : "Marked as a normal path.";
        }
    }

    /// <summary>Flips whether the transition runs in parallel (the source does not wait for it).</summary>
    public void ToggleFlowEdgeParallel(string edgeId)
    {
        bool nowParallel = false;
        if (UpdateFlowEdge(edgeId, e =>
            {
                nowParallel = !e.IsParallel;
                return e with { IsParallel = nowParallel, IsUserEdited = true };
            }))
        {
            _view.StatusMessage = nowParallel ? "Marked as running in parallel." : "Marked as waited for.";
        }
    }

    /// <summary>Removes the transition; an Update does not bring it back.</summary>
    public const string RemoveEdgeLabel = "Remove edge";

    /// <summary>
    /// What Remove edge would delete, for its confirmation (title, message); null when the edge is gone or the map is
    /// off. It cannot be undone: the pair stays in RemovedEdgeKeys through every Update.
    /// </summary>
    public (string Title, string Message)? DescribeEdgeRemoval(string edgeId)
    {
        if (!_view.IsArchitectureDagEnabled || FindFlowEdge(edgeId) is not { } found) return null;
        var steps = found.Subsystem.Level1Graph?.Steps;
        string Title(string stepId) =>
            steps?.FirstOrDefault(s => string.Equals(s.Id, stepId, StringComparison.OrdinalIgnoreCase))?.Title ?? stepId;
        string transition = $"{Title(found.Edge.SourceStepId)} → {Title(found.Edge.TargetStepId)}";
        return (RemoveEdgeLabel,
            $"Remove the transition {transition}?\n\nAn Update does not bring it back, and nothing here restores it.");
    }

    /// <summary>Remove edge (0 tok), once confirmed; true when it was removed.</summary>
    public bool DeleteFlowEdge(string edgeId)
    {
        if (!_view.IsArchitectureDagEnabled || FindFlowEdge(edgeId) is not { } found) return false;
        string subId = found.Subsystem.Id;
        string stepEdgeId = found.Edge.Id;
        string pair = found.Edge.PairKey;
        string branch = found.Edge.BranchKey;

        _store.Commit(current =>
        {
            if (current == null || ArchRecordQueries.FindSubsystem(current, subId) is not { Level1Graph: { } l1 }) return current;
            var edges = l1.Edges.Where(e => !string.Equals(e.Id, stepEdgeId, StringComparison.OrdinalIgnoreCase)).ToList();
            if (edges.Count == l1.Edges.Count) return current;
            // The pair keeps its other branch: only this branch is remembered as deleted, so an Update keeps the other.
            bool otherBranchStays = edges.Any(e => string.Equals(e.PairKey, pair, StringComparison.OrdinalIgnoreCase));
            var removed = (l1.RemovedEdgeKeys ?? Array.Empty<string>()).Append(otherBranchStays ? branch : pair).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            return ArchRecordQueries.WithLevel1Graph(current, subId, l1 with { Edges = edges, RemovedEdgeKeys = removed });
        });
        _view.StatusMessage = "Edge removed; an Update keeps it out.";
        return true;
    }

    /// <summary>Replaces the transition with <paramref name="change"/>'s result (null: nothing to change). True when saved.</summary>
    private bool UpdateFlowEdge(string edgeId, Func<ArchStepEdge, ArchStepEdge?> change)
    {
        if (!_view.IsArchitectureDagEnabled || FindFlowEdge(edgeId) is not { } found) return false;
        string subId = found.Subsystem.Id;
        string stepEdgeId = found.Edge.Id;
        bool changed = false;

        _store.Commit(current =>
        {
            if (current == null || ArchRecordQueries.FindSubsystem(current, subId) is not { Level1Graph: { } l1 }) return current;
            var edges = l1.Edges.Select(e =>
            {
                if (!string.Equals(e.Id, stepEdgeId, StringComparison.OrdinalIgnoreCase) || change(e) is not { } updated) return e;
                changed = true;
                return updated;
            }).ToList();
            return changed ? ArchRecordQueries.WithLevel1Graph(current, subId, l1 with { Edges = edges }) : current;
        });
        return changed;
    }
}
