using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WonderBuild.Architecture;
using WonderBuild.Architecture.Llm;
using WonderBuild.Architecture.Anchors;
using WonderBuild.Architecture.Level0;
using WonderBuild.Architecture.Level1;
using WonderBuild.Core.Ipc;
using WonderBuild.Core.Llm;
using WonderBuild.Presentation.Common;

namespace WonderBuild.Presentation.Architecture;

internal sealed partial class ArchLlmActions
{
    // Per subsystem: the room signals of its flow, for the flow, symbol map and threshold they were computed from.
    private readonly Dictionary<string, (ArchLevel1Graph Graph, WorkspaceSymbolMapPayload Map, int MinSteps, ArchRoomSignalsResult Result)> _roomSignals =
        new(StringComparer.OrdinalIgnoreCase);

    // Per subsystem: the project-wide part of its signals (file references, outlines, method lines), for the symbol map
    // and the project's files it was built from. Map edits (a drag, a note, a new step) keep it: only the walk over the
    // steps runs again.
    private readonly Dictionary<string, (WorkspaceSymbolMapPayload Map, string[] Files, ArchRoomProjectIndex Index)> _roomIndexes =
        new(StringComparer.OrdinalIgnoreCase);

    public const string ExpandRoomLabel = "Expand into room";
    public const string RemapRoomLabel = "Remap this room";
    public const string MapAreaLabel = "Map area";

    /// <summary>
    /// What lies behind each step of <paramref name="sub"/>'s flow, the unmapped areas and the plumbing
    /// (<see cref="ArchRoomSignals"/>, 0 tok); recomputed only when the flow, the symbol map or the Big Map Threshold
    /// changes. Empty without a flow or a symbol map.
    /// </summary>
    public ArchRoomSignalsResult RoomSignalsOf(ArchSubsystemNode sub)
    {
        var symbolMap = _store.SymbolMap;
        if (sub.Level1Graph is not { } graph || symbolMap == null || _store.Current is not { } arch) return ArchRoomSignalsResult.Empty;
        int minSteps = ArchFlowDeclutter.MinSteps;
        if (_roomSignals.TryGetValue(sub.Id, out var cached) && ReferenceEquals(cached.Graph, graph) &&
            ReferenceEquals(cached.Map, symbolMap) && cached.MinSteps == minSteps)
        {
            return cached.Result;
        }

        var roots = WorkspaceSymbolFormatter.NormalizeRoots(symbolMap.WorkspaceRoot, symbolMap.WorkspaceRoots);
        var matcher = ArchSubsystemMembership.FileFilterFor(sub, ArchSubsystemMembership.For(arch, symbolMap));
        var files = symbolMap.Outlines
            .Select(o => (RelPath: ArchSymbolUtilities.NormalizeRelativePath(o.FilePath, roots), Outline: o))
            .Where(f => f.RelPath.Length > 0 && matcher(f.RelPath))
            .ToList();
        var paths = files.Select(f => f.RelPath).ToArray();
        if (!_roomIndexes.TryGetValue(sub.Id, out var index) || !ReferenceEquals(index.Map, symbolMap) ||
            !index.Files.SequenceEqual(paths, StringComparer.OrdinalIgnoreCase))
        {
            index = (symbolMap, paths, ArchRoomProjectIndex.From(files));
            _roomIndexes[sub.Id] = index;
        }
        var result = ArchRoomSignals.Compute(graph, index.Index, minSteps);
        _roomSignals[sub.Id] = (graph, symbolMap, minSteps, result);
        return result;
    }

    /// <summary>
    /// Drops every cached signal and estimate and a failed call's hint: another workspace's project may share a subsystem
    /// id, and the old symbol map must not be kept alive by the caches.
    /// </summary>
    public void ForgetWorkspace()
    {
        _roomSignals.Clear();
        _roomIndexes.Clear();
        _estimates.Clear();
        // A failed call's Try again would act on the new workspace's project of the same id.
        _view.LlmFailure = null;
    }

