using System;
using System.Collections.Generic;
using System.Linq;

using WonderBuild.Architecture.Anchors;
namespace WonderBuild.Architecture.Level1;

/// <summary>
/// Merges an incoming validated Level 1 patch in place: preserves existing step IDs, canonical top-left
/// <c>(SavedX, SavedY)</c> coordinates, all <see cref="ArchStepNode.IsUserPinned"/> titles/invariants, user-allowed
/// and user-edited edges, user-allowed divergence keys, and prunes orphan <c>SelectedNodeIds</c>.
/// </summary>
public static partial class ArchPatchReconciler
{
    public static ArchLevel1Graph MergeLevel1(ArchLevel1Graph? existing, ArchLevel1Graph incoming)
    {
        ArgumentNullException.ThrowIfNull(incoming);
        if (existing == null)
        {
            return NormalizeFlows(incoming);
        }
        incoming = MatchFlowsByTitle(existing, incoming);

        // The rooms the user expanded from a step that the answer does not return are kept whole (KeepExpandedRooms):
        // the answer's steps never take one of their steps by id or first anchor, and their edited steps are not carried
        // over here, where they would make the room look answered and land outside it.
        var answered = AnsweredFlows(incoming);
        var keptRoomSteps = StepsOfUnansweredExpandedRooms(existing, answered);
        var existingById = existing.Steps.Where(s => !keptRoomSteps.Contains(s.Id))
            .GroupBy(s => s.Id, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var existingByPrimaryAnchor = new Dictionary<string, ArchStepNode>(StringComparer.OrdinalIgnoreCase);
        foreach (var step in existing.Steps.Where(s => !keptRoomSteps.Contains(s.Id)))
        {
            var first = step.SafeAnchors.FirstOrDefault();
            if (first != null)
            {
                string anchorKey = AnchorKey(first);
                existingByPrimaryAnchor.TryAdd(anchorKey, step);
            }
        }

        // Remap incoming step IDs to existing step IDs when matched by primary anchor
        var idRemap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var mergedSteps = new List<ArchStepNode>(incoming.Steps.Count);
        var mergedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var inc in incoming.Steps)
        {
            ArchStepNode? prev = null;
            if (existingById.TryGetValue(inc.Id, out var byId))
            {
                prev = byId;
            }
            else if (inc.SafeAnchors.FirstOrDefault() is { } firstAnchor &&
                     existingByPrimaryAnchor.TryGetValue(AnchorKey(firstAnchor), out var byAnchor))
            {
                prev = byAnchor;
            }

            string stableId = prev?.Id ?? inc.Id;
            idRemap[inc.Id] = stableId;
            if (!mergedIds.Add(stableId)) continue;

            mergedSteps.Add(new ArchStepNode(
                Id: stableId,
                SubsystemId: incoming.SubsystemId,
                Title: prev is { IsUserPinned: true } ? prev.Title : inc.Title,
                BehaviorSummary: prev is { IsUserPinned: true } && !string.IsNullOrWhiteSpace(prev.BehaviorSummary)
                    ? prev.BehaviorSummary
                    : inc.BehaviorSummary,
                Kind: prev is { IsUserPinned: true } ? prev.Kind : inc.Kind,
                Anchors: inc.SafeAnchors,
                InvariantNote: prev is { IsUserPinned: true }
                    ? prev.InvariantNote
                    : (inc.InvariantNote ?? prev?.InvariantNote),
                IsUserPinned: prev?.IsUserPinned ?? false,
                SavedX: prev?.SavedX ?? inc.SavedX,
                SavedY: prev?.SavedY ?? inc.SavedY,
                // The model's flow wins; a step it gave none keeps the one it had.
                FlowId: inc.FlowId ?? prev?.FlowId,
                RoomHint: inc.RoomHint ?? prev?.RoomHint));
        }

        // Preserve user-pinned steps not present in the LLM patch
        foreach (var prev in existing.Steps.Where(s => !keptRoomSteps.Contains(s.Id)))
        {
            if (prev.IsUserPinned && mergedIds.Add(prev.Id))
            {
                mergedSteps.Add(prev);
            }
        }

        var mergedEdges = new List<ArchStepEdge>();
        var seenEdges = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // The user's hand corrections win: an edited edge replaces the model's edge between the same two steps on the
        // same branch (a normal and an error edge between one pair are two edges, as the validator keys them), and a
        // pair whose edge the user deleted is not brought back. A model edge on a branch the graph had no edge on, where
        // the pair's only edge is an edited one on the other branch, is the edge the user toggled: the edited one wins.
        var removedPairs = new HashSet<string>(existing.RemovedEdgeKeys ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase);
        var editedByPair = existing.Edges
            .Where(e => e.IsUserEdited)
            .GroupBy(EdgeKey, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var existingEdgeKeys = new HashSet<string>(existing.Edges.Select(EdgeKey), StringComparer.OrdinalIgnoreCase);
        // The model's own branches of each pair: when it returns both, neither is the user's toggled edge.
        var incomingEdgeKeys = new HashSet<string>(incoming.Edges.Select(e =>
        {
            string s = idRemap.TryGetValue(e.SourceStepId, out var ms) ? ms : e.SourceStepId;
            string t = idRemap.TryGetValue(e.TargetStepId, out var mt) ? mt : e.TargetStepId;
            return EdgeKey(ArchEdgeKeys.Pair(s, t), e.IsErrorBranch);
        }), StringComparer.OrdinalIgnoreCase);
        ArchStepEdge? EditedFor(string pair, bool isError)
        {
            if (editedByPair.TryGetValue(EdgeKey(pair, isError), out var same)) return same;
            if (existingEdgeKeys.Contains(EdgeKey(pair, isError)) || incomingEdgeKeys.Contains(EdgeKey(pair, !isError))) return null;
            return editedByPair.TryGetValue(EdgeKey(pair, !isError), out var toggled) ? toggled : null;
        }

        foreach (var incEdge in incoming.Edges)
        {
            string src = idRemap.TryGetValue(incEdge.SourceStepId, out var mappedSrc) ? mappedSrc : incEdge.SourceStepId;
            string tgt = idRemap.TryGetValue(incEdge.TargetStepId, out var mappedTgt) ? mappedTgt : incEdge.TargetStepId;
            if (!mergedIds.Contains(src) || !mergedIds.Contains(tgt) || string.Equals(src, tgt, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string pair = ArchEdgeKeys.Pair(src, tgt);
            if (ArchStepEdge.IsRemoved(removedPairs, pair, incEdge.IsErrorBranch)) continue;

            var edge = EditedFor(pair, incEdge.IsErrorBranch)
                ?? incEdge with { Id = ArchStepEdge.IdFor(src, tgt, incEdge.IsErrorBranch), SourceStepId = src, TargetStepId = tgt };
            if (!seenEdges.Add(EdgeKey(pair, edge.IsErrorBranch))) continue;
            mergedEdges.Add(edge);
        }

        // Edited edges the model no longer returns stay, while both steps do.
        foreach (var edited in editedByPair.Values)
        {
            if (mergedIds.Contains(edited.SourceStepId) && mergedIds.Contains(edited.TargetStepId) &&
                seenEdges.Add(EdgeKey(edited)))
            {
                mergedEdges.Add(edited);
            }
        }

        // Preserve user-allowed edges whose endpoints still exist
        foreach (var prevEdge in existing.Edges)
        {
            if (prevEdge.IsUserAllowed &&
                mergedIds.Contains(prevEdge.SourceStepId) &&
                mergedIds.Contains(prevEdge.TargetStepId))
            {
                if (seenEdges.Add(EdgeKey(prevEdge)))
                {
                    mergedEdges.Add(prevEdge);
                }
            }
        }

        var allowedKeys = (existing.AllowedDivergenceKeys ?? Array.Empty<string>())
            .Concat(incoming.AllowedDivergenceKeys ?? Array.Empty<string>())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        // A flow both have takes the model's title and keeps the user's focus text and its door step; the lobby is the
        // model's when it names one, else the graph keeps its own.
        bool incomingNamesMain = incoming.SafeFlows.Any(f => f.IsMain);
        var existingFlows = existing.SafeFlows.GroupBy(f => f.Id, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var mergedFlows = existing.SafeFlows
            .Concat(incoming.SafeFlows)
            .GroupBy(f => f.Id, StringComparer.OrdinalIgnoreCase)
            .Select(g =>
            {
                var last = g.Last();
                existingFlows.TryGetValue(g.Key, out var prevFlow);
                return last with
                {
                    ParentStepId = last.ParentStepId ?? prevFlow?.ParentStepId,
                    MapFocus = last.MapFocus ?? prevFlow?.MapFocus,
                    IsMain = incomingNamesMain ? incoming.SafeFlows.Any(f => f.IsMain && string.Equals(f.Id, g.Key, StringComparison.OrdinalIgnoreCase)) : prevFlow?.IsMain ?? false
                };
            })
            .ToList();

        // A portal names its step by the answer's id: the merged id, or none when that step is gone.
        string? PortalStep(string? id) =>
            id == null ? null
            : (idRemap.TryGetValue(id, out var mapped) ? mapped : id) is { } stable && mergedIds.Contains(stable) ? stable : null;
        var portals = (incoming.Portals ?? existing.Portals ?? Array.Empty<ArchExternalPortal>())
            .Select(p => p.FromStepId == null ? p : p with { FromStepId = PortalStep(p.FromStepId) })
            .ToList();

        return NormalizeFlows(KeepExpandedRooms(existing, answered, new ArchLevel1Graph(
            SubsystemId: incoming.SubsystemId,
            Steps: mergedSteps,
            Edges: mergedEdges,
            Portals: portals,
            MappedFiles: incoming.MappedFiles ?? existing.MappedFiles ?? Array.Empty<string>(),
            SyncedCommitSha: incoming.SyncedCommitSha ?? existing.SyncedCommitSha,
            SyncedAtUtc: incoming.SyncedAtUtc == default ? DateTime.UtcNow : incoming.SyncedAtUtc,
            AllowedDivergenceKeys: allowedKeys,
            SyncedBranch: incoming.SyncedBranch ?? existing.SyncedBranch,
            // The kept steps keep their saved positions, so the flow keeps the layout version they were made under.
            LayoutVersion: existing.LayoutVersion,
            RemovedEdgeKeys: existing.RemovedEdgeKeys,
            Flows: mergedFlows,
            NoStepFiles: existing.NoStepFiles)));
    }

    /// <summary>
    /// Adds <paramref name="incoming"/> (a Map the rest answer: new steps for files no step covered) to
    /// <paramref name="existing"/> without touching what it has: every existing step, edge, flow, portal and position
    /// stays. A new step anchored where an existing step's primary anchor is folds into that step; a new id that is taken
    /// counts up. A flow with the title of an existing flow joins it; new steps in no flow share "More behavior". A new
    /// flow with fewer than <see cref="ArchRoomTree.MinRoomSteps"/> steps is no room: its steps join the flow of the mapped
    /// steps they share edges with, else the lobby. A graph that had no flows gets its steps put in "Main flow" first, so the new flows sit beside it. The
    /// mapped files become both sets; the graph's baseline stamps stay the existing ones (each new anchor carries its
    /// own). <paramref name="sent"/> (the files the call sent, with their outline hashes) that no step anchors afterwards
    /// go to <see cref="ArchLevel1Graph.NoStepFiles"/>.
    /// </summary>
    public static ArchLevel1Graph AppendLevel1(ArchLevel1Graph existing, ArchLevel1Graph incoming, IReadOnlyList<ArchCheckedFile>? sent = null) =>
        AppendLevel1Core(existing, incoming, sent).Graph;

    /// <summary><see cref="AppendLevel1"/>, with how many new steps joined an existing flow as too few for a room.</summary>
    private static (ArchLevel1Graph Graph, int JoinedSteps) AppendLevel1Core(ArchLevel1Graph existing, ArchLevel1Graph incoming, IReadOnlyList<ArchCheckedFile>? sent)
    {
        ArgumentNullException.ThrowIfNull(existing);
        ArgumentNullException.ThrowIfNull(incoming);
        var mappedFiles = (existing.MappedFiles ?? Array.Empty<string>())
            .Concat(incoming.MappedFiles ?? Array.Empty<string>())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        // No new step: no flow, edge or portal is added, but the files sent still count as seen.
        if (incoming.Steps.Count == 0)
        {
            var known = new HashSet<string>(existing.MappedFiles ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase);
            var seen = mappedFiles.All(known.Contains) ? existing : existing with { MappedFiles = mappedFiles };
            return (WithNoStepFiles(seen, sent), 0);
        }

        string subsystemId = existing.SubsystemId;
        var steps = existing.Steps.ToList();
        var ids = new HashSet<string>(steps.Select(s => s.Id), StringComparer.OrdinalIgnoreCase);
        var byAnchor = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var step in steps)
        {
            if (step.SafeAnchors.FirstOrDefault() is { } first) byAnchor.TryAdd(AnchorKey(first), step.Id);
        }

        var flows = existing.SafeFlows.ToList();
        var flowIds = new HashSet<string>(flows.Select(f => f.Id), StringComparer.OrdinalIgnoreCase);
        var addedFlowIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string AddFlow(string baseId, string title, bool isMain = false)
        {
            if (flows.FirstOrDefault(f => string.Equals(f.Title, title, StringComparison.OrdinalIgnoreCase)) is { } same) return same.Id;
            string id = ArchGraphIds.Unique(baseId, flowIds);
            flows.Add(new ArchLevel1Flow(id, title, IsMain: isMain));
            if (!isMain) addedFlowIds.Add(id);
            return id;
        }

        // A one-flow graph's steps become a flow of their own, or the new flows would be the only ones named. It stays
        // the lobby: the added flows are rooms (an added flow never becomes the lobby).
        if (flows.Count == 0)
        {
            string main = AddFlow(ArchSymbolUtilities.CreateSlugId($"flow:{subsystemId}", "Main flow"), "Main flow", isMain: true);
            steps = steps.Select(s => s.FlowId == null ? s with { FlowId = main } : s).ToList();
        }

        var flowRemap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var flow in incoming.SafeFlows) flowRemap[flow.Id] = AddFlow(flow.Id, flow.Title);

        var idRemap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var inc in incoming.Steps)
        {
            if (inc.SafeAnchors.FirstOrDefault() is { } first && byAnchor.TryGetValue(AnchorKey(first), out var sameStep))
            {
                idRemap[inc.Id] = sameStep;
                continue;
            }

            string id = ArchGraphIds.Unique(inc.Id, ids);
            idRemap[inc.Id] = id;
            if (inc.SafeAnchors.FirstOrDefault() is { } anchor) byAnchor.TryAdd(AnchorKey(anchor), id);

            string flowId = inc.FlowId != null && flowRemap.TryGetValue(inc.FlowId, out var mapped)
                ? mapped
                : AddFlow(ArchSymbolUtilities.CreateSlugId($"flow:{subsystemId}", "More behavior"), "More behavior");
            steps.Add(inc with { Id = id, SubsystemId = subsystemId, FlowId = flowId, SavedX = null, SavedY = null, IsUserPinned = false });
        }

        var (edges, portals) = AddEdgesAndPortals(existing, incoming, idRemap, ids);
        (steps, int joined) = JoinSmallFlows(steps, edges, flows, addedFlowIds, existing.Steps);

        return (WithNoStepFiles(NormalizeFlows(existing with
        {
            Steps = steps,
            Edges = edges,
            Portals = portals,
            MappedFiles = mappedFiles,
            Flows = flows
        }), sent), joined);
    }

    /// <summary>
    /// A flow this append added with fewer than <see cref="ArchRoomTree.MinRoomSteps"/> steps is no room (it would hide
    /// them behind a door and ghosts): its steps join, together, the flow of the mapped steps they share the most edges
    /// with, else the lobby, else the first flow the graph had. In a graph that had no flows that is "Main flow", which
    /// <see cref="NormalizeFlows"/> then drops when nothing else is left beside it. Returns the steps and how many joined.
    /// </summary>
    private static (List<ArchStepNode> Steps, int Joined) JoinSmallFlows(
        List<ArchStepNode> steps, IReadOnlyList<ArchStepEdge> edges, IReadOnlyList<ArchLevel1Flow> flows,
        IReadOnlySet<string> addedFlowIds, IReadOnlyList<ArchStepNode> mappedSteps)
    {
        var small = steps
            .Where(s => s.FlowId != null && addedFlowIds.Contains(s.FlowId))
            .GroupBy(s => s.FlowId!, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() < ArchRoomTree.MinRoomSteps)
            .ToList();
        if (small.Count == 0) return (steps, 0);

        var mapped = new HashSet<string>(mappedSteps.Select(s => s.Id), StringComparer.OrdinalIgnoreCase);
        var flowOf = steps.Where(s => mapped.Contains(s.Id) && s.FlowId != null)
            .ToDictionary(s => s.Id, s => s.FlowId!, StringComparer.OrdinalIgnoreCase);
        string? fallback = flows.FirstOrDefault(f => f.IsMain)?.Id ?? flows.FirstOrDefault(f => !addedFlowIds.Contains(f.Id))?.Id;

        var target = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var group in small)
        {
            var members = new HashSet<string>(group.Select(s => s.Id), StringComparer.OrdinalIgnoreCase);
            // The group moves as one: the mapped flow its steps link to most (an edge between two of them counts for none).
            string? linked = edges
                .Where(e => members.Contains(e.SourceStepId) != members.Contains(e.TargetStepId))
                .Select(e => members.Contains(e.SourceStepId) ? e.TargetStepId : e.SourceStepId)
                .Select(other => flowOf.TryGetValue(other, out var f) ? f : null)
                .OfType<string>()
                .GroupBy(f => f, StringComparer.OrdinalIgnoreCase)
                .OrderByDescending(g => g.Count())
                .Select(g => g.Key)
                .FirstOrDefault();
            if ((linked ?? fallback) is not { } to) continue;
            foreach (var id in members) target[id] = to;
        }

        return (steps.Select(s => target.TryGetValue(s.Id, out var to) ? s with { FlowId = to } : s).ToList(), target.Count);
    }

