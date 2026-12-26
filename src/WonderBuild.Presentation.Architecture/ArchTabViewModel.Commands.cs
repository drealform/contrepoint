using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using WonderBuild.Architecture;
using WonderBuild.Architecture.Level1;
using WonderBuild.Core.Attributes;
using WonderBuild.Core.Ipc;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.Staging.ViewModels.Graph;

namespace WonderBuild.Presentation.Architecture;

/// <summary>The tab's operations and commands; each forwards to the collaborator that owns it.</summary>
public sealed partial class ArchTabViewModel
{
    // ------------------------------------------------------------------ Load and refresh

    /// <summary>
    /// Loads the map the first time the tab is opened. Concurrent callers share one load: while a refresh is running
    /// they await it instead of starting another. Once loaded, opening the tab re-checks the shown Level 1 flow's
    /// exact call edges (the canvas itself is redrawn by <see cref="IsTabActive"/>). Never throws: failures end up
    /// in <see cref="StatusMessage"/> and the log.
    /// </summary>
    public Task EnsureLoadedAsync(CancellationToken ct = default) => _refresh.EnsureLoadedAsync(ct);

    public Task FollowStoredMapAsync() => _refresh.FollowStoredMapAsync();

    [GenCommand(Name = "RefreshCommand")]
    public Task RefreshCommandAsync() => RefreshAsync();

    /// <summary>
    /// Fetches a fresh symbol map and rebuilds the record. Single-flight: a request made while a refresh runs is
    /// coalesced with any other such request into one follow-up run, which the returned task waits for. Never throws:
    /// failures (the symbol-map fetch included) end up in <see cref="StatusMessage"/> and the log.
    /// </summary>
    public Task RefreshAsync(CancellationToken ct = default) => _refresh.RefreshAsync(ct);

    /// <summary>
    /// Rebuilds the record from <paramref name="symbolMap"/> (no fetch). The newest call wins: a refresh still
    /// running is cancelled. Never throws: failures end up in <see cref="StatusMessage"/> and the log.
    /// </summary>
    public Task RefreshWithSymbolMapAsync(
        WorkspaceSymbolMapPayload? symbolMap,
        CancellationToken ct = default) =>
        _refresh.RefreshWithSymbolMapAsync(symbolMap, ct);

    public void RefreshOverlaysAndStagingChips()
    {
        if (_disposed || !IsArchitectureDagEnabled)
        {
            ArchViewProjector.ClearStagingArchChips(_staging.StagingGraph as StagingGraph);
            return;
        }

        if (_store.Current == null) return;
        _dispatcher.Invoke(() =>
        {
            _projector.RequestReproject();
            _projector.PopulateStagingArchChips(_staging.StagingGraph as StagingGraph);
        });
    }

    public void PopulateStagingArchChips(StagingGraph? stagingGraph) => _projector.PopulateStagingArchChips(stagingGraph);

    // ------------------------------------------------------------------ Filters and view switches

    [GenCommand(Name = "SetFilterAllCommand")]
    public void SetFilterAll() => SetFilterMode(ArchCanvasFilterMode.All);

    [GenCommand(Name = "SetFilterScopeCommand")]
    public void SetFilterScope() => SetFilterMode(ArchCanvasFilterMode.Scope);

    [GenCommand(Name = "SetFilterTaskCommand")]
    public void SetFilterTask() => SetFilterMode(ArchCanvasFilterMode.Task);

    public void SetFilterMode(ArchCanvasFilterMode mode)
    {
        if (FilterMode == mode) return;
        FilterMode = mode;
        _projector.RequestReproject();
    }

    [GenCommand(Name = "ToggleLinearSpecCommand")]
    public void ToggleLinearSpec() => IsLinearSpecMode = !IsLinearSpecMode;

    [GenCommand(Name = "ToggleTestsExpandedCommand")]
    public void ToggleTestsExpanded() => IsTestsExpanded = !IsTestsExpanded;

    // ------------------------------------------------------------------ Navigation

    [GenCommand(Name = "NavigateToLevel0Command")]
    public void NavigateToLevel0() => _navigation.NavigateToLevel0();

    public void ZoomInSubsystem(string subsystemId) => _navigation.ZoomInSubsystem(subsystemId);