    /// <summary>
    /// Drops what was built from the previous symbol map (UI thread): a subsystem not shown again would otherwise keep
    /// that whole map alive.
    /// </summary>
    public void ForgetSymbolMap()
    {
        _roomSignals.Clear();
        _roomIndexes.Clear();
        _estimates.ForgetMapped();
    }

    /// <summary>The room caches or the estimates hold <paramref name="map"/> (test hook).</summary>
    internal bool Holds(WorkspaceSymbolMapPayload map) =>
        _roomSignals.Values.Any(e => ReferenceEquals(e.Map, map)) ||
        _roomIndexes.Values.Any(e => ReferenceEquals(e.Map, map)) ||
        _estimates.Holds(map);

    /// <summary>The files a room of <paramref name="stepIds"/> is mapped over: their anchored files first, then the code behind them.</summary>
    private IReadOnlyList<string> RoomFiles(ArchSubsystemNode sub, IEnumerable<string> stepIds)
    {
        var ids = stepIds.ToList();
        var steps = (sub.Level1Graph?.Steps ?? Array.Empty<ArchStepNode>()).Where(s => ids.Contains(s.Id, StringComparer.OrdinalIgnoreCase)).ToList();
        var signals = RoomSignalsOf(sub);
        return steps.SelectMany(s => s.SafeAnchors).Select(a => ArchSymbolUtilities.NormalizeRelativePath(a.RelativeFilePath))
            .Concat(steps.SelectMany(s => signals.For(s.Id)?.Files ?? Array.Empty<string>()))
            .Where(f => f.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>
    /// A room call's estimate, cached by what its prompt is built from: the symbol map, the files sent, the focus text,
    /// the flow's step count, the model and the budget the call is cut to (<paramref name="budget"/>; the Room budget when
    /// null). Not by the flow itself: dragging a card or editing a note keeps it.
    /// </summary>
    private int? RoomEstimate(string kind, ArchSubsystemNode sub, string target, IReadOnlyList<string> files, string? focus,
        Func<ModelProviderConfig?, string, int> estimate, int? budget = null)
    {
        var symbolMap = _store.SymbolMap;
        if (_extractionService == null || symbolMap == null || sub.Level1Graph is not { } graph) return null;
        var (profile, effort) = ResolveArchitectureLlm();
        string stamp = $"{profile?.ProfileName}|{effort}|{budget ?? ArchMapTuning.RoomTokenBudget}|{focus}|{graph.Steps.Count}|{string.Join("|", files)}";
        return _estimates.Get(kind, $"{sub.Id}|{target}", symbolMap, null, stamp, () => estimate(profile, effort));
    }

    // ------------------------------------------------------------------ Expand into a room

    /// <summary>
    /// The paid "Expand into a room" action of a step with code behind it, or null: a step with no anchor, one whose
    /// room exists already, or one in a room at <see cref="ArchRoomSignals.MaxRoomDepth"/>.
    /// </summary>
    public ArchActionItem? ExpandRoomAction(ArchSubsystemNode sub, ArchStepNode step)
    {
        if (sub.Level1Graph is not { } graph || !CanExpand(graph, step)) return null;
        var signal = RoomSignalsOf(sub).For(step.Id);
        if (signal == null || (signal.Files.Count == 0 && signal.Hint == null)) return null;
        var files = RoomFiles(sub, new[] { step.Id });
        if (RoomEstimate("expand", sub, step.Id, files, sub.MapFocus, (p, e) => _extractionService!.EstimateRoomTokens(sub, step.Id, files, _store.SymbolMap!, sub.MapFocus, p, e)) is not { } tokens) return null;
        string subId = sub.Id, stepId = step.Id;
        return PaidAction(
            ExpandRoomLabel, files.Count, tokens,
            new AsyncRelayCommand(() => ExpandRoomAsync(subId, stepId)),
            PaidTip($"Asks the model once to map what happens inside \"{step.Title}\" as a room of its own (4 to 10 steps), from " +
            $"its code and the code it reaches ({ArchGraphProjector.Plural(files.Count, "file")}). The step then stands for the room (Open room); nothing mapped changes. Nothing is sent until you click.", tokens));
    }

    /// <summary>
    /// "Expand with "Check Remaining Workers" into a room", one per step right before or after <paramref name="step"/> in
    /// its flow (it calls it, or is called by it) that may go into a room with it: one step is rarely big enough for a
    /// room. The neighbour leaves the flow; <paramref name="step"/> stands for the room. Steps that come before it are
    /// offered after those it calls; at most <see cref="MaxExpandWithOffers"/>.
    /// </summary>
    public IReadOnlyList<ArchActionItem> ExpandRoomWithActions(ArchSubsystemNode sub, ArchStepNode step)
    {
        if (sub.Level1Graph is not { } graph || !CanExpand(graph, step) || _extractionService == null || _store.SymbolMap == null)
        {
            return Array.Empty<ArchActionItem>();
        }
        var byId = graph.Steps.GroupBy(s => s.Id, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var neighbours = graph.Edges.Where(e => string.Equals(e.SourceStepId, step.Id, StringComparison.OrdinalIgnoreCase)).Select(e => e.TargetStepId)
            .Concat(graph.Edges.Where(e => string.Equals(e.TargetStepId, step.Id, StringComparison.OrdinalIgnoreCase)).Select(e => e.SourceStepId))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(id => byId.TryGetValue(id, out var s) ? s : null)
            .OfType<ArchStepNode>()
            .Where(n => !string.Equals(n.Id, step.Id, StringComparison.OrdinalIgnoreCase) && CanTakeIn(graph, step, n))
            .Take(MaxExpandWithOffers)
            .ToList();
        return neighbours.Select(n => ExpandRoomWithAction(sub, step, n)).OfType<ArchActionItem>().ToList();
    }

    /// <summary>
    /// The "Expand with …" action of <paramref name="step"/> and <paramref name="neighbourId"/> as it is now (Try again of a
    /// failed one), or null when the neighbour is gone or may no longer go into the room.
    /// </summary>
    public ArchActionItem? ExpandRoomWithAction(ArchSubsystemNode sub, ArchStepNode step, string neighbourId)
    {
        if (sub.Level1Graph is not { } graph || !CanExpand(graph, step) || _extractionService == null || _store.SymbolMap == null) return null;
        var neighbour = graph.Steps.FirstOrDefault(s => string.Equals(s.Id, neighbourId, StringComparison.OrdinalIgnoreCase));
        return neighbour != null && !string.Equals(neighbour.Id, step.Id, StringComparison.OrdinalIgnoreCase) && CanTakeIn(graph, step, neighbour)
            ? ExpandRoomWithAction(sub, step, neighbour)
            : null;
    }

    private ArchActionItem? ExpandRoomWithAction(ArchSubsystemNode sub, ArchStepNode step, ArchStepNode neighbour)
    {
        var files = RoomFiles(sub, new[] { step.Id, neighbour.Id });
        var with = new[] { neighbour.Id };
        if (files.Count == 0 ||
            RoomEstimate("expand-with", sub, $"{step.Id}+{neighbour.Id}", files, sub.MapFocus,
                (p, e) => _extractionService!.EstimateRoomTokens(sub, step.Id, files, _store.SymbolMap!, sub.MapFocus, p, e, with)) is not { } tokens)
        {
            return null;
        }
        string subId = sub.Id, stepId = step.Id;
        return PaidAction(
            ExpandWithLabel(neighbour.Title), files.Count, tokens,
            new AsyncRelayCommand(() => ExpandRoomAsync(subId, stepId, with)),
            PaidTip($"Asks the model once to map what happens inside \"{step.Title}\" and \"{neighbour.Title}\" as one room (4 to 10 steps), " +
            $"from their code and the code it reaches ({ArchGraphProjector.Plural(files.Count, "file")}). \"{neighbour.Title}\" goes into the room: it leaves this flow, and \"{step.Title}\" " +
            "stands for the room, with its edges. Nothing is sent until you click.", tokens));
    }

    /// <summary>"Expand with "Check Remaining Workers" into a room": the start of an Expand with … action's label.</summary>
    public static string ExpandWithLabel(string neighbourTitle) => $"Expand with \"{neighbourTitle}\" into room";

    /// <summary>The most Expand with … offers a step gets (its nearest neighbours).</summary>
    internal const int MaxExpandWithOffers = 3;

    /// <summary>
    /// Whether <paramref name="neighbour"/> may go into <paramref name="step"/>'s room: in the same flow, with code, and
    /// no room of its own (it would be lost inside another).
    /// </summary>
    private static bool CanTakeIn(ArchLevel1Graph graph, ArchStepNode step, ArchStepNode neighbour)
    {
        if (neighbour.SafeAnchors.Count == 0) return false;
        if (graph.SafeFlows.Any(f => string.Equals(f.ParentStepId, neighbour.Id, StringComparison.OrdinalIgnoreCase))) return false;
        var tree = ArchRoomTree.From(graph);
        // In the same room as the step (a lobby step of an older map may have no flow id while another has the lobby's).
        bool sameRoom = tree != null
            ? string.Equals(tree.RoomOfStep(neighbour.Id)?.FlowId, tree.RoomOfStep(step.Id)?.FlowId, StringComparison.OrdinalIgnoreCase)
            : string.Equals(neighbour.FlowId, step.FlowId, StringComparison.OrdinalIgnoreCase);
        if (!sameRoom) return false;
        return tree?.Rooms.Any(r => string.Equals(r.ParentStepId, neighbour.Id, StringComparison.OrdinalIgnoreCase)) != true;
    }

    /// <summary>
    /// Whether <paramref name="step"/> may get a room, by the rules the suggestions use (<see cref="ArchRoomSignals"/>):
    /// it has anchors, no room hangs from it (saved or derived from a hand-over), and its room is not at
    /// <see cref="ArchRoomSignals.MaxRoomDepth"/>.
    /// </summary>
    private static bool CanExpand(ArchLevel1Graph graph, ArchStepNode step)
    {
        if (step.SafeAnchors.Count == 0) return false;
        if (graph.SafeFlows.Any(f => string.Equals(f.ParentStepId, step.Id, StringComparison.OrdinalIgnoreCase))) return false;
        var tree = ArchRoomTree.From(graph);
        if (tree?.Rooms.Any(r => string.Equals(r.ParentStepId, step.Id, StringComparison.OrdinalIgnoreCase)) == true) return false;
        return (tree?.RoomOfStep(step.Id)?.Depth ?? 0) < ArchRoomSignals.MaxRoomDepth;
    }

    /// <summary>
    /// The paid Expand into a room of <paramref name="stepId"/>: the new room hangs from the step and opens. With
    /// <paramref name="withStepIds"/> (Expand with …), the room maps those neighbours too, and they go into it.
    /// </summary>
    public Task ExpandRoomAsync(string subsystemId, string stepId, IReadOnlyList<string>? withStepIds = null) => OnFreshFilesAsync(() => ExpandRoomCoreAsync(subsystemId, stepId, withStepIds));

    private async Task ExpandRoomCoreAsync(string subsystemId, string stepId, IReadOnlyList<string>? withStepIds)
    {
        var architecture = _store.Current;
        var symbolMap = _store.SymbolMap;
        if (!_view.IsLive || architecture == null || symbolMap == null || _extractionService == null) return;
        var sub = ArchRecordQueries.FindSubsystem(architecture, subsystemId);
        var step = sub?.Level1Graph?.Steps.FirstOrDefault(s => string.Equals(s.Id, stepId, StringComparison.OrdinalIgnoreCase));
        var (profile, effort) = ResolveArchitectureLlm();
        if (sub?.Level1Graph is not { } level1 || step == null || !CanExpand(level1, step)) return;
        // The neighbours taken in, as they are now (one deleted or given a room meanwhile is left out).
        var with = (withStepIds ?? Array.Empty<string>())
            .Select(id => level1.Steps.FirstOrDefault(s => string.Equals(s.Id, id, StringComparison.OrdinalIgnoreCase)))
            .OfType<ArchStepNode>()
            .Where(n => !string.Equals(n.Id, step.Id, StringComparison.OrdinalIgnoreCase) && CanTakeIn(level1, step, n))
            .ToList();
        var withIds = with.Select(n => n.Id).ToList();
        string what = with.Count == 0 ? $"\"{step.Title}\"" : $"\"{step.Title}\" and {string.Join(" and ", with.Select(n => $"\"{n.Title}\""))}";
        var call = new PaidCall(ArchLlmOperation.ExpandRoom, $"Expand {what} into a room", sub.Id,
            $"Mapping what happens inside {what}…", $"Expanding {step.Title} · {ModelName}",
            TargetId: step.Id, WithTargetIds: withIds.Count > 0 ? withIds : null, ShowsMapping: true,
            MappingScope: new ArchMappingScope(StepIds: withIds.Prepend(step.Id).ToList()));
        if (RefusedWithoutModel(profile, call)) return;

        var files = RoomFiles(sub, withIds.Prepend(step.Id));
        await RunPaidCallAsync(call, async stop =>
        {
            var result = await _extractionService.ExpandRoomAsync(
                sub, step.Id, files, symbolMap, profile, effort, sub.MapFocus, architecture.LastSyncedCommitSha, architecture.SyncedBranch,
                withStepIds: withIds.Count > 0 ? withIds : null, ct: stop).ConfigureAwait(false);
            stop.ThrowIfCancellationRequested(); // Stop: nothing of the answer is saved

            string? roomId = null;
            bool stepGone = true;
            // One change: the room, and with Expand with … the neighbours (and their pins) into the step.
            if (!await CommitPaidAsync(architecture, current =>
            {
                var (next, id, gone) = ArchPatchReconciler.ExpandRoom(current, sub.Id, step.Id, step.Title, result.Added, withIds);
                roomId = id;
                stepGone = gone;
                return next;
            }).ConfigureAwait(false)) return;

            if (roomId == null)
            {
                await _dispatcher.InvokeAsync(() => _view.StatusMessage = stepGone
                    ? $"\"{step.Title}\" was deleted while the model ran; its room was not added."
                    : result.Added.Steps.Count == 0
                        ? $"The model found no inner steps worth a room in \"{step.Title}\"."
                        : $"The model found only {ArchGraphProjector.Plural(result.Added.Steps.Count, "inner step")} in \"{step.Title}\", too few for a room (at least {ArchRoomTree.MinRoomSteps}); the map is unchanged.");
                return;
            }
            await _refresh.EvaluateAndApplyReportAsync(workspaceRoot: null, CancellationToken.None).ConfigureAwait(false);
            await ShowRoomAsync(sub.Id, roomId, with.Count == 0 ? $"\"{step.Title}\" now has a room" : $"{what} are now one room, \"{step.Title}\"");
        });
    }

