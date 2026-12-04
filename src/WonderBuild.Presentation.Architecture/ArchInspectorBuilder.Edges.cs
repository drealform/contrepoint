using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using WonderBuild.Architecture;
using WonderBuild.Architecture.Anchors;
using WonderBuild.Architecture.Level0;
using WonderBuild.Presentation.Common;

namespace WonderBuild.Presentation.Architecture;

/// <summary>
/// The inspector of a selected edge: a Level 0 dependency (why it exists: its references and the types it uses), a
/// divergence (what to do about it), or a Level 1 transition (where the call is; hand corrections). The actions are
/// also the edge's right-click menu.
/// </summary>
internal sealed partial class ArchInspectorBuilder
{
    private const int MaxTypesShown = 12;

    public ArchInspectorModel BuildEdge(string edgeId) => WithMapHeading(BuildEdgeCore(edgeId));

    private ArchInspectorModel BuildEdgeCore(string edgeId)
    {
        if (_store.Current is not { } arch) return BuildOverview(null);
        if (edgeId.StartsWith(ArchEdgeIds.FlowPrefix, StringComparison.Ordinal)) return BuildFlowEdge(arch, edgeId) ?? BuildOverview(arch);
        if (edgeId.StartsWith(ArchEdgeIds.DivergencePrefix, StringComparison.Ordinal)) return BuildDivergenceEdge(arch, edgeId) ?? BuildOverview(arch);
        return BuildDependencyEdge(arch, edgeId) ?? BuildOverview(arch);
    }

    // ------------------------------------------------------------------ Level 0 dependency