    public void OpenStructuralView(string subsystemId) => _navigation.OpenStructuralView(subsystemId);

    public void NavigateToNode(string nodeId, string? subsystemId = null, bool activateTab = false) =>
        _navigation.NavigateToNode(nodeId, subsystemId, activateTab);

    /// <summary>Opens a Level 0 group: its members as subsystem cards plus portals for the edges that leave it.</summary>
    public void OpenGroup(string groupId) => _navigation.OpenGroup(groupId);

    // ------------------------------------------------------------------ Paid LLM actions

    public Task MapLevel1Async(string subsystemId, CancellationToken ct = default) => _llm.MapLevel1Async(subsystemId, ct);

    /// <summary>
    /// Map the rest: the paid call that maps the files no step of <paramref name="subsystemId"/> covers (only those the
    /// mapped steps call or use with <paramref name="onlyCalled"/>).
    /// </summary>
    public Task MapRestAsync(string subsystemId, bool onlyCalled = false) => _llm.MapRestAsync(subsystemId, onlyCalled);

    [GenCommand(Name = "UpdateDriftedStepsCommand")]
    public Task UpdateDriftedStepsAsync() => UpdateSubsystemStepsAsync(ActiveSubsystemId);

    /// <summary>
    /// The paid, user-confirmed patch of <paramref name="subsystemId"/>'s broken, drifted and edited steps (the active
    /// Level 1 subsystem for <see cref="UpdateDriftedStepsCommand"/>; any mapped subsystem from the inspector).
    /// </summary>
    public Task UpdateSubsystemStepsAsync(string? subsystemId) => _llm.UpdateSubsystemStepsAsync(subsystemId);

    /// <summary>
    /// The paid, user-confirmed Refine Subsystems call (its label shows the estimate). The answer is validated and
    /// applied to the record as it is when the answer arrives; user-edited groups and user-pinned names are kept.
    /// </summary>
    [GenCommand(nameof(CanRefineSubsystems), Name = "RefineSubsystemsCommand")]
    public Task RefineSubsystemsAsync() => _llm.RefineSubsystemsAsync();

    // ------------------------------------------------------------------ Free edits

    /// <summary>The re-evaluation the last edit that needs one started (tests await it).</summary>
    internal Task PendingReevaluation => _edit.PendingReevaluation;

    public void TogglePinScope(string nodeId) => _edit.TogglePinScope(nodeId);

    /// <summary>
    /// Plan here (<paramref name="asTask"/> false) / Task here: the next run of that mode is focused on the node's real
    /// code, the prompt bar switches to that mode and the prompt box gets the keyboard.
    /// </summary>
    public void FocusNextRunOn(string nodeId, bool asTask) => _edit.FocusNextRunOn(nodeId, asTask);

    public void AddPortalToScope(string nodeId) => _edit.AddPortalToScope(new[] { nodeId });

    /// <summary>Add to Scope on a portal that stands for several nodes (a hidden group's members): one commit.</summary>
    public void AddPortalToScope(IReadOnlyList<string> nodeIds) => _edit.AddPortalToScope(nodeIds);

    public void AllowDivergenceEdge(ArchDivergenceEdge divergence) => _edit.AllowDivergenceEdge(divergence);

    public void SaveNodePosition(string nodeId, double topLeftX, double topLeftY) => _edit.SaveNodePosition(nodeId, topLeftX, topLeftY);

    public void SaveInitialPositions(IReadOnlyDictionary<string, (double X, double Y)> topLeftByNodeId) => _edit.SaveInitialPositions(topLeftByNodeId);

    [GenCommand(Name = "ResetLayoutCommand")]
    public void ResetLayout()
    {
        // The Flows overview is laid out on every draw: Sort must not clear the steps' saved positions from it.
        if (ViewLevel == ArchViewLevel.Level1 && _navigation.IsFlowsOverview(_navigation.ResolveActiveSubsystem()))
        {
            _projector.RequestReproject();
            return;
        }
        _edit.ResetLayout();
    }

    /// <summary>Inline note edit of a subsystem or step: its title and invariant note (blank keeps the title).</summary>
    public void UpdateNodeMetadata(string nodeId, string? title = null, string? invariantNote = null) =>
        _edit.UpdateNodeMetadata(nodeId, title, invariantNote);