    // ------------------------------------------------------------------ Remap this room

    /// <summary>The paid "Remap this room" action of a room (the lobby too), or null when it cannot be mapped.</summary>
    public ArchActionItem? RemapRoomAction(ArchSubsystemNode sub, string flowId)
    {
        if (sub.Level1Graph is not { } graph || ArchRoomTree.From(graph) is not { } tree || tree.Find(flowId) is not { } room) return null;
        var files = RoomFiles(sub, tree.StepIdsOf(room.FlowId));
        if (files.Count == 0) return null;
        string? focus = RoomFocus(graph, room.FlowId) ?? sub.MapFocus;
        if (RoomEstimate("remap", sub, room.FlowId, files, focus, (p, e) => _extractionService!.EstimateRoomRemapTokens(sub, room.FlowId, files, _store.SymbolMap!, focus, p, e)) is not { } tokens) return null;
        string subId = sub.Id, id = room.FlowId;
        return PaidAction(
            RemapRoomLabel, null, tokens,
            new AsyncRelayCommand(() => RemapRoomAsync(subId, id)),
            PaidTip($"Maps the {room.Title} room again from its code and replaces its steps; the other rooms stay as they are. " +
            "Pinned steps and the positions of steps that come back are kept. Nothing is sent until you click.", tokens)) with { IsSecondary = true };
    }

