using System;
using System.Linq;
using WonderBuild.Architecture;

using WonderBuild.Architecture.Level0;
using WonderBuild.Architecture.Level1;
namespace WonderBuild.Presentation.Architecture;

/// <summary>Grouping, dependency rules (allow / avoid / remove rule) and the Avoid / Group with pick mode.</summary>
internal sealed partial class ArchEditActions
{
    private string? _pendingPickSourceId;

    // What the pending pick does with the next card: Forbid depending on it, or Group with it.
    private enum PickKind { Forbid, Group }

    private PickKind _pendingPick;

    /// <summary>True while an Avoid… or Group with… waits for its target.</summary>
    public bool IsPickMode => !string.IsNullOrWhiteSpace(_pendingPickSourceId);

    /// <summary>"Pick the subsystem Core must not depend on · Esc to cancel".</summary>
    public string PickModeText { get; private set; } = string.Empty;

    // ------------------------------------------------------------------ Grouping

    /// <summary>Pins every member of the group into the run scope, or unpins them all when all are pinned.</summary>
    public void TogglePinGroup(string groupId)
    {
        if (!_view.IsArchitectureDagEnabled || _store.Current == null) return;
        _store.Commit(current => current == null ? null : ArchSubsystemGrouping.TogglePinGroup(current, groupId));
    }

    /// <summary>Pins every step of a room into the run scope (as a group pins its members), or unpins them all when all are pinned.</summary>
    public void TogglePinRoom(string subsystemId, string flowId)
    {
        if (!_view.IsArchitectureDagEnabled || _store.Current == null) return;
        _store.Commit(current => current == null ? null : ArchRoomTree.TogglePinRoom(current, subsystemId, flowId));
    }

    /// <summary>
    /// What Remove this room would delete, for its confirmation (title, message); null for the lobby, a room that is
    /// gone, or when the map is off.
    /// </summary>
    public (string Title, string Message)? DescribeRoomRemoval(string subsystemId, string flowId)
    {
        if (!_view.IsArchitectureDagEnabled || _store.Current is not { } arch) return null;
        if (ArchRoomTree.From(ArchRecordQueries.FindSubsystem(arch, subsystemId)?.Level1Graph) is not { } tree ||
            tree.Find(flowId) is not { IsMain: false } room)
        {
            return null;
        }
        int inner = Descendants(tree, flowId);
        string what = ArchGraphProjector.Plural(room.StepCount, "step") +
                      (inner > 0 ? $" and the {ArchGraphProjector.Plural(inner, "room")} inside it" : string.Empty);
        string stays = room.ParentStepId != null ? " The step it hangs from stays, as a plain step." : string.Empty;
        return ($"{ArchRoomActions.RemoveRoomLabel}: {room.Title}",
            $"Delete the {room.Title} room?\n\nIts {what} are deleted.{stays} This cannot be undone; Expand into a room " +
            "or a remap can map it again (a paid call).");
    }

    /// <summary>Remove this room (0 tok), once confirmed; true when it was removed.</summary>
    public bool RemoveRoom(string subsystemId, string flowId)
    {
        if (!_view.IsArchitectureDagEnabled || _store.Current is not { } arch) return false;
        if (ArchRoomTree.From(ArchRecordQueries.FindSubsystem(arch, subsystemId)?.Level1Graph) is not { } tree ||
            tree.Find(flowId) is not { IsMain: false } room)
        {
            return false;
        }
        // Its steps' staleness, coverage and divergences go with it: the report is evaluated again (and redraws).
        _store.Commit(current => current == null ? null : ArchPatchReconciler.RemoveRoom(current, subsystemId, flowId), reproject: false);
        ReevaluateAfterRuleEdit("remove room", refreshStagingChips: true);
        _view.StatusMessage = room.ParentStepId != null
            ? $"Removed the {room.Title} room; its step is a plain step again."
            : $"Removed the {room.Title} room.";
        return true;
    }