    /// <summary>Builds grounded Quick Ask context for an architecture subsystem or Level 1 step.</summary>
    public ArchQuickAskContext? GetQuickAskContext(string nodeId)
    {
        var architecture = _store.Current;
        if (!IsArchitectureDagEnabled || architecture == null || string.IsNullOrWhiteSpace(nodeId)) return null;
        if (ArchEdgeIds.IsEdgeId(nodeId)) return BuildEdgeQuickAskContext(architecture, nodeId);
        var context = ArchRecordQueries.BuildQuickAskContext(architecture, nodeId);
        return context == null ? null : context with { MapText = BuildQuickAskMap(architecture, nodeId) };
    }

    /// <summary>The node's map data for Quick Ask: its project's flow and links, and for a step its own edges and calls.</summary>
    private string? BuildQuickAskMap(WorkspaceArchitectureRecord architecture, string nodeId)
    {
        if (ArchRecordQueries.FindSubsystem(architecture, nodeId) is { } project) return ArchQuickAskMap.Build(architecture, project, focusStepId: null);
        if (ArchRecordQueries.FindStep(architecture, nodeId) is not { } found) return null;
        return ArchQuickAskMap.Build(
            architecture, found.Parent, found.Step.Id, _connections.ConnectionsOf(found.Parent, found.Step), _exact.CallCheckStatusOf(found.Parent.Id));
    }