    private static string? RoomFocus(ArchLevel1Graph graph, string flowId) =>
        graph.SafeFlows.FirstOrDefault(f => string.Equals(f.Id, flowId, StringComparison.OrdinalIgnoreCase))?.MapFocus;

    /// <summary>The paid Remap this room of <paramref name="flowId"/>.</summary>
    public Task RemapRoomAsync(string subsystemId, string flowId) => OnFreshFilesAsync(() => RemapRoomCoreAsync(subsystemId, flowId));

    private async Task RemapRoomCoreAsync(string subsystemId, string flowId)
    {
        var architecture = _store.Current;
        var symbolMap = _store.SymbolMap;
        if (!_view.IsLive || architecture == null || symbolMap == null || _extractionService == null) return;
        var sub = ArchRecordQueries.FindSubsystem(architecture, subsystemId);
        var (profile, effort) = ResolveArchitectureLlm();
        if (sub?.Level1Graph is not { } graph || ArchRoomTree.From(graph)?.Find(flowId) is not { } room) return;
        var call = new PaidCall(ArchLlmOperation.RemapRoom, $"Remap the {room.Title} room", sub.Id,
            $"Mapping the {room.Title} room again…", $"Remapping {room.Title} · {ModelName}", TargetId: room.FlowId, ShowsMapping: true,
            MappingScope: new ArchMappingScope(RoomFlowId: room.FlowId));
        if (RefusedWithoutModel(profile, call)) return;

        var files = RoomFiles(sub, ArchRoomTree.From(graph)!.StepIdsOf(room.FlowId));
        await RunPaidCallAsync(call, async stop =>
        {
            var result = await _extractionService.RemapRoomAsync(
                sub, room.FlowId, files, symbolMap, profile, effort, RoomFocus(graph, room.FlowId) ?? sub.MapFocus,
                architecture.LastSyncedCommitSha, architecture.SyncedBranch, ct: stop).ConfigureAwait(false);
            stop.ThrowIfCancellationRequested(); // Stop: nothing of the answer is saved
            bool changed = false, roomGone = true;
            if (!await CommitPaidAsync(architecture, current =>
            {
                var next = ArchPatchReconciler.UpdateLevel1(current, sub.Id, flow =>
                {
                    roomGone = ArchRoomTree.From(flow)?.Find(room.FlowId) == null;
                    return ArchPatchReconciler.ReplaceRoom(flow, result.Added, room.FlowId);
                });
                changed = !ReferenceEquals(next, current);
                return next;
            }).ConfigureAwait(false)) return;

            if (!changed)
            {
                await _dispatcher.InvokeAsync(() => _view.StatusMessage = roomGone
                    ? $"The {room.Title} room was deleted while the model ran; the answer was not used."
                    : $"The model returned no steps for {room.Title}; the room is unchanged.");
                return;
            }
            await _refresh.EvaluateAndApplyReportAsync(workspaceRoot: null, CancellationToken.None).ConfigureAwait(false);
            await ShowRoomAsync(sub.Id, room.FlowId, $"Remapped the {room.Title} room");
        });
    }