    /// <summary>
    /// What Remove flow map would delete, for its confirmation (title, message); null when <paramref name="subsystemId"/>
    /// has no flow map or the map is off.
    /// </summary>
    public (string Title, string Message)? DescribeFlowMapRemoval(string subsystemId)
    {
        if (!_view.IsArchitectureDagEnabled || _store.Current is not { } arch) return null;
        if (ArchRecordQueries.FindSubsystem(arch, subsystemId) is not { Level1Graph: { } graph } sub) return null;
        int flows = graph.SafeFlows.Count;
        string steps = ArchGraphProjector.Plural(graph.Steps.Count, "step") +
                       (flows > 1 ? $" in {ArchGraphProjector.Plural(flows, "flow")}" : string.Empty);
        return ($"{ArchRoomActions.RemoveFlowMapLabel}: {sub.Title}",
            $"Delete the flow map of {sub.Title}?\n\nIts {steps}, rooms, notes and positions are deleted and the project " +
            "is unmapped again. This cannot be undone; Map flow can map it again (a paid call).");
    }

    /// <summary>Remove flow map (0 tok), once confirmed; true when it was removed.</summary>
    public bool RemoveFlowMap(string subsystemId)
    {
        if (!_view.IsArchitectureDagEnabled || _store.Current is not { } arch) return false;
        if (ArchRecordQueries.FindSubsystem(arch, subsystemId) is not { Level1Graph: not null } sub) return false;
        // The flow's stale and drifted counts must not stay beside "not mapped yet": the report is evaluated again.
        _store.Commit(current => current == null ? null : ArchPatchReconciler.RemoveFlowMap(current, subsystemId), reproject: false);
        ReevaluateAfterRuleEdit("remove flow map", refreshStagingChips: true);
        _view.StatusMessage = $"Removed the flow map of {sub.Title}; Map flow maps it again.";
        return true;
    }

    /// <summary>The rooms inside <paramref name="flowId"/>, at every depth.</summary>
    private static int Descendants(ArchRoomTree tree, string flowId) =>
        tree.ChildrenOf(flowId).Sum(child => 1 + Descendants(tree, child.FlowId));

    /// <summary>Renames or re-notes a group; the group becomes user-edited, so Auto-group and Refine leave it alone.</summary>
    public void RenameGroup(string groupId, string? title, string? summary)
    {
        if (!_view.IsArchitectureDagEnabled || _store.Current == null) return;
        // Not reprojected: the card being edited stays as it is while the user types.
        _store.Commit(current => current == null ? null : ArchSubsystemGrouping.Rename(current, groupId, title, summary), reproject: false);
        _view.RefreshShellState();
    }

    /// <summary>Removes the group; its members show as standalone cards again with all their own state.</summary>
    public void Ungroup(string groupId)
    {
        if (!_view.IsArchitectureDagEnabled || _store.Current == null) return;
        if (string.Equals(_view.ActiveGroupId, groupId, StringComparison.OrdinalIgnoreCase)) Navigator?.ShowWorkspace();
        _store.Commit(current => current == null ? null : ArchSubsystemGrouping.Ungroup(current, groupId));
        _view.StatusMessage = "Group removed; its projects are standalone cards again.";
    }

    /// <summary>
    /// 0-token deterministic grouping by project-name prefix, then shared folder (see
    /// <see cref="ArchSubsystemGrouping.AutoGroup"/>). User-edited and Refine groups are kept.
    /// </summary>
    public void AutoGroup()
    {
        if (!_view.IsArchitectureDagEnabled || _store.Current == null) return;
        var next = _store.Commit(current => current == null ? null : ArchSubsystemGrouping.AutoGroup(current));
        int groups = ArchSubsystemGrouping.EffectiveGroups(next).Count;
        int ungrouped = ArchSubsystemGrouping.UngroupedPrimaryCount(next);
        _view.StatusMessage = $"Auto-group: {groups} group(s), {ungrouped} project(s) ungrouped.";
    }

    /// <summary>"Remove from group": the project becomes a standalone card; a group left with one project dissolves.</summary>
    public void RemoveFromGroup(string projectId)
    {
        if (!_view.IsArchitectureDagEnabled || _store.Current == null) return;
        CommitGrouping(record => ArchSubsystemGrouping.RemoveFromGroup(record, projectId));
    }

    /// <summary>Commits a grouping edit and says what it did; leaves an open group that dissolved for the top level.</summary>
    private void CommitGrouping(Func<WorkspaceArchitectureRecord, ArchGroupingEdit> edit)
    {
        if (_store.Current is not { } before) return;
        var preview = edit(before);
        if (_view.ViewLevel == ArchViewLevel.Group && ArchSubsystemGrouping.FindGroup(preview.Record, _view.ActiveGroupId) == null)
        {
            Navigator?.ShowWorkspace();
        }
        string message = preview.Message;
        _store.Commit(current =>
        {
            if (current == null) return null;
            var applied = edit(current);
            message = applied.Message;
            return applied.Record;
        });
        _view.StatusMessage = message;
    }