    /// <summary>
    /// Adds the <paramref name="sent"/> files no step of <paramref name="graph"/> anchors to its
    /// <see cref="ArchLevel1Graph.NoStepFiles"/> (a file listed again takes its new hash), and drops listed files a step
    /// anchors now (so removing that anchor later offers the file again); the same graph when nothing changes.
    /// </summary>
    private static ArchLevel1Graph WithNoStepFiles(ArchLevel1Graph graph, IReadOnlyList<ArchCheckedFile>? sent)
    {
        bool IsAnchored(HashSet<string> anchored, ArchCheckedFile f) => anchored.Contains(ArchSymbolUtilities.NormalizeRelativePath(f.RelativeFilePath));
        if (sent is not { Count: > 0 } && graph.NoStepFiles is not { Count: > 0 }) return graph;
        var anchored = new HashSet<string>(
            graph.Steps.SelectMany(s => s.SafeAnchors).Select(a => ArchSymbolUtilities.NormalizeRelativePath(a.RelativeFilePath)),
            StringComparer.OrdinalIgnoreCase);
        var noStep = (sent ?? Array.Empty<ArchCheckedFile>()).Where(f => !IsAnchored(anchored, f)).ToList();

        var byFile = new Dictionary<string, ArchCheckedFile>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in graph.NoStepFiles ?? Array.Empty<ArchCheckedFile>())
        {
            if (!IsAnchored(anchored, f)) byFile[f.RelativeFilePath] = f;
        }
        foreach (var f in noStep) byFile[f.RelativeFilePath] = f;
        var next = byFile.Values.OrderBy(f => f.RelativeFilePath, StringComparer.OrdinalIgnoreCase).ToList();
        if (next.Count == 0 && graph.NoStepFiles is not { Count: > 0 }) return graph;
        return graph.NoStepFiles is { } before && before.SequenceEqual(next) ? graph : graph with { NoStepFiles = next };
    }

    /// <summary>
    /// An answer's flow whose id the graph does not have but whose title it does is that flow: its id (and its steps')
    /// becomes the graph's, so an Update keeps the flow's lobby flag, door and focus text even when its id was made
    /// another way (an older "Main flow" id, a slug rule changed since).
    /// </summary>
    private static ArchLevel1Graph MatchFlowsByTitle(ArchLevel1Graph existing, ArchLevel1Graph incoming)
    {
        if (incoming.SafeFlows.Count == 0 || existing.SafeFlows.Count == 0) return incoming;
        var existingIds = new HashSet<string>(existing.SafeFlows.Select(f => f.Id), StringComparer.OrdinalIgnoreCase);
        var remap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var flow in incoming.SafeFlows.Where(f => !existingIds.Contains(f.Id)))
        {
            if (existing.SafeFlows.FirstOrDefault(f => string.Equals(f.Title, flow.Title, StringComparison.OrdinalIgnoreCase)) is { } same &&
                !incoming.SafeFlows.Any(f => string.Equals(f.Id, same.Id, StringComparison.OrdinalIgnoreCase)))
            {
                remap[flow.Id] = same.Id;
            }
        }
        if (remap.Count == 0) return incoming;
        return incoming with
        {
            Flows = incoming.SafeFlows.Select(f => remap.TryGetValue(f.Id, out var id) ? f with { Id = id } : f).ToList(),
            Steps = incoming.Steps.Select(s => s.FlowId != null && remap.TryGetValue(s.FlowId, out var id) ? s with { FlowId = id } : s).ToList()
        };
    }

    /// <summary>
    /// Keeps the flows some step uses (in their order) and clears step flow ids that name no flow. Fewer than two flows
    /// in use is one flow: flows and step flow ids are dropped, so the graph reads as before flows existed.
    /// </summary>
    /// <para>Every merge ends here, so this is also where edge ids are made unique (<see cref="ArchStepEdge.WithUniqueIds"/>):
    /// a toggled or older edge keeps the id of its pair's normal branch, and a merge can add that branch next to it.</para>
    internal static ArchLevel1Graph NormalizeFlows(ArchLevel1Graph graph)
    {
        var uniqueEdges = ArchStepEdge.WithUniqueIds(graph.Edges);
        if (!ReferenceEquals(uniqueEdges, graph.Edges)) graph = graph with { Edges = uniqueEdges };
        if (graph.SafeFlows.Count == 0 && graph.Steps.All(s => s.FlowId == null)) return graph;

        var used = new HashSet<string>(graph.Steps.Select(s => s.FlowId).OfType<string>(), StringComparer.OrdinalIgnoreCase);
        var flows = graph.SafeFlows.Where(f => used.Contains(f.Id)).ToList();
        bool keep = flows.Count >= 2;
        var known = new HashSet<string>(keep ? flows.Select(f => f.Id) : Array.Empty<string>(), StringComparer.OrdinalIgnoreCase);
        var steps = graph.Steps
            .Select(s => s.FlowId != null && !known.Contains(s.FlowId) ? s with { FlowId = null } : s)
            .ToList();
        return graph with { Steps = steps, Flows = keep ? flows : null };
    }

    /// <summary>
    /// Adds a Map the rest answer (<paramref name="added"/>, only the new part) to the flow of its subsystem as it is in
    /// <paramref name="record"/> now (<see cref="AppendLevel1"/>), so edits made while the model ran stay. Returns the
    /// record unchanged (same instance) when the subsystem has no flow any more or nothing changes, how many steps
    /// the flow gained, and how many of them joined an existing flow as too few for a room of their own.
    /// </summary>
    public static (WorkspaceArchitectureRecord Record, int AddedSteps, int JoinedSteps) AppendToRecord(
        WorkspaceArchitectureRecord record, ArchLevel1Graph added, IReadOnlyList<ArchCheckedFile>? sent = null)
    {
        ArgumentNullException.ThrowIfNull(record);
        ArgumentNullException.ThrowIfNull(added);

        int addedSteps = 0, joinedSteps = 0;
        var next = UpdateLevel1(record, added.SubsystemId, flow =>
        {
            var (appended, joined) = AppendLevel1Core(flow, added, sent);
            addedSteps = appended.Steps.Count - flow.Steps.Count;
            joinedSteps = joined;
            return appended;
        });
        return ReferenceEquals(next, record) ? (record, 0, 0) : (next, addedSteps, joinedSteps);
    }

    /// <summary>
    /// Applies a merged Level 1 graph onto <paramref name="record"/> and prunes any orphan <c>SelectedNodeIds</c>
    /// whose step no longer exists after reconciliation.
    /// </summary>
    public static WorkspaceArchitectureRecord ApplyToRecord(WorkspaceArchitectureRecord record, ArchLevel1Graph incoming)
    {
        ArgumentNullException.ThrowIfNull(record);
        ArgumentNullException.ThrowIfNull(incoming);

        var updatedSubsystems = new List<ArchSubsystemNode>(record.Subsystems.Count);
        foreach (var sub in record.Subsystems)
        {
            if (string.Equals(sub.Id, incoming.SubsystemId, StringComparison.OrdinalIgnoreCase))
            {
                var merged = MergeLevel1(sub.Level1Graph, incoming);
                updatedSubsystems.Add(sub with { Level1Graph = merged });
            }
            else
            {
                updatedSubsystems.Add(sub);
            }
        }

        var prunedSelected = ArchRoomPins.Prune(updatedSubsystems, record.SelectedNodeIds);

        return record with
        {
            Subsystems = updatedSubsystems,
            SelectedNodeIds = prunedSelected,
            UpdatedAtUtc = DateTime.UtcNow
        };
    }

    private static string EdgeKey(ArchStepEdge edge) => EdgeKey(edge.PairKey, edge.IsErrorBranch);

    // A pair and branch as one text, for the merge's sets (never stored).
    private static string EdgeKey(string pair, bool isErrorBranch) => $"{pair}|{isErrorBranch}";

    /// <summary>
    /// The user's toggles among the edges a merge keeps: a model edge on one branch of a pair whose only edited edge is
    /// on the other branch is the edge the user toggled, so the edited one wins, unless the model returns both branches
    /// of that pair (then both are real). The rule MergeLevel1 applies, for the merges that add to the kept edges.
    /// </summary>
    private sealed class UserToggles
    {
        private readonly HashSet<string> _edited;
        private readonly HashSet<string> _incoming;

        public UserToggles(IEnumerable<ArchStepEdge> kept, IEnumerable<ArchStepEdge> incoming, IReadOnlyDictionary<string, string> idRemap)
        {
            _edited = new HashSet<string>(kept.Where(e => e.IsUserEdited).Select(EdgeKey), StringComparer.OrdinalIgnoreCase);
            _incoming = new HashSet<string>(incoming.Select(e =>
            {
                string s = idRemap.TryGetValue(e.SourceStepId, out var ms) ? ms : e.SourceStepId;
                string t = idRemap.TryGetValue(e.TargetStepId, out var mt) ? mt : e.TargetStepId;
                return EdgeKey(ArchEdgeKeys.Pair(s, t), e.IsErrorBranch);
            }), StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>True when the user's edited edge on the other branch of <paramref name="pair"/> stands for this one.</summary>
        public bool Overrides(string pair, bool isErrorBranch) =>
            _edited.Contains(EdgeKey(pair, !isErrorBranch)) && !_incoming.Contains(EdgeKey(pair, !isErrorBranch));
    }

    private static string AnchorKey(ArchAnchor anchor) =>
        $"{ArchSymbolUtilities.NormalizeRelativePath(anchor.RelativeFilePath)}::{ArchSymbolUtilities.StripSignatureParameters(anchor.SymbolPath)}";
}