    // ------------------------------------------------------------------ Map this area

    /// <summary>The paid "Map this area" action of a group of code no step covers or reaches, or null.</summary>
    public ArchActionItem? MapAreaAction(ArchSubsystemNode sub, ArchUnmappedArea area)
    {
        var symbolMap = _store.SymbolMap;
        if (_extractionService == null || symbolMap == null || sub.Level1Graph == null) return null;
        // The prompt names the project's summary, note and focus: an edit of any of them changes the estimate.
        string promptText = $"{sub.Summary}|{sub.InvariantNote}|{sub.MapFocus}";
        // The call is Map the rest's (ExtendAsync): its outline is cut to the Map budget, not the Room budget.
        if (RoomEstimate("area", sub, area.Id, area.Files, promptText, (p, e) => _extractionService.EstimateExtendTokens(sub, area.Files, symbolMap, p, e),
                ArchMapTuning.MapTokenBudget) is not { } tokens) return null;
        string subId = sub.Id, areaId = area.Id;
        return PaidAction(
            $"{MapAreaLabel} {area.Title}", area.Files.Count, tokens,
            new AsyncRelayCommand(() => MapAreaAsync(subId, areaId)),
            PaidTip($"Asks the model once to map only the {ArchGraphProjector.Plural(area.Files.Count, "file")} of {area.Title} (code no step covers or reaches) as a room of its own " +
            "beside the lobby. Nothing mapped changes. Nothing is sent until you click.", tokens));
    }