    // ------------------------------------------------------------------ Dependency rules

    /// <summary>
    /// Allows a Level 1 divergence (a call the flow does not show) for the open flow. Level 0 has nothing to allow: every
    /// dependency is allowed unless an avoid rule names it, and Remove rule lifts that.
    /// </summary>
    public void AllowDivergenceEdge(ArchDivergenceEdge divergence)
    {
        if (_store.Current == null || divergence == null || string.Equals(divergence.Level, "L0", StringComparison.OrdinalIgnoreCase)) return;

        _store.Commit(current =>
        {
            if (current == null) return null;

            if (ArchRecordQueries.FindSubsystem(current, _view.ActiveSubsystemId) is { Level1Graph: { } l1 } sub)
            {
                var allowed = (l1.AllowedDivergenceKeys ?? Array.Empty<string>()).ToList();
                if (allowed.Contains(divergence.EdgeKey, StringComparer.OrdinalIgnoreCase)) return current;
                allowed.Add(divergence.EdgeKey);
                return ArchRecordQueries.WithLevel1Graph(current, sub.Id, l1 with { AllowedDivergenceKeys = allowed });
            }

            return current;
        }, reproject: false);

        ReevaluateAfterRuleEdit("allow dependency", refreshStagingChips: false);
    }

    /// <summary>
    /// Marks the Level 0 dependency <paramref name="sourceId"/> → <paramref name="targetId"/> as one to avoid (see
    /// <see cref="ArchForbiddenEdges"/>): it leaves the drawn edges, existing references show as hints, and plans and
    /// code generation are told to prefer not adding it. Never a block.
    /// </summary>
    public void ForbidEdge(string sourceId, string targetId)
    {
        ClearPick();
        var architecture = _store.Current;
        if (!_view.IsArchitectureDagEnabled || architecture == null) return;

        var source = ArchRecordQueries.FindSubsystem(architecture, sourceId);
        var target = ArchRecordQueries.FindSubsystem(architecture, targetId);
        if (source == null || target == null || string.Equals(source.Id, target.Id, StringComparison.OrdinalIgnoreCase))
        {
            _view.StatusMessage = "Only a dependency between two different projects can be marked to avoid.";
            return;
        }

        var committed = _store.Commit(current => current == null ? null : ArchForbiddenEdges.Forbid(current, source.Id, target.Id), reproject: false);
        if (committed != null && ArchForbiddenEdges.IsForbidden(committed, source.Id, target.Id))
        {
            _view.StatusMessage = $"Avoid: {source.Title} should not depend on {target.Title} (a hint, never a block).";
        }
        ReevaluateAfterRuleEdit("avoid dependency", refreshStagingChips: true);
    }

    public void ForbidDivergenceEdge(ArchDivergenceEdge divergence)
    {
        if (divergence is not { CanForbid: true }) return;
        ForbidEdge(divergence.SourceNodeId, divergence.TargetNodeId);
    }

    /// <summary>
    /// Removes an avoid rule; the pair is allowed again. The map is rebuilt from the symbol map it already holds (no
    /// fetch), so a dependency the code has is drawn again at once.
    /// </summary>
    public void UnforbidEdge(string edgeKey)
    {
        if (!_view.IsArchitectureDagEnabled || _store.Current == null || string.IsNullOrWhiteSpace(edgeKey)) return;
        _store.Commit(current => current == null ? null : ArchForbiddenEdges.Unforbid(current, edgeKey), reproject: false);
        // The next rebuild draws the pair again; that is the rule going, not a new dependency.
        _store.ReleasedRuleKeys.Add(edgeKey);
        _view.StatusMessage = "Avoid rule removed.";
        if (_store.SymbolMap is not { } map)
        {
            ReevaluateAfterRuleEdit("remove avoid rule", refreshStagingChips: true);
            return;
        }

        _view.RequestReproject();
        PendingReevaluation = _refresh.RunGuardedAsync("remove avoid rule", async token =>
        {
            await _refresh.RefreshWithSymbolMapAsync(map, token).ConfigureAwait(false);
            await _dispatcher.InvokeAsync(() =>
            {
                _view.RefreshShellState();
                _refresh.RefreshStagingChips();
            }).ConfigureAwait(false);
        }, CancellationToken.None);
    }