    private ArchInspectorModel? BuildDependencyEdge(WorkspaceArchitectureRecord arch, string edgeId)
    {
        if (!ArchEdgeIds.TryParseDependency(edgeId, out string sourceId, out string targetId)) return null;

        // A group card's edge stands for every member dependency between the two ends.
        var groupOfMember = ArchSubsystemGrouping.GroupOfMember(ArchSubsystemGrouping.EffectiveGroups(arch));
        bool Ends(ArchSubsystemEdge e, string end, string id) =>
            string.Equals(id, end, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(ArchSubsystemGrouping.NodeOf(id, groupOfMember), end, StringComparison.OrdinalIgnoreCase);
        var members = arch.SubsystemEdges.Where(e => Ends(e, sourceId, e.SourceId) && Ends(e, targetId, e.TargetId)).ToList();
        if (members.Count == 0) return null;

        bool aggregated = members.Count > 1 || !string.Equals(members[0].SourceId, sourceId, StringComparison.OrdinalIgnoreCase) ||
                          !string.Equals(members[0].TargetId, targetId, StringComparison.OrdinalIgnoreCase);
        int references = members.Sum(e => e.ReferenceCount);
        string sourceTitle = ArchRecordQueries.TitleOf(arch, sourceId), targetTitle = ArchRecordQueries.TitleOf(arch, targetId);

        var details = new List<string>();
        if (references > 0) details.Add($"{ArchGraphProjector.Plural(references, "reference")} from {sourceTitle} to {targetTitle}.");
        if (aggregated) details.Add($"Across {ArchGraphProjector.Plural(members.Count, "project dependency", "project dependencies")}.");
        bool ruled = !aggregated && ArchForbiddenEdges.IsForbidden(arch, sourceId, targetId);
        if (ruled) details.Add($"Marked to avoid: {sourceTitle} should not depend on {targetTitle}.");

        var sections = new List<ArchInspectorSection>();
        var types = members.SelectMany(e => e.ReferencedContracts ?? Array.Empty<string>())
            .Where(t => !string.IsNullOrWhiteSpace(t))
            .Distinct(StringComparer.Ordinal)
            .ToList();
        if (types.Count > 0)
        {
            var links = types.Take(MaxTypesShown).Select(type =>
            {
                string? file = _connections.FileOfType(type);
                return new ArchInspectorLink(
                    type,
                    file == null ? "declared in more than one file, or not in the outline" : Path.GetFileName(file),
                    file == null ? null : new AsyncRelayCommand(() => _actions.LocateAnchorAsync(file, type)));
            }).ToList();
            string note = types.Count > MaxTypesShown
                ? $"The types {targetTitle} provides that {sourceTitle} uses. +{types.Count - MaxTypesShown} more."
                : $"The types {targetTitle} provides that {sourceTitle} uses.";
            sections.Add(new ArchInspectorSection("Types it uses", links, note));
        }
        if (aggregated)
        {
            var pairs = members
                .OrderByDescending(e => e.ReferenceCount)
                .Take(MaxTypesShown)
                .Select(e => new ArchInspectorLink(
                    $"{ArchRecordQueries.TitleOf(arch, e.SourceId)} → {ArchRecordQueries.TitleOf(arch, e.TargetId)}",
                    e.ReferenceCount > 0 ? ArchGraphProjector.Plural(e.ReferenceCount, "reference") : "no references left",
                    null))
                .ToList();
            sections.Add(new ArchInspectorSection("Project dependencies", pairs, "Open a group to act on one of them."));
        }

        var actions = new List<ArchActionItem>();
        bool realPair = !aggregated &&
                        ArchRecordQueries.FindSubsystem(arch, sourceId) != null &&
                        ArchRecordQueries.FindSubsystem(arch, targetId) != null;
        if (realPair && !ruled)
        {
            actions.Add(new ArchActionItem("Avoid this dependency", new RelayCommand(() => _actions.ForbidEdge(sourceId, targetId)),
                "Marks it as one to avoid: plans and code generation prefer not to add to it (a hint, never a block).") { Section = ArchActionSection.Rules });
        }
        if (ruled) actions.Add(_issues.UnforbidAction(ArchForbiddenEdges.Key(sourceId, targetId)));
        actions.Add(new ArchActionItem("Ask about it", new RelayCommand(() => _actions.RequestQuickAsk(edgeId)),
            "Opens Quick Ask about why these two depend on each other.") { Section = ArchActionSection.NextRun });

        return new ArchInspectorModel
        {
            NodeId = edgeId,
            KindLabel = "Dependency",
            Title = $"{sourceTitle} → {targetTitle}",
            Subtitle = aggregated ? "Dependencies between groups" : "Code dependency in the map",
            Details = details,
            Actions = actions,
            Sections = sections
        };
    }

    // ------------------------------------------------------------------ Divergence

    private ArchInspectorModel? BuildDivergenceEdge(WorkspaceArchitectureRecord arch, string edgeId)
    {
        if (!ArchEdgeIds.TryParseDivergence(edgeId, out string level, out string edgeKey)) return null;
        var div = _view.ActiveDivergences.FirstOrDefault(d =>
            string.Equals(d.Level, level, StringComparison.OrdinalIgnoreCase) && string.Equals(d.EdgeKey, edgeKey, StringComparison.OrdinalIgnoreCase));
        int arrow = edgeKey.IndexOf("->", StringComparison.Ordinal);
        string sourceId = edgeKey[..arrow], targetId = edgeKey[(arrow + 2)..];
        string title = $"{ArchRecordQueries.TitleOf(arch, sourceId)} → {ArchRecordQueries.TitleOf(arch, targetId)}";

        if (div == null)
        {
            // A group card's edge stands for divergences of its members: they are acted on inside the group.
            return new ArchInspectorModel
            {
                NodeId = edgeId,
                KindLabel = "Hint",
                Title = title,
                Subtitle = "Between groups",
                Details = new[] { "Code dependencies between these groups that the map does not have. Open a group to act on each." },
                Actions = new[] { new ArchActionItem("Ask about it", new RelayCommand(() => _actions.RequestQuickAsk(edgeId))) { Section = ArchActionSection.NextRun } }
            };
        }

        bool level0 = string.Equals(div.Level, "L0", StringComparison.OrdinalIgnoreCase);
        var details = new List<string> { div.Reason };
        if (!string.IsNullOrWhiteSpace(div.CallerFile))
        {
            string where = div.Line is > 0 ? $"{Path.GetFileName(div.CallerFile)}:{div.Line}" : Path.GetFileName(div.CallerFile!);
            details.Add(string.IsNullOrWhiteSpace(div.CallerSymbol) ? $"From {where}." : $"From {div.CallerSymbol} ({where}).");
        }

        var actions = _issues.DivergenceActions(div).ToList();
        actions.Add(new ArchActionItem("Ask about it", new RelayCommand(() => _actions.RequestQuickAsk(edgeId))) { Section = ArchActionSection.NextRun });
        return new ArchInspectorModel
        {
            NodeId = edgeId,
            KindLabel = "Hint",
            Title = title,
            Subtitle = div.IsForbidden ? "Dependency to avoid" : level0 ? "Dependency not in the map" : "Call not in the flow",
            Details = details,
            Actions = actions
        };
    }

    // ------------------------------------------------------------------ Level 1 transition

    private ArchInspectorModel? BuildFlowEdge(WorkspaceArchitectureRecord arch, string edgeId)
    {
        if (!ArchEdgeIds.TryParseFlow(edgeId, out string stepEdgeId) ||
            ArchRecordQueries.FindSubsystem(arch, _view.ActiveSubsystemId) is not { Level1Graph: { } l1 } sub)
        {
            return null;
        }
        var edge = l1.Edges.FirstOrDefault(e => string.Equals(e.Id, stepEdgeId, StringComparison.OrdinalIgnoreCase));
        if (edge == null) return null;

        string Title(string id) => l1.Steps.FirstOrDefault(s => string.Equals(s.Id, id, StringComparison.OrdinalIgnoreCase))?.Title ?? id;
        var details = new List<string>();
        if (!string.IsNullOrWhiteSpace(edge.ConditionLabel)) details.Add($"When: {edge.ConditionLabel}");
        if (edge.IsErrorBranch) details.Add("Taken only on failure (error or fallback path).");
        if (edge.IsParallel) details.Add("Runs in parallel: the step goes on without waiting for this one.");
        if (edge.IsUserEdited) details.Add("Corrected by you: an Update keeps your version.");

        var sections = new List<ArchInspectorSection>();
        var actions = new List<ArchActionItem>();
        {
            var sites = _connections.CallSites(sub, edge.SourceStepId, edge.TargetStepId);
            if (sites is { Count: > 0 })
            {
                var first = sites[0];
                actions.Add(new ArchActionItem("Open in editor", new AsyncRelayCommand(() => _actions.LocateAnchorAsync(first.File, first.Symbol)),
                    $"Opens {ArchSymbolUtilities.StripSignatureParameters(first.Symbol)}, which makes the call ({Path.GetFileName(first.File)}:{first.Line})."));
                var links = sites.Take(MaxTypesShown).Select(c =>
                {
                    string file = c.File, symbol = c.Symbol;
                    return new ArchInspectorLink(
                        ArchSymbolUtilities.StripSignatureParameters(symbol),
                        c.Line > 0 ? $"{Path.GetFileName(file)}:{c.Line}" : Path.GetFileName(file),
                        new AsyncRelayCommand(() => _actions.LocateAnchorAsync(file, symbol)));
                }).ToList();
                sections.Add(new ArchInspectorSection("Call sites", links, "From the editor's call data."));
            }
            else
            {
                sections.Add(new ArchInspectorSection("Call sites", Array.Empty<ArchInspectorLink>(), sites == null
                    ? "No call data for this flow yet: open it with the editor connected."
                    : "The editor's call data has no direct call for this transition."));
            }
        }

        actions.Add(new ArchActionItem("Edit label…", new RelayCommand(() => _actions.RequestEdgeLabelEdit(edgeId)),
            "Names when this transition happens (\"Encounter lost\"); an Update keeps your label.") { Section = ArchActionSection.Edit });
        actions.Add(new ArchActionItem(edge.IsErrorBranch ? "Mark as normal path" : "Mark as error path",
            new RelayCommand(() => _actions.ToggleFlowEdgeErrorBranch(edgeId))) { Section = ArchActionSection.Edit });
        actions.Add(new ArchActionItem(edge.IsParallel ? "Mark as waited for" : "Mark as parallel",
            new RelayCommand(() => _actions.ToggleFlowEdgeParallel(edgeId)),
            edge.IsParallel
                ? "The step waits for this one (an awaited or direct call); an Update keeps your choice."
                : "The step goes on without waiting for this one (fire-and-forget, an event, a fan-out); an Update keeps your choice.")
            { Section = ArchActionSection.Edit });
        actions.Add(new ArchActionItem("Ask about it", new RelayCommand(() => _actions.RequestQuickAsk(edgeId))) { Section = ArchActionSection.NextRun });
        actions.Add(new ArchActionItem(ArchEditActions.RemoveEdgeLabel, new AsyncRelayCommand(() => _actions.DeleteFlowEdgeAsync(edgeId)),
            "Removes this transition; an Update does not bring it back, and nothing here restores it. Asks first.",
            IsDestructive: true));

        return new ArchInspectorModel
        {
            NodeId = edgeId,
            KindLabel = "Transition",
            Title = $"{Title(edge.SourceStepId)} → {Title(edge.TargetStepId)}",
            Subtitle = edge.IsErrorBranch ? $"Error path · {sub.Title}" : $"Call · {sub.Title}",
            Details = details,
            Actions = actions,
            Sections = sections
        };
    }
}