    /// <summary>The paid Map this area of <paramref name="areaId"/> (Map the rest over that area's files only).</summary>
    public Task MapAreaAsync(string subsystemId, string areaId) => OnFreshFilesAsync(() => MapAreaCoreAsync(subsystemId, areaId));

    private async Task MapAreaCoreAsync(string subsystemId, string areaId)
    {
        var architecture = _store.Current;
        var symbolMap = _store.SymbolMap;
        if (!_view.IsLive || architecture == null || symbolMap == null || _extractionService == null) return;
        var sub = ArchRecordQueries.FindSubsystem(architecture, subsystemId);
        var (profile, effort) = ResolveArchitectureLlm();
        if (sub?.Level1Graph is not { } graph) return;
        var area = RoomSignalsOf(sub).Areas.FirstOrDefault(a => string.Equals(a.Id, areaId, StringComparison.OrdinalIgnoreCase));
        if (area == null) return;
        var call = new PaidCall(ArchLlmOperation.MapArea, $"Map the {area.Title} area", sub.Id,
            $"Mapping the {area.Title} area…", $"Mapping {area.Title} · {ModelName}", TargetId: area.Id, ShowsMapping: true,
            MappingScope: new ArchMappingScope(AreaId: area.Id));
        if (RefusedWithoutModel(profile, call)) return;

        // Hashed as sent, as Map the rest does: files the model finds no step in leave the areas until their outline changes.
        var sent = CheckedFiles(area.Files);
        await RunPaidCallAsync(call, async stop =>
        {
            var result = await _extractionService.ExtendAsync(
                sub, area.Files, symbolMap, profile, effort, architecture.LastSyncedCommitSha, architecture.SyncedBranch, ct: stop).ConfigureAwait(false);
            stop.ThrowIfCancellationRequested(); // Stop: nothing of the answer is saved
            // The area's room is the flow of the steps it adds (a map of one flow also gains its "Main flow" then).
            // The steps before the answer is added, read in the commit: steps added while the model ran are not the area's.
            var stepsBefore = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int added = 0, joined = 0;
            bool changed = false;
            if (!await CommitPaidAsync(architecture, current =>
            {
                stepsBefore.UnionWith(ArchRecordQueries.FindSubsystem(current, sub.Id)?.Level1Graph?.Steps.Select(s => s.Id) ?? Array.Empty<string>());
                // Only files the model saw the code of count as holding no step; path-only ones stay in the area.
                var (next, count, joinedCount) = ArchPatchReconciler.AppendToRecord(current, result.Added, result.Seen(sent));
                added = count;
                joined = joinedCount;
                changed = !ReferenceEquals(next, current);
                return next;
            }).ConfigureAwait(false)) return;

            if (added == 0)
            {
                // No step, but the files sent still count as seen: the area may be gone, so the map is evaluated and redrawn.
                if (changed) await _refresh.EvaluateAndApplyReportAsync(workspaceRoot: null, CancellationToken.None).ConfigureAwait(false);
                await _dispatcher.InvokeAsync(() =>
                {
                    _view.StatusMessage = $"The model found no behavior worth a step in the {area.Title} area.";
                    if (changed) _view.RequestReproject();
                });
                return;
            }
            await _refresh.EvaluateAndApplyReportAsync(workspaceRoot: null, CancellationToken.None).ConfigureAwait(false);
            var after = _store.Current is { } now ? ArchRecordQueries.FindSubsystem(now, sub.Id)?.Level1Graph : null;
            var (flows, firstNew) = NewFlowsOf(after, stepsBefore);
            string tooFew = joined > 0
                ? $" {ArchGraphProjector.Plural(joined, "step")} joined the flow they link to: too few for a room (at least {ArchRoomTree.MinRoomSteps})."
                : string.Empty;
            // A new room (a flow of new steps only) opens as the area's room; steps that only joined a mapped flow are
            // shown there, selected, and not called a room.
            bool newRoom = flows.Count > 0 && after != null &&
                           !after.Steps.Any(s => stepsBefore.Contains(s.Id) && string.Equals(s.FlowId, flows[0].Id, StringComparison.OrdinalIgnoreCase));
            if (newRoom)
            {
                await ShowRoomAsync(sub.Id, flows[0].Id, $"Mapped the {area.Title} area as a room");
                if (tooFew.Length > 0) await _dispatcher.InvokeAsync(() => _view.StatusMessage += tooFew);
                return;
            }
            await _dispatcher.InvokeAsync(() =>
            {
                bool open = ViewUnmoved();
                if (open) Navigator?.EnterFlow(sub.Id);
                if (open && flows.Count > 0 && Navigator != null) Navigator.OpenRoom(flows[0].Id, firstNew);
                else
                {
                    _view.RequestReproject();
                    if (open && firstNew != null) Navigator?.SetSelection(firstNew);
                }
                string where = flows.Count > 0 ? $" to '{flows[0].Title}'" : string.Empty;
                _view.StatusMessage = $"Added {ArchGraphProjector.Plural(added, "step")} from the {area.Title} area{where}.{tooFew}" + OpenToSee(open, sub.Id, sub.Title);
                _exact.Start(sub.Id, force: true);
            });
        });
    }