    private void ReevaluateAfterRuleEdit(string operation, bool refreshStagingChips)
    {
        _view.RequestReproject();
        PendingReevaluation = _refresh.RunGuardedAsync(operation, async token =>
        {
            await _refresh.EvaluateAndApplyReportAsync(workspaceRoot: null, token).ConfigureAwait(false);
            await _dispatcher.InvokeAsync(() =>
            {
                _view.RequestReproject();
                if (refreshStagingChips) _refresh.RefreshStagingChips();
            }).ConfigureAwait(false);
        }, CancellationToken.None);
    }

    // ------------------------------------------------------------------ Pick mode

    /// <summary>Starts a Forbid from subsystem <paramref name="sourceId"/>: the next selected subsystem is what it must not depend on.</summary>
    public void BeginForbid(string sourceId)
    {
        if (!_view.IsArchitectureDagEnabled || string.IsNullOrWhiteSpace(sourceId)) return;
        _pendingPickSourceId = sourceId;
        _pendingPick = PickKind.Forbid;
        string title = ArchRecordQueries.TitleOf(_store.Current, sourceId);
        SetPickText($"Pick the project {title} should not depend on · Esc to cancel");
    }

    /// <summary>Starts a "Group with…" from project <paramref name="projectId"/>: the next project or group card is its partner.</summary>
    public void BeginGroupWith(string projectId)
    {
        if (!_view.IsArchitectureDagEnabled || string.IsNullOrWhiteSpace(projectId)) return;
        // The partner can be any project or group, so the pick is made on Level 0. Leave the group first: a level
        // change clears the pick.
        if (_view.ViewLevel == ArchViewLevel.Group)
        {
            Navigator?.ShowWorkspace();
            _view.RequestReproject();
        }
        _pendingPickSourceId = projectId;
        _pendingPick = PickKind.Group;
        SetPickText($"Pick the project or group {ArchRecordQueries.TitleOf(_store.Current, projectId)} goes with · Esc to cancel");
    }

    public void ClearPick()
    {
        bool hadPick = _pendingPickSourceId != null || PickModeText.Length > 0;
        _pendingPickSourceId = null;
        _pendingPick = PickKind.Forbid;
        if (hadPick) SetPickText(string.Empty);
    }

    private void SetPickText(string text)
    {
        PickModeText = text;
        _view.OnPickModeChanged();
    }

    /// <summary>
    /// Starts a Forbid pick from a Level 0 subsystem card: the next card picked names the subsystem this one must not
    /// depend on. Clicking Forbid again on the same card cancels.
    /// </summary>
    public void HandleForbidClick(string nodeId)
    {
        if (!string.IsNullOrWhiteSpace(_pendingPickSourceId))
        {
            bool sameCard = string.Equals(_pendingPickSourceId, nodeId, StringComparison.OrdinalIgnoreCase);
            ClearPick();
            if (sameCard) return;
        }

        BeginForbid(nodeId);
    }

    /// <summary>Completes the pending pick on <paramref name="targetId"/>. False (pick kept) when the target cannot take it.</summary>
    public bool CompletePick(string targetId)
    {
        string? sourceId = _pendingPickSourceId;
        if (sourceId == null) return false;
        if (string.Equals(sourceId, targetId, StringComparison.OrdinalIgnoreCase))
        {
            ClearPick();
            return true;
        }

        var arch = _store.Current;
        if (_pendingPick == PickKind.Group)
        {
            if (arch == null) return false;
            var check = ArchSubsystemGrouping.GroupWith(arch, sourceId, targetId);
            if (ReferenceEquals(check.Record, arch) && check.GroupId == null)
            {
                _view.StatusMessage = check.Message + " · Esc to cancel.";
                return false;
            }
            ClearPick();
            CommitGrouping(record => ArchSubsystemGrouping.GroupWith(record, sourceId, targetId));
            return true;
        }

        if (arch == null || ArchRecordQueries.FindSubsystem(arch, targetId) == null)
        {
            _view.StatusMessage = "Pick a project (open a group to reach its projects) · Esc to cancel.";
            return false;
        }

        ForbidEdge(sourceId, targetId);
        return true;
    }
}
