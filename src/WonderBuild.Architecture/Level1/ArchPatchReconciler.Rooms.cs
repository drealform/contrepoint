using System;
using System.Collections.Generic;
using System.Linq;

using WonderBuild.Architecture.Anchors;
namespace WonderBuild.Architecture.Level1;

public static partial class ArchPatchReconciler
{
    /// <summary>
    /// Expand into a room: every step of <paramref name="incoming"/> joins one new flow (the room) entered from
    /// <paramref name="parentStepId"/>, titled by the answer's first flow title (else <paramref name="fallbackTitle"/>).
    /// Nothing mapped changes. Unlike Map the rest, a room step anchored where a mapped step is stays its own step: a
    /// room shows the inside of a step's code. Ids already taken count up; edges may link to mapped steps; portals are
    /// added once. A graph of one flow first becomes its lobby ("Main flow"). Returns the same instance when no step
    /// is added, with the room's flow id otherwise.
    /// </summary>
    public static (ArchLevel1Graph Graph, string? RoomFlowId) AppendRoom(
        ArchLevel1Graph existing, ArchLevel1Graph incoming, string parentStepId, string fallbackTitle)
    {
        ArgumentNullException.ThrowIfNull(existing);
        ArgumentNullException.ThrowIfNull(incoming);
        if (incoming.Steps.Count == 0 || !existing.Steps.Any(s => string.Equals(s.Id, parentStepId, StringComparison.OrdinalIgnoreCase)))
        {
            return (existing, null);
        }

        string subsystemId = existing.SubsystemId;
        var steps = existing.Steps.ToList();
        var ids = new HashSet<string>(steps.Select(s => s.Id), StringComparer.OrdinalIgnoreCase);
        var flows = existing.SafeFlows.ToList();
        var flowIds = new HashSet<string>(flows.Select(f => f.Id), StringComparer.OrdinalIgnoreCase);
        if (flows.Count == 0) steps = AddMainFlow(flows, flowIds, steps, subsystemId);

        string title = incoming.SafeFlows.FirstOrDefault()?.Title is { Length: > 0 } t ? t : fallbackTitle;
        // The parent step can be in no flow (a graph whose steps were never assigned): the room still hangs from it.
        string roomId = ArchGraphIds.Unique(ArchSymbolUtilities.CreateSlugId($"flow:{subsystemId}", title), flowIds);
        flows.Add(new ArchLevel1Flow(roomId, title, ParentStepId: steps.First(s => string.Equals(s.Id, parentStepId, StringComparison.OrdinalIgnoreCase)).Id));
        // The model's room hint on the parent is answered by the room: it no longer shows in the step's inspector.
        steps = steps.Select(s => s.RoomHint != null && string.Equals(s.Id, parentStepId, StringComparison.OrdinalIgnoreCase) ? s with { RoomHint = null } : s).ToList();

        var idRemap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var inc in incoming.Steps)
        {
            string id = ArchGraphIds.Unique(inc.Id, ids);
            idRemap[inc.Id] = id;
            steps.Add(inc with { Id = id, SubsystemId = subsystemId, FlowId = roomId, SavedX = null, SavedY = null, IsUserPinned = false });
        }