    // ------------------------------------------------------------------ Shared

    /// <summary>Opens <paramref name="flowId"/>'s room of <paramref name="subsystemId"/> and says what happened.</summary>
    private Task ShowRoomAsync(string subsystemId, string flowId, string what) => _dispatcher.InvokeAsync(() =>
    {
        // Opened only when the user is still where the call started; otherwise redrawn and named.
        bool open = ViewUnmoved();
        if (open) Navigator?.EnterFlow(subsystemId);
        if (open && Navigator != null) Navigator.ShowFlow(flowId);
        else _view.RequestReproject();
        var now = _store.Current;
        var room = now != null ? ArchRoomTree.From(ArchRecordQueries.FindSubsystem(now, subsystemId)?.Level1Graph)?.Find(flowId) : null;
        string where = now != null ? ArchRecordQueries.FindSubsystem(now, subsystemId)?.Title ?? subsystemId : subsystemId;
        _view.StatusMessage = room == null ? $"{what}." + OpenToSee(open, subsystemId, where)
            : open ? $"{what}: showing '{room.Title}' ({ArchGraphProjector.Plural(room.StepCount, "step")})."
            : $"{what}: the '{room.Title}' room is in {where}." + OpenToSee(open, subsystemId, where);
        _exact.Start(subsystemId, force: true);
    });
}