    /// <summary>
    /// Quick Ask about an edge: what its inspector says (the two ends, references, types, call sites, label) and the code
    /// of both ends (a transition's step anchors; a dependency's referenced types).
    /// </summary>
    private ArchQuickAskContext? BuildEdgeQuickAskContext(WorkspaceArchitectureRecord architecture, string edgeId)
    {
        var model = _inspectorBuilder.BuildEdge(edgeId);
        if (model.IsOverview) return null;

        var sb = new System.Text.StringBuilder();
        sb.AppendLine($"Architecture edge: {model.Title} ({model.Subtitle})");
        foreach (string detail in model.Details) sb.AppendLine(detail);
        foreach (var section in model.Sections)
        {
            if (section.Links.Count == 0) continue;
            sb.AppendLine($"{section.Title}:");
            foreach (var link in section.Links) sb.AppendLine($"- {link.Label}{(string.IsNullOrWhiteSpace(link.Detail) ? string.Empty : $" ({link.Detail})")}");
        }

        var files = new List<string>();
        if (_edit.FindFlowEdge(edgeId) is { } flow && flow.Subsystem.Level1Graph is { } l1)
        {
            files.AddRange(l1.Steps
                .Where(s => string.Equals(s.Id, flow.Edge.SourceStepId, StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(s.Id, flow.Edge.TargetStepId, StringComparison.OrdinalIgnoreCase))
                .SelectMany(s => s.SafeAnchors)
                .Select(a => a.RelativeFilePath));
        }
        else if (ArchEdgeIds.TryParseDependency(edgeId, out string sourceId, out string targetId))
        {
            files.AddRange(ArchRecordQueries.DependenciesBetween(architecture, sourceId, targetId)
                .SelectMany(e => e.ReferencedContracts ?? Array.Empty<string>())
                .Distinct(StringComparer.Ordinal)
                .Select(t => _connections.FileOfType(t))
                .OfType<string>());
        }

        return new ArchQuickAskContext(
            edgeId, model.Title, model.Subtitle, sb.ToString().Trim(),
            files.Distinct(StringComparer.OrdinalIgnoreCase).Take(6).ToList());
    }

    public void ToggleFoundationTier(string subsystemId) => _edit.ToggleFoundationTier(subsystemId);

    /// <summary>Pins every member of the group into the run scope, or unpins them all when all are pinned.</summary>
    public void TogglePinGroup(string groupId) => _edit.TogglePinGroup(groupId);

    /// <summary>Pins every step of a room (a flow of a map seen as rooms) into the run scope, or unpins them all when all are pinned.</summary>
    public void TogglePinRoom(string subsystemId, string flowId) => _edit.TogglePinRoom(subsystemId, flowId);

    /// <summary>Goes into a room of the open project (<paramref name="stepId"/> selected when drawn).</summary>
    public void OpenRoom(string flowId, string? stepId) => _navigation.OpenRoom(flowId, stepId);

    /// <summary>
    /// Remove flow map: asks in a dialog (with no dialog service, as in headless tests, it removes at once), then the
    /// project is unmapped again. Shown inside one of its rooms, the view goes back to the project's flow view, which
    /// offers Map flow.
    /// </summary>
    public async Task RemoveFlowMapAsync(string subsystemId)
    {
        // A model call may be mapping this flow (or a room in it) right now: not while it runs.
        if (IsModelBusy)
        {
            StatusMessage = "A model call is running; remove the flow map once it is done.";
            return;
        }
        if (!await ConfirmRemovalAsync(_edit.DescribeFlowMapRemoval(subsystemId), ArchRoomActions.RemoveFlowMapLabel)) return;
        // The dialog was open while a model call could start: check again.
        if (IsModelBusy)
        {
            StatusMessage = "A model call is running; remove the flow map once it is done.";
            return;
        }
        BeginRemoval();
        bool removed;
        try { removed = _edit.RemoveFlowMap(subsystemId); }
        finally { AnnounceRemoval(); }
        if (!removed) return;
        if (ViewLevel == ArchViewLevel.Level1 && string.Equals(ActiveSubsystemId, subsystemId, StringComparison.OrdinalIgnoreCase) &&
            _navigation.ActiveFlowId != null)
        {
            _navigation.ShowFlow(null);
        }
    }

    /// <summary>
    /// Asks before a removal that cannot be undone: true when <paramref name="ask"/> (null: nothing to remove) was
    /// confirmed with <paramref name="label"/>. Cancel is the last choice, so closing the dialog cancels. With no dialog
    /// service (headless tests) it does not ask.
    /// </summary>
    /// <para>INVARIANT: ids repeat across workspaces (<c>sub:core</c>), so a removal confirmed after the tab closed or
    /// another workspace was loaded while the dialog was open is dropped; with <paramref name="sameProject"/> (an id the
    /// shown project resolves, such as an edge's) also after another project was opened.</para>
    private async Task<bool> ConfirmRemovalAsync((string Title, string Message)? ask, string label, bool sameProject = false)
    {
        if (ask is not { } question) return false;
        if (_confirmation == null) return true;
        string? workspace = _store.Current?.WorkspaceKey;
        string? project = ActiveSubsystemId;
        if (await _confirmation.ChooseAsync(question.Title, question.Message, new[] { label, "Cancel" }) != 0) return false;
        if (_disposed) return false;
        if (!string.Equals(_store.Current?.WorkspaceKey, workspace, StringComparison.OrdinalIgnoreCase) ||
            (sameProject && !string.Equals(ActiveSubsystemId, project, StringComparison.OrdinalIgnoreCase)))
        {
            StatusMessage = "The map changed while the dialog was open; nothing was removed.";
            return false;
        }
        return true;
    }

    /// <summary>Remove edge: asks in a dialog, then removes the transition (an Update keeps it out).</summary>
    public async Task DeleteFlowEdgeAsync(string edgeId)
    {
        // A model call may be rewriting this flow's edges right now: not while it runs, nor if one started meanwhile.
        if (IsModelBusy)
        {
            StatusMessage = "A model call is running; remove the transition once it is done.";
            return;
        }
        if (!await ConfirmRemovalAsync(_edit.DescribeEdgeRemoval(edgeId), ArchEditActions.RemoveEdgeLabel, sameProject: true)) return;
        if (IsModelBusy)
        {
            StatusMessage = "A model call is running; remove the transition once it is done.";
            return;
        }
        _edit.DeleteFlowEdge(edgeId);
    }

    /// <summary>
    /// Remove this room: asks in a dialog, then removes it. Shown from inside what was removed, the view goes back to
    /// the room it hung from, with its step selected.
    /// </summary>
    public async Task RemoveRoomAsync(string subsystemId, string flowId)
    {
        // A model call may be mapping this room (or a step in it) right now: not while it runs.
        if (IsModelBusy)
        {
            StatusMessage = "A model call is running; remove the room once it is done.";
            return;
        }
        if (!await ConfirmRemovalAsync(_edit.DescribeRoomRemoval(subsystemId, flowId), ArchRoomActions.RemoveRoomLabel)) return;
        // The dialog was open while a model call could start: check again.
        if (IsModelBusy)
        {
            StatusMessage = "A model call is running; remove the room once it is done.";
            return;
        }
        if (_store.Current is not { } arch) return;
        var tree = ArchRoomTree.From(ArchRecordQueries.FindSubsystem(arch, subsystemId)?.Level1Graph);
        if (tree?.Find(flowId) is not { } room) return;
        string back = room.ParentFlowId ?? tree.Main.FlowId;
        string? hostStep = room.ParentStepId;
        BeginRemoval();
        bool removed;
        try { removed = _edit.RemoveRoom(subsystemId, flowId); }
        finally { AnnounceRemoval(); }
        if (!removed) return;
        var now = _store.Current is { } after ? ArchRoomTree.From(ArchRecordQueries.FindSubsystem(after, subsystemId)?.Level1Graph) : null;
        bool overview = string.Equals(_navigation.ActiveFlowId, ArchNavigation.FlowsOverviewId, StringComparison.Ordinal);
        if (_navigation.ActiveFlowId is { } active && !overview && now?.Find(active) == null)
        {
            if (now?.Find(back) != null) _navigation.OpenRoom(back, hostStep);
            else
            {
                // The last room: one flow again, with the step it hung from selected.
                _navigation.ShowFlow(null);
                if (hostStep != null) SelectNode(hostStep);
            }
        }
        // No rooms left: no flows overview to stay on.
        else if (overview && now == null) _navigation.ShowFlow(null);
    }

    /// <summary>Renames or re-notes a group; the group becomes user-edited, so Auto-group and Refine leave it alone.</summary>
    public void RenameGroup(string groupId, string? title, string? summary) => _edit.RenameGroup(groupId, title, summary);

    /// <summary>Removes the group; its members show as standalone cards again with all their own state.</summary>
    public void Ungroup(string groupId)
    {
        BeginRemoval();
        try { _edit.Ungroup(groupId); }
        finally { AnnounceRemoval(); }
    }

    // A removal under way: the graph shown and the record before it, until the redraw that drops its cards.
    private (StagingGraph? Shown, WorkspaceArchitectureRecord? Before)? _removal;

    private void BeginRemoval() => _removal = (ArchitectureGraph, _store.Current);

    /// <summary>
    /// Announces the cards the removal under way deleted, once. Called right before the redraw (a view that redraws at
    /// once, as WPF does, drops the old cards with it) and after the edit, for an edit that did not redraw.
    /// </summary>
    private void AnnounceRemoval()
    {
        if (_removal is not { } removal) return;
        _removal = null;
        AnnounceRemovedCards(removal.Shown, removal.Before);
    }

    /// <summary>
    /// The cards of <paramref name="shown"/> (the graph shown before a removal) whose project, group, step or flow was in
    /// <paramref name="before"/> and is gone now. The view, still showing them until it redraws, may let them go with an
    /// effect.
    /// </summary>
    private void AnnounceRemovedCards(StagingGraph? shown, WorkspaceArchitectureRecord? before)
    {
        if (shown == null || before == null || _store.Current is not { } after) return;
        var gone = new List<IStagingVertex>();
        foreach (var vertex in shown.Vertices)
        {
            if (vertex is Graph.IArchPositionedVertex card && Exists(before, card.NodeId) && !Exists(after, card.NodeId)) gone.Add(vertex);
        }
        shown.AnnounceRemovedByUser(gone);
    }

    /// <summary>Whether the record still holds what a card with <paramref name="nodeId"/> shows: a node, or a flow (room).</summary>
    private static bool Exists(WorkspaceArchitectureRecord arch, string nodeId)
    {
        if (ArchRecordQueries.NodeExists(arch, nodeId)) return true;
        string? flowId = FlowIdOf(nodeId);
        return flowId != null && arch.Subsystems.Any(sub => sub.Level1Graph?.SafeFlows.Any(f => string.Equals(f.Id, flowId, StringComparison.OrdinalIgnoreCase)) == true);
    }

    /// <summary>The flow a flow card, lane title or room door shows ("flowcard:{flow}", "lane:{flow}", "roomlink:{kind}:{flow}"); null otherwise.</summary>
    private static string? FlowIdOf(string nodeId)
    {
        if (nodeId.StartsWith(Graph.ArchFlowCardVertex.IdPrefix, StringComparison.Ordinal)) return nodeId[Graph.ArchFlowCardVertex.IdPrefix.Length..];
        if (nodeId.StartsWith(Graph.ArchLaneTitleVertex.IdPrefix, StringComparison.Ordinal)) return nodeId[Graph.ArchLaneTitleVertex.IdPrefix.Length..];
        if (!nodeId.StartsWith(Graph.ArchRoomLinkVertex.IdPrefix, StringComparison.Ordinal)) return null;
        string rest = nodeId[Graph.ArchRoomLinkVertex.IdPrefix.Length..];
        int colon = rest.IndexOf(':');
        // "ghost:{step}" and "area:{area}" name no flow.
        if (colon < 0 || rest.StartsWith("ghost:", StringComparison.Ordinal) || rest.StartsWith("area:", StringComparison.Ordinal)) return null;
        return rest[(colon + 1)..];
    }

    /// <summary>0-token deterministic grouping by project-name prefix, then shared folder. User-edited and Refine groups are kept.</summary>
    [GenCommand(Name = "AutoGroupCommand")]
    public void AutoGroup() => _edit.AutoGroup();

    /// <summary>
    /// Marks the Level 0 dependency <paramref name="sourceId"/> → <paramref name="targetId"/> as one to avoid: existing
    /// references show as hints, and plans and code generation are told to prefer not adding it.
    /// </summary>
    public void ForbidEdge(string sourceId, string targetId) => _edit.ForbidEdge(sourceId, targetId);

    public void ForbidDivergenceEdge(ArchDivergenceEdge divergence) => _edit.ForbidDivergenceEdge(divergence);

    /// <summary>Removes an avoid rule; the pair is allowed again.</summary>
    public void UnforbidEdge(string edgeKey) => _edit.UnforbidEdge(edgeKey);

    // ------------------------------------------------------------------ Test hooks

    /// <summary>The cached exact call edges whose subsystem stamp still holds (UI thread only).</summary>
    internal Dictionary<string, IReadOnlyList<ArchSymbolCallEdge>> CollectCachedExactEdges() => _exact.CollectCachedExactEdges();

    /// <summary>Caches exact call edges for <paramref name="subsystemId"/> (UI thread only).</summary>
    internal void CacheExactCallEdges(
        string subsystemId, IReadOnlyList<ArchSymbolCallEdge> edges, string? stamp = null, bool isComplete = true, IReadOnlyList<string>? skippedTargets = null) =>
        _exact.CacheExactCallEdges(subsystemId, edges, stamp, isComplete, skippedTargets);

    /// <summary>A cache of the call data or of the step connections still holds <paramref name="map"/> or <paramref name="subsystemId"/>'s call data.</summary>
    internal bool CachesHold(WorkspaceSymbolMapPayload map, string subsystemId) => _exact.Holds(map, subsystemId) || _connections.Holds(map);

    /// <summary>The room, estimate or step-connection caches still hold <paramref name="map"/> (test hook).</summary>
    internal bool MapCachesHold(WorkspaceSymbolMapPayload map) => _llm.Holds(map) || _connections.Holds(map);

    /// <summary>Completes once every committed record has been written (skips the save debounce).</summary>
    internal Task FlushPendingSavesAsync() => _store.FlushPendingSavesAsync();

    /// <summary>Whether a file is gone from the workspace (root, path), as Editor checks it; replaceable for tests.</summary>
    internal Func<string, string, bool> IsMissingOnDisk
    {
        get => _navigation.IsMissingOnDisk;
        set => _navigation.IsMissingOnDisk = value;
    }

    /// <summary>When a file or folder was last written (UTC), null when it is not there; replaceable for tests.</summary>
    internal Func<string, DateTime?> LastWriteUtc
    {
        get => _refresh.LastWriteUtc;
        set => _refresh.LastWriteUtc = value;
    }

    /// <summary>The clock a read of the editor's files is timed with; replaceable for tests.</summary>
    internal Func<DateTime> UtcNow
    {
        get => _refresh.UtcNow;
        set => _refresh.UtcNow = value;
    }
}