        var (edges, portals) = AddEdgesAndPortals(existing, incoming, idRemap, ids);
        var mappedFiles = (existing.MappedFiles ?? Array.Empty<string>())
            .Concat(incoming.MappedFiles ?? Array.Empty<string>())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        var next = NormalizeFlows(existing with { Steps = steps, Edges = edges, Portals = portals, MappedFiles = mappedFiles, Flows = flows });
        return (next, roomId);
    }

    /// <summary>
    /// A whole-flow answer (Remap flow, Update) knows nothing of the rooms the user made with Expand into a room (a flow
    /// with a stored <see cref="ArchLevel1Flow.ParentStepId"/>), so its steps are not in it. Each such room is kept, with
    /// its steps, positions, edges, portals and the rooms inside it, when the answer returned none of its steps (else the
    /// model's version of it wins) and its step is still there:
    /// <list type="bullet">
    /// <item>by id (the merge keeps a step's id when the model returns it with the same id or the same first anchor);</item>
    /// <item>else the step of the answer that shares the most code anchors with it; the room hangs from that step now.</item>
    /// </list>
    /// A room whose step is gone goes too. Steps that "Expand with …" took into the room's step and that the answer
    /// returned again (their first anchor is one of the room step's anchors) are taken in again.
    /// </summary>
    internal static ArchLevel1Graph KeepExpandedRooms(ArchLevel1Graph existing, IReadOnlySet<string> answered, ArchLevel1Graph merged)
    {
        var expanded = existing.SafeFlows.Where(f => f.ParentStepId != null && !f.IsMain).ToList();
        if (expanded.Count == 0) return merged;

        var oldById = existing.Steps.GroupBy(s => s.Id, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var steps = merged.Steps.ToList();
        var ids = new HashSet<string>(steps.Select(s => s.Id), StringComparer.OrdinalIgnoreCase);
        var flows = (merged.Flows ?? Array.Empty<ArchLevel1Flow>()).ToList();
        var rename = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var kept = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var takeIn = new List<(string Host, List<string> Taken)>();
        // The steps a room hangs from now: a step found by its code for a room never takes a second one.
        var hosting = new HashSet<string>(flows.Select(f => f.ParentStepId).OfType<string>(), StringComparer.OrdinalIgnoreCase);
        // The step each kept room hung from, and the step of the answer it hangs from now.
        var newHost = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        // INVARIANT: a step already hosting a room is skipped only when choosing a room's host (one room per step found
        // by its code); an edge to a renamed step still follows it there (excludeHosting: false).
        string? HostOf(string oldHostId, bool excludeHosting = true)
        {
            if (rename.TryGetValue(oldHostId, out var renamed)) return renamed;
            if (ids.Contains(oldHostId)) return oldHostId;
            if (!oldById.TryGetValue(oldHostId, out var old) || old.SafeAnchors.Count == 0) return null;
            var keys = new HashSet<string>(old.SafeAnchors.Select(AnchorKey), StringComparer.OrdinalIgnoreCase);
            // Only the answer's steps: a kept room's steps share their host's code and must never stand for a host.
            return merged.Steps.Where(s => !excludeHosting || !hosting.Contains(s.Id))
                .Select(s => (Step: s, Shared: s.SafeAnchors.Count(a => keys.Contains(AnchorKey(a)))))
                .Where(x => x.Shared > 0).OrderByDescending(x => x.Shared).Select(x => x.Step.Id).FirstOrDefault();
        }

        // Outer rooms first: a room inside a kept room hangs from one of its kept steps.
        for (bool progress = true; progress;)
        {
            progress = false;
            foreach (var room in expanded.Where(f => !kept.Contains(f.Id) && !answered.Contains(f.Id)))
            {
                if (HostOf(room.ParentStepId!) is not { } host) continue;
                kept.Add(room.Id);
                hosting.Add(host);
                newHost[room.ParentStepId!] = host;
                progress = true;
                foreach (var step in existing.Steps.Where(s => string.Equals(s.FlowId, room.Id, StringComparison.OrdinalIgnoreCase)))
                {
                    string id = ArchGraphIds.Unique(step.Id, ids);
                    if (!string.Equals(id, step.Id, StringComparison.Ordinal)) rename[step.Id] = id;
                    steps.Add(step with { Id = id });
                }
                int at = flows.FindIndex(f => string.Equals(f.Id, room.Id, StringComparison.OrdinalIgnoreCase));
                var flow = room with { ParentStepId = host };
                if (at >= 0) flows[at] = flow; else flows.Add(flow);

                // The steps taken in with it, returned again by the model: in again.
                if (oldById.TryGetValue(room.ParentStepId!, out var oldHost) && oldHost.SafeAnchors.Count > 1)
                {
                    var takenKeys = new HashSet<string>(oldHost.SafeAnchors.Skip(1).Select(AnchorKey), StringComparer.OrdinalIgnoreCase);
                    // A step in no flow is the lobby's.
                    string? lobby = flows.FirstOrDefault(f => f.IsMain)?.Id;
                    string? FlowOf(ArchStepNode s) => s.FlowId ?? lobby;
                    var hostFlow = FlowOf(steps.First(s => string.Equals(s.Id, host, StringComparison.OrdinalIgnoreCase)));
                    var taken = merged.Steps
                        .Where(s => !string.Equals(s.Id, host, StringComparison.OrdinalIgnoreCase) &&
                                    string.Equals(FlowOf(s), hostFlow, StringComparison.OrdinalIgnoreCase) &&
                                    s.SafeAnchors.FirstOrDefault() is { } first && takenKeys.Contains(AnchorKey(first)) &&
                                    !expanded.Any(f => string.Equals(f.ParentStepId, s.Id, StringComparison.OrdinalIgnoreCase)))
                        .Select(s => s.Id)
                        .ToList();
                    if (taken.Count > 0) takeIn.Add((host, taken));
                }
            }
        }
        if (kept.Count == 0) return merged;

        // The kept rooms' edges (inside them, and to the steps still on the map) and portals.
        string Id(string id) => rename.TryGetValue(id, out var r) ? r : id;
        var keptSteps = new HashSet<string>(existing.Steps.Where(s => s.FlowId != null && kept.Contains(s.FlowId)).Select(s => s.Id), StringComparer.OrdinalIgnoreCase);
        var edges = merged.Edges.ToList();
        var edgeKeys = new HashSet<(string, string, bool)>(edges.Select(ArchEdgeKeys.MergeKey));
        foreach (var edge in existing.Edges.Where(e => keptSteps.Contains(e.SourceStepId) || keptSteps.Contains(e.TargetStepId)))
        {
            string from = keptSteps.Contains(edge.SourceStepId) ? Id(edge.SourceStepId) : HostOrSame(edge.SourceStepId);
            string to = keptSteps.Contains(edge.TargetStepId) ? Id(edge.TargetStepId) : HostOrSame(edge.TargetStepId);
            if (!ids.Contains(from) || !ids.Contains(to) || string.Equals(from, to, StringComparison.OrdinalIgnoreCase)) continue;
            if (edgeKeys.Add(ArchEdgeKeys.MergeKey(from, to, edge.IsErrorBranch))) edges.Add(edge with { SourceStepId = from, TargetStepId = to });
        }
        // A step outside the rooms keeps its id, or moved to the step of the answer that took its code.
        string HostOrSame(string id) =>
            ids.Contains(id) ? id : newHost.TryGetValue(id, out var host) ? host : HostOf(id, excludeHosting: false) ?? id;
        // A deleted or allowed pair with a kept room step names it by its id now, and its other end as its edges do.
        string? KeptKey(string key) =>
            ArchEdgeKeys.TryParse(key, out var a, out var b, out _) && (keptSteps.Contains(a) || keptSteps.Contains(b))
                ? ArchEdgeKeys.Rewrite(key, end => keptSteps.Contains(end) ? Id(end) : HostOrSame(end))
                : key;
        var portals = (merged.Portals ?? Array.Empty<ArchExternalPortal>()).ToList();
        var portalIds = new HashSet<string>(portals.Select(p => p.Id), StringComparer.OrdinalIgnoreCase);
        portals.AddRange((existing.Portals ?? Array.Empty<ArchExternalPortal>())
            .Where(p => p.FromStepId != null && keptSteps.Contains(p.FromStepId) && portalIds.Add(p.Id))
            .Select(p => p with { FromStepId = Id(p.FromStepId!) }));

        // The lobby: a kept room needs a flow beside it (else the map reads as one flow and the room is flattened into it).
        // Steps in no flow are the lobby's, as Expand into a room makes them.
        if (flows.FirstOrDefault(f => f.IsMain) is { } main) steps = steps.Select(s => s.FlowId == null ? s with { FlowId = main.Id } : s).ToList();
        else steps = AddMainFlow(flows, new HashSet<string>(flows.Select(f => f.Id), StringComparer.OrdinalIgnoreCase), steps, merged.SubsystemId);

        // Their code is mapped: the files of the kept steps stay in the flow's files.
        var mappedFiles = (merged.MappedFiles ?? Array.Empty<string>())
            .Concat(existing.Steps.Where(s => keptSteps.Contains(s.Id)).SelectMany(s => s.SafeAnchors).Select(a => a.RelativeFilePath))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        // Pairs the user deleted keep naming the kept steps by the ids they have now.
        var removedKeys = merged.RemovedEdgeKeys?.Select(KeptKey).OfType<string>()
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        // So do the divergences the user allowed: else they come back as not allowed on the renamed steps.
        var allowedKeys = merged.AllowedDivergenceKeys?.Select(KeptKey).OfType<string>()
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        var graph = merged with
        {
            Steps = steps, Edges = edges, Portals = portals, Flows = flows, MappedFiles = mappedFiles,
            RemovedEdgeKeys = removedKeys, AllowedDivergenceKeys = allowedKeys
        };
        foreach (var (host, taken) in takeIn) graph = TakeIntoRoomStep(graph, host, taken);
        return graph;
    }

    /// <summary>The flows an answer returns steps of (its rooms, by the existing ids once matched by title).</summary>
    internal static IReadOnlySet<string> AnsweredFlows(ArchLevel1Graph incoming) =>
        new HashSet<string>(incoming.Steps.Select(s => s.FlowId).OfType<string>(), StringComparer.OrdinalIgnoreCase);

    /// <summary>The steps of the rooms expanded from a step (and the rooms inside them) that <paramref name="answered"/> does not return.</summary>
    internal static IReadOnlySet<string> StepsOfUnansweredExpandedRooms(ArchLevel1Graph existing, IReadOnlySet<string> answered)
    {
        var rooms = new HashSet<string>(existing.SafeFlows
            .Where(f => f.ParentStepId != null && !f.IsMain && !answered.Contains(f.Id))
            .Select(f => f.Id), StringComparer.OrdinalIgnoreCase);
        return new HashSet<string>(existing.Steps.Where(s => s.FlowId != null && rooms.Contains(s.FlowId)).Select(s => s.Id), StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Remove this room: the room <paramref name="flowId"/> and every room inside it go, with their steps, the edges to
    /// them and their portals. The step it hung from stays (a plain step again, with what it had). Not the lobby; the
    /// same instance when there is no such room.
    /// </summary>
    public static ArchLevel1Graph RemoveRoom(ArchLevel1Graph graph, string flowId)
    {
        ArgumentNullException.ThrowIfNull(graph);
        if (ArchRoomTree.From(graph) is not { } tree || tree.Find(flowId) is not { IsMain: false } room) return graph;
        var gone = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var queue = new Queue<ArchRoom>(new[] { room });
        while (queue.Count > 0)
        {
            var r = queue.Dequeue();
            if (!gone.Add(r.FlowId)) continue;
            foreach (var child in tree.ChildrenOf(r.FlowId)) queue.Enqueue(child);
        }
        var goneSteps = new HashSet<string>(gone.SelectMany(tree.StepIdsOf), StringComparer.OrdinalIgnoreCase);
        return NormalizeFlows(graph with
        {
            Steps = graph.Steps.Where(s => !goneSteps.Contains(s.Id)).ToList(),
            Edges = graph.Edges.Where(e => !goneSteps.Contains(e.SourceStepId) && !goneSteps.Contains(e.TargetStepId)).ToList(),
            Portals = graph.Portals?.Where(p => p.FromStepId == null || !goneSteps.Contains(p.FromStepId)).ToList(),
            Flows = graph.Flows?.Where(f => !gone.Contains(f.Id)).ToList(),
            // Deleted and allowed pairs of the removed steps go too: a room expanded again may reuse their ids.
            RemovedEdgeKeys = graph.RemovedEdgeKeys?.Where(k => !ArchEdgeKeys.Touches(k, goneSteps)).ToList(),
            AllowedDivergenceKeys = graph.AllowedDivergenceKeys?.Where(k => !ArchEdgeKeys.Touches(k, goneSteps)).ToList()
        });
    }

    /// <summary>
    /// <see cref="RemoveRoom(ArchLevel1Graph, string)"/> on <paramref name="subsystemId"/>'s flow, dropping the removed
    /// steps (and pins of the removed rooms) from the selected scope. The same instance when nothing changes.
    /// </summary>
    public static WorkspaceArchitectureRecord RemoveRoom(WorkspaceArchitectureRecord record, string subsystemId, string flowId)
    {
        ArgumentNullException.ThrowIfNull(record);
        return UpdateLevel1(record, subsystemId, graph => RemoveRoom(graph, flowId));
    }

    /// <summary>
    /// Remove flow map: <paramref name="subsystemId"/>'s flow goes with every room, step, edge and portal in it, and the
    /// pins of its steps and rooms leave the selected scope; the project is unmapped again (Map flow). Its map focus
    /// text stays for the next mapping. The same instance when the project has no flow.
    /// </summary>
    public static WorkspaceArchitectureRecord RemoveFlowMap(WorkspaceArchitectureRecord record, string subsystemId)
    {
        ArgumentNullException.ThrowIfNull(record);
        if (!record.Subsystems.Any(s => string.Equals(s.Id, subsystemId, StringComparison.OrdinalIgnoreCase) && s.Level1Graph != null)) return record;
        var subsystems = record.Subsystems
            .Select(sub => string.Equals(sub.Id, subsystemId, StringComparison.OrdinalIgnoreCase) ? sub with { Level1Graph = null } : sub)
            .ToList();
        return record with { Subsystems = subsystems, SelectedNodeIds = ArchRoomPins.Prune(subsystems, record.SelectedNodeIds), UpdatedAtUtc = DateTime.UtcNow };
    }

    /// <summary>
    /// Expand with …: the neighbouring <paramref name="takenIds"/> went into the room of <paramref name="roomStepId"/>, so
    /// that one step now stands for all of them. They leave the flow; their anchors join the room step's (so its code,
    /// staleness and scope still cover them). Their edges move to the step of the room that maps their code
    /// (<see cref="InnerStepOf"/>), so the map still shows where they lead (a ghost of that step beside the room step),
    /// else to the room step; an edge between them and the room step, or one already there, goes. Their portals move to
    /// the room step. Same instance when none of them is in the graph.
    /// </summary>
    public static ArchLevel1Graph TakeIntoRoomStep(ArchLevel1Graph graph, string roomStepId, IReadOnlyCollection<string> takenIds)
    {
        ArgumentNullException.ThrowIfNull(graph);
        var taken = new HashSet<string>(takenIds.Where(id => !string.Equals(id, roomStepId, StringComparison.OrdinalIgnoreCase)), StringComparer.OrdinalIgnoreCase);
        var host = graph.Steps.FirstOrDefault(s => string.Equals(s.Id, roomStepId, StringComparison.OrdinalIgnoreCase));
        if (host == null || !graph.Steps.Any(s => taken.Contains(s.Id))) return graph;

        var takenSteps = graph.Steps.Where(s => taken.Contains(s.Id)).ToList();
        string Moved(string id) => taken.Contains(id) ? host.Id : id;
        // The room hanging from the host: a step taken in is seen through the room step that maps its code, if one does.
        var roomFlow = graph.SafeFlows.FirstOrDefault(f => string.Equals(f.ParentStepId, host.Id, StringComparison.OrdinalIgnoreCase));
        var roomSteps = roomFlow == null
            ? new List<ArchStepNode>()
            : graph.Steps.Where(s => string.Equals(s.FlowId, roomFlow.Id, StringComparison.OrdinalIgnoreCase)).ToList();
        var inner = takenSteps
            .Select(s => (s.Id, Inner: InnerStepOf(s, roomSteps)))
            .Where(x => x.Inner != null)
            .ToDictionary(x => x.Id, x => x.Inner!, StringComparer.OrdinalIgnoreCase);
        // An edge between a step taken in and a step outside: to that step's inner step. One with the host stays inside it.
        string MovedEnd(string id, string other) =>
            taken.Contains(id) && !taken.Contains(other) && !string.Equals(other, host.Id, StringComparison.OrdinalIgnoreCase) &&
            inner.TryGetValue(id, out var to)
                ? to
                : Moved(id);
        var anchors = host.SafeAnchors
            .Concat(takenSteps.SelectMany(s => s.SafeAnchors))
            .GroupBy(a => (a.RelativeFilePath.ToLowerInvariant(), a.SymbolPath))
            .Select(g => g.First())
            .ToList();
        // The user's notes on the steps taken in stay, after the host's own.
        var notes = new[] { host.InvariantNote }.Concat(takenSteps.Select(s => s.InvariantNote))
            .Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => n!.Trim()).Distinct(StringComparer.Ordinal).ToList();
        var steps = graph.Steps
            .Where(s => !taken.Contains(s.Id))
            .Select(s => ReferenceEquals(s, host) ? s with { Anchors = anchors, InvariantNote = notes.Count == 0 ? null : string.Join("\n", notes) } : s)
            .ToList();
        // Edges that now join the same two steps the same way merge into one, in the place of the first: the one the user
        // edited or allowed wins, then one with a label (it says more), then the first.
        int Rank(ArchStepEdge e) => (e.IsUserEdited || e.IsUserAllowed ? 0 : 2) + (string.IsNullOrWhiteSpace(e.ConditionLabel) ? 1 : 0);
        var edges = new List<ArchStepEdge>();
        var origins = new List<ArchStepEdge>();
        var at = new Dictionary<(string, string, bool), int>();
        foreach (var edge in graph.Edges)
        {
            var moved = edge with
            {
                SourceStepId = MovedEnd(edge.SourceStepId, edge.TargetStepId),
                TargetStepId = MovedEnd(edge.TargetStepId, edge.SourceStepId)
            };
            if (string.Equals(moved.SourceStepId, moved.TargetStepId, StringComparison.OrdinalIgnoreCase)) continue;
            var key = ArchEdgeKeys.MergeKey(moved);
            if (!at.TryGetValue(key, out int index))
            {
                at[key] = edges.Count;
                edges.Add(moved);
                origins.Add(edge);
                continue;
            }
            if (Rank(edge) < Rank(origins[index]))
            {
                edges[index] = moved;
                origins[index] = edge;
            }
        }
        // A portal the host and a step taken in both had is kept once.
        var portals = graph.Portals?
            .Select(p => p.FromStepId != null && taken.Contains(p.FromStepId) ? p with { FromStepId = host.Id } : p)
            .GroupBy(p => (p.TargetSubsystemId.ToLowerInvariant(), p.TargetStepId?.ToLowerInvariant(), p.Label, p.IsIncoming, p.FromStepId?.ToLowerInvariant()))
            .Select(g => g.First())
            .ToList();
        // Divergences the user allowed between a step taken in and another stay allowed, now from or to the host.
        var allowed = graph.AllowedDivergenceKeys?.Select(k => ArchEdgeKeys.Rewrite(k, MovedEnd)).OfType<string>()
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        // So do the pairs the user deleted: an Update must not bring them back between the host and the other step.
        var removedKeys = graph.RemovedEdgeKeys?.Select(k => ArchEdgeKeys.Rewrite(k, MovedEnd)).OfType<string>()
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        // A step taken in never has a room of its own (CanTakeIn); a room hanging from one would hang from the host.
        var flows = graph.Flows?.Select(f => f.ParentStepId != null && taken.Contains(f.ParentStepId) ? f with { ParentStepId = host.Id } : f).ToList();
        return NormalizeFlows(graph with
        {
            Steps = steps, Edges = edges, Portals = portals, Flows = flows, AllowedDivergenceKeys = allowed, RemovedEdgeKeys = removedKeys
        });
    }

    /// <summary>
    /// The step of <paramref name="roomSteps"/> that maps <paramref name="step"/>'s code: the most anchors on the same
    /// symbols, then the most on a symbol inside one of its symbols (or around one) in the same file; the first listed on
    /// a tie. Null when none shares its code.
    /// </summary>
    internal static string? InnerStepOf(ArchStepNode step, IReadOnlyList<ArchStepNode> roomSteps)
    {
        if (step.SafeAnchors.Count == 0 || roomSteps.Count == 0) return null;
        var keys = new HashSet<string>(step.SafeAnchors.Select(AnchorKey), StringComparer.OrdinalIgnoreCase);
        var symbols = step.SafeAnchors
            .Select(a => (File: ArchSymbolUtilities.NormalizeRelativePath(a.RelativeFilePath), Symbol: ArchSymbolUtilities.StripSignatureParameters(a.SymbolPath)))
            .ToList();
        bool Nested(ArchAnchor a)
        {
            string file = ArchSymbolUtilities.NormalizeRelativePath(a.RelativeFilePath);
            string symbol = ArchSymbolUtilities.StripSignatureParameters(a.SymbolPath);
            return symbols.Any(s => string.Equals(s.File, file, StringComparison.OrdinalIgnoreCase) &&
                                    (symbol.StartsWith(s.Symbol + ".", StringComparison.Ordinal) || s.Symbol.StartsWith(symbol + ".", StringComparison.Ordinal)));
        }
        return roomSteps
            .Select((s, i) => (s.Id, i,
                Same: s.SafeAnchors.Count(a => keys.Contains(AnchorKey(a))),
                Near: s.SafeAnchors.Count(a => !keys.Contains(AnchorKey(a)) && Nested(a))))
            .Where(x => x.Same + x.Near > 0)
            .OrderByDescending(x => x.Same).ThenByDescending(x => x.Near).ThenBy(x => x.i)
            .Select(x => x.Id)
            .FirstOrDefault();
    }

    /// <summary>
    /// The pins of steps taken into a room step move to that step (<see cref="TakeIntoRoomStep"/>), so the pinned code
    /// stays in the next run's scope; the record as it is when none of them was pinned.
    /// </summary>
    public static WorkspaceArchitectureRecord MovePinsToRoomStep(WorkspaceArchitectureRecord record, string roomStepId, IReadOnlyCollection<string> takenIds)
    {
        ArgumentNullException.ThrowIfNull(record);
        if (record.SelectedNodeIds is not { Count: > 0 } pins || !pins.Any(p => takenIds.Contains(p, StringComparer.OrdinalIgnoreCase))) return record;
        var moved = pins.Select(p => takenIds.Contains(p, StringComparer.OrdinalIgnoreCase) ? roomStepId : p)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        return record with { SelectedNodeIds = moved };
    }

    /// <summary>
    /// Remap this room: the steps of <paramref name="flowId"/> become <paramref name="incoming"/>'s. A returned step
    /// with a room step's id or first anchor keeps that step's id, position and pinned title and note; room steps not
    /// returned go (unless pinned by the user) with their edges; steps outside the room, the room's own flow (title,
    /// door, focus) and the rooms hanging from the room's steps stay. Same instance when the answer has no step.
    /// </summary>
    public static ArchLevel1Graph ReplaceRoom(ArchLevel1Graph existing, ArchLevel1Graph incoming, string flowId)
    {
        ArgumentNullException.ThrowIfNull(existing);
        ArgumentNullException.ThrowIfNull(incoming);
        var tree = ArchRoomTree.From(existing);
        if (incoming.Steps.Count == 0 || tree?.Find(flowId) is not { } room) return existing;

        var roomIds = new HashSet<string>(tree.StepIdsOf(room.FlowId), StringComparer.OrdinalIgnoreCase);
        var old = existing.Steps.Where(s => roomIds.Contains(s.Id)).ToList();
        var oldById = old.ToDictionary(s => s.Id, StringComparer.OrdinalIgnoreCase);
        var oldByAnchor = new Dictionary<string, ArchStepNode>(StringComparer.OrdinalIgnoreCase);
        foreach (var step in old)
        {
            if (step.SafeAnchors.FirstOrDefault() is { } first) oldByAnchor.TryAdd(AnchorKey(first), step);
        }

        var outside = existing.Steps.Where(s => !roomIds.Contains(s.Id)).ToList();
        var ids = new HashSet<string>(outside.Select(s => s.Id), StringComparer.OrdinalIgnoreCase);
        // Room steps that stay even when the answer drops them: pinned by the user, or a door another room hangs from.
        // Their ids are kept free, so a new step's id never takes one.
        var parentSteps = new HashSet<string>(existing.SafeFlows.Select(f => f.ParentStepId).OfType<string>(), StringComparer.OrdinalIgnoreCase);
        var preserved = old.Where(s => s.IsUserPinned || parentSteps.Contains(s.Id)).ToList();
        var reserved = new HashSet<string>(preserved.Select(s => s.Id), StringComparer.OrdinalIgnoreCase);
        var idRemap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var kept = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var roomSteps = new List<ArchStepNode>();
        foreach (var inc in incoming.Steps)
        {
            var prev = oldById.TryGetValue(inc.Id, out var byId) ? byId
                : inc.SafeAnchors.FirstOrDefault() is { } a && oldByAnchor.TryGetValue(AnchorKey(a), out var byAnchor) ? byAnchor
                : null;
            if (prev != null && !kept.Add(prev.Id)) prev = null;
            string id = prev?.Id ?? inc.Id;
            if (prev == null)
            {
                // Every old room id is taken for a step that matched none: a later step may match that old step by anchor.
                for (int n = 2; ids.Contains(id) || reserved.Contains(id) || oldById.ContainsKey(id); n++) id = $"{inc.Id}-{n}";
            }
            ids.Add(id);
            idRemap[inc.Id] = id;
            bool pinned = prev is { IsUserPinned: true };
            roomSteps.Add(inc with
            {
                Id = id,
                SubsystemId = existing.SubsystemId,
                FlowId = room.FlowId,
                Title = pinned ? prev!.Title : inc.Title,
                BehaviorSummary = pinned && !string.IsNullOrWhiteSpace(prev!.BehaviorSummary) ? prev.BehaviorSummary : inc.BehaviorSummary,
                Kind = pinned ? prev!.Kind : inc.Kind,
                InvariantNote = pinned ? prev!.InvariantNote : inc.InvariantNote ?? prev?.InvariantNote,
                IsUserPinned = prev?.IsUserPinned ?? false,
                SavedX = prev?.SavedX,
                SavedY = prev?.SavedY
            });
        }
        foreach (var keep in preserved.Where(s => !kept.Contains(s.Id)))
        {
            if (ids.Add(keep.Id)) roomSteps.Add(keep);
        }

        // The room's steps take the place of its old ones in the list; edges touching a removed step go.
        var steps = new List<ArchStepNode>();
        bool placed = false;
        foreach (var step in existing.Steps)
        {
            if (!roomIds.Contains(step.Id)) steps.Add(step);
            else if (!placed)
            {
                steps.AddRange(roomSteps);
                placed = true;
            }
        }
        var live = new HashSet<string>(steps.Select(s => s.Id), StringComparer.OrdinalIgnoreCase);
        // Edges inside the room are the answer's now; edges between the room and the rest stay while both ends do.
        // The old room's portals go with it (the answer brings the room's own), except ones from a step that stays.
        var keptRoomSteps = new HashSet<string>(roomSteps.Select(s => s.Id), StringComparer.OrdinalIgnoreCase);
        // An edge between a room step that goes and a step outside the room (one led to its ghost) follows that step's
        // code to the new step that maps it, else ends at the room's door; it goes only when neither is there.
        string? Follow(string id, string other)
        {
            if (live.Contains(id) || !roomIds.Contains(id) || roomIds.Contains(other) || !oldById.TryGetValue(id, out var gone)) return id;
            string? target = InnerStepOf(gone, roomSteps) ?? (room.ParentStepId is { } door && live.Contains(door) ? door : null);
            return target == null || string.Equals(target, other, StringComparison.OrdinalIgnoreCase) ? null : target;
        }
        // Edges that stay where they are come first: one that moved onto the same pair never replaces them (their label
        // and the user's edits stay).
        var stayed = new List<ArchStepEdge>();
        var moved = new List<ArchStepEdge>();
        foreach (var edge in existing.Edges)
        {
            if (Follow(edge.SourceStepId, edge.TargetStepId) is not { } from || Follow(edge.TargetStepId, edge.SourceStepId) is not { } to) continue;
            if (string.Equals(from, edge.SourceStepId, StringComparison.Ordinal) && string.Equals(to, edge.TargetStepId, StringComparison.Ordinal)) stayed.Add(edge);
            else moved.Add(edge with { Id = ArchStepEdge.IdFor(from, to, edge.IsErrorBranch), SourceStepId = from, TargetStepId = to });
        }
        var followedKeys = new HashSet<(string, string, bool)>(stayed.Select(e => ArchEdgeKeys.MergeKey(e)));
        var followed = stayed.Concat(moved.Where(e => followedKeys.Add(ArchEdgeKeys.MergeKey(e)))).ToList();
        // The pairs the user deleted or allowed follow their edges the same way (a key whose step goes stays as it was).
        string FollowKey(string end, string other) => Follow(end, other) ?? end;
        var removedKeys = existing.RemovedEdgeKeys?.Select(k => ArchEdgeKeys.Rewrite(k, FollowKey)).OfType<string>()
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var allowedKeys = existing.AllowedDivergenceKeys?.Select(k => ArchEdgeKeys.Rewrite(k, FollowKey)).OfType<string>()
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var trimmed = existing with
        {
            RemovedEdgeKeys = removedKeys,
            AllowedDivergenceKeys = allowedKeys,
            Edges = followed
                .Where(e => live.Contains(e.SourceStepId) && live.Contains(e.TargetStepId))
                .Where(e => !(roomIds.Contains(e.SourceStepId) && roomIds.Contains(e.TargetStepId)) || e.IsUserEdited || e.IsUserAllowed)
                .ToList(),
            Portals = (existing.Portals ?? Array.Empty<ArchExternalPortal>())
                .Where(p => p.FromStepId == null || !roomIds.Contains(p.FromStepId) || (keptRoomSteps.Contains(p.FromStepId) && preserved.Any(s => string.Equals(s.Id, p.FromStepId, StringComparison.OrdinalIgnoreCase))))
                .ToList()
        };
        var (edges, portals) = AddEdgesAndPortals(trimmed, incoming, idRemap, live);
        var mappedFiles = (existing.MappedFiles ?? Array.Empty<string>())
            .Concat(incoming.MappedFiles ?? Array.Empty<string>())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        return NormalizeFlows(trimmed with { Steps = steps, Edges = edges, Portals = portals, MappedFiles = mappedFiles });
    }

    /// <summary>
    /// <paramref name="existing"/>'s edges plus <paramref name="incoming"/>'s (ids remapped, both ends in
    /// <paramref name="ids"/>, no deleted pair, no duplicate), and its portals plus the new ones not already there.
    /// </summary>
    private static (List<ArchStepEdge> Edges, List<ArchExternalPortal> Portals) AddEdgesAndPortals(
        ArchLevel1Graph existing, ArchLevel1Graph incoming, IReadOnlyDictionary<string, string> idRemap, HashSet<string> ids)
    {
        var removedPairs = new HashSet<string>(existing.RemovedEdgeKeys ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase);
        var edges = existing.Edges.ToList();
        var seen = new HashSet<string>(edges.Select(EdgeKey), StringComparer.OrdinalIgnoreCase);
        // A branch the user edited keeps the user's edge; a pair they toggled keeps it on the branch they left it, unless
        // the answer has both branches (as an Update does).
        var toggles = new UserToggles(edges, incoming.Edges, idRemap);
        foreach (var edge in incoming.Edges)
        {
            string src = idRemap.TryGetValue(edge.SourceStepId, out var s) ? s : edge.SourceStepId;
            string tgt = idRemap.TryGetValue(edge.TargetStepId, out var t) ? t : edge.TargetStepId;
            if (!ids.Contains(src) || !ids.Contains(tgt) || string.Equals(src, tgt, StringComparison.OrdinalIgnoreCase)) continue;
            string pair = ArchEdgeKeys.Pair(src, tgt);
            if (ArchStepEdge.IsRemoved(removedPairs, pair, edge.IsErrorBranch) || toggles.Overrides(pair, edge.IsErrorBranch) ||
                !seen.Add(EdgeKey(pair, edge.IsErrorBranch))) continue;
            edges.Add(edge with { Id = ArchStepEdge.IdFor(src, tgt, edge.IsErrorBranch), SourceStepId = src, TargetStepId = tgt });
        }

        var portals = (existing.Portals ?? Array.Empty<ArchExternalPortal>()).ToList();
        var portalIds = new HashSet<string>(portals.Select(p => p.Id), StringComparer.OrdinalIgnoreCase);
        int nextPortal = portals.Count;
        foreach (var portal in incoming.Portals ?? Array.Empty<ArchExternalPortal>())
        {
            string? from = portal.FromStepId != null && idRemap.TryGetValue(portal.FromStepId, out var mapped) && ids.Contains(mapped) ? mapped : null;
            // The same link from another step is another portal: each room shows its own steps' portals.
            if (portals.Any(p => string.Equals(p.TargetSubsystemId, portal.TargetSubsystemId, StringComparison.OrdinalIgnoreCase) &&
                                 string.Equals(p.TargetStepId, portal.TargetStepId, StringComparison.OrdinalIgnoreCase) &&
                                 p.IsIncoming == portal.IsIncoming &&
                                 string.Equals(p.FromStepId, from, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }
            string id;
            do { id = $"portal:{existing.SubsystemId}:{++nextPortal}"; } while (!portalIds.Add(id));
            portals.Add(portal with { Id = id, FromStepId = from });
        }
        return (edges, portals);
    }

    /// <summary>
    /// The one way a project's map changes: <paramref name="change"/> on the map of <paramref name="subsystemId"/> as it is
    /// in <paramref name="record"/> now (so edits made while a model ran stay), then the map's rules, whatever the change:
    /// its flows normalized and its edge ids unique (<see cref="NormalizeFlows"/>), and pins that point at nothing any
    /// more dropped (<see cref="ArchRoomPins.Prune"/>). The same record when nothing changes.
    /// </summary>
    public static WorkspaceArchitectureRecord UpdateLevel1(
        WorkspaceArchitectureRecord record, string subsystemId, Func<ArchLevel1Graph, ArchLevel1Graph> change) =>
        UpdateLevel1(record, subsystemId, flow => (change(flow), null));

    /// <summary>
    /// <see cref="UpdateLevel1(WorkspaceArchitectureRecord, string, Func{ArchLevel1Graph, ArchLevel1Graph})"/> for a
    /// change that also moves pins (a step taken into another: its pin goes to that step).
    /// </summary>
    public static WorkspaceArchitectureRecord UpdateLevel1(
        WorkspaceArchitectureRecord record, string subsystemId,
        Func<ArchLevel1Graph, (ArchLevel1Graph Graph, IReadOnlyDictionary<string, string>? MovedPins)> change)
    {
        ArgumentNullException.ThrowIfNull(record);
        ArgumentNullException.ThrowIfNull(change);
        bool changed = false;
        IReadOnlyDictionary<string, string>? moved = null;
        var subsystems = record.Subsystems.Select(sub =>
        {
            if (!string.Equals(sub.Id, subsystemId, StringComparison.OrdinalIgnoreCase) || sub.Level1Graph is not { } flow) return sub;
            var (next, movedPins) = change(flow);
            if (ReferenceEquals(next, flow)) return sub;
            changed = true;
            moved = movedPins;
            return sub with { Level1Graph = NormalizeFlows(next) };
        }).ToList();
        if (!changed) return record;
        var pins = (record.SelectedNodeIds ?? Array.Empty<string>())
            .Select(p => moved != null && moved.TryGetValue(p, out var to) ? to : p);
        return record with { Subsystems = subsystems, SelectedNodeIds = ArchRoomPins.Prune(subsystems, pins), UpdatedAtUtc = DateTime.UtcNow };
    }

    /// <summary>
    /// Expand into a room, as one change: the answer's steps (<paramref name="added"/>) become a room hanging from
    /// <paramref name="stepId"/> (<see cref="AppendRoom"/>); with "Expand with …" the neighbours <paramref name="withIds"/>
    /// go into the step (<see cref="TakeIntoRoomStep"/>) and their pins move to it. The room's flow id is null when no
    /// room was added (StepGone: the step was deleted while the model ran). An answer with fewer than
    /// <see cref="ArchRoomTree.MinRoomSteps"/> steps changes nothing, neighbours included: too few for a room.
    /// </summary>
    public static (WorkspaceArchitectureRecord Record, string? RoomFlowId, bool StepGone) ExpandRoom(
        WorkspaceArchitectureRecord record, string subsystemId, string stepId, string stepTitle, ArchLevel1Graph added,
        IReadOnlyCollection<string>? withIds = null)
    {
        ArgumentNullException.ThrowIfNull(record);
        ArgumentNullException.ThrowIfNull(added);
        var with = withIds ?? Array.Empty<string>();
        string? roomId = null;
        bool stepGone = true;
        if (added.Steps.Count < ArchRoomTree.MinRoomSteps)
        {
            bool present = record.Subsystems.Any(sub => string.Equals(sub.Id, subsystemId, StringComparison.OrdinalIgnoreCase)
                && sub.Level1Graph?.Steps.Any(s => string.Equals(s.Id, stepId, StringComparison.OrdinalIgnoreCase)) == true);
            return (record, null, !present);
        }
        var next = UpdateLevel1(record, subsystemId, flow =>
        {
            stepGone = !flow.Steps.Any(s => string.Equals(s.Id, stepId, StringComparison.OrdinalIgnoreCase));
            var (graph, id) = AppendRoom(flow, added, stepId, stepTitle);
            roomId = id;
            if (id == null || with.Count == 0) return (graph, null);
            var moved = with.Distinct(StringComparer.OrdinalIgnoreCase).ToDictionary(t => t, _ => stepId, StringComparer.OrdinalIgnoreCase);
            return (TakeIntoRoomStep(graph, stepId, with), moved);
        });
        return (next, roomId, stepGone);
    }

    /// <summary>
    /// Gives a map of loose steps its lobby: a "Main flow" (an id not in <paramref name="flowIds"/>), first among
    /// <paramref name="flows"/>; every step in no flow joins it. Returns the steps.
    /// </summary>
    private static List<ArchStepNode> AddMainFlow(List<ArchLevel1Flow> flows, ISet<string> flowIds, IEnumerable<ArchStepNode> steps, string subsystemId)
    {
        string main = ArchGraphIds.Unique(ArchSymbolUtilities.CreateSlugId($"flow:{subsystemId}", "Main flow"), flowIds);
        flows.Insert(0, new ArchLevel1Flow(main, "Main flow", IsMain: true));
        return steps.Select(s => s.FlowId == null ? s with { FlowId = main } : s).ToList();
    }
}
