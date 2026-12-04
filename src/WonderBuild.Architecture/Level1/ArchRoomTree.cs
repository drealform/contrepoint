using System;
using System.Collections.Generic;
using System.Linq;

namespace WonderBuild.Architecture.Level1;

/// <summary>
/// One flow of a multi-flow Level 1 graph seen as a room: the lobby (<see cref="IsMain"/>), a room entered through a
/// door on <see cref="ParentStepId"/> (a step of <see cref="ParentFlowId"/>), or a top-level room nothing hands over to
/// (both null, not main). <see cref="Depth"/>: 0 for the lobby, 1 for its rooms and the top-level rooms, and so on.
/// </summary>
public sealed record ArchRoom(string FlowId, string Title, string? ParentStepId, string? ParentFlowId, int Depth, bool IsMain, int StepCount);

/// <summary>
/// The rooms of a Level 1 graph mapped as two or more flows (0 tok, recomputed on every draw). Stored
/// <see cref="ArchLevel1Flow.IsMain"/> / <see cref="ArchLevel1Flow.ParentStepId"/> win; otherwise they are derived:
/// <list type="bullet">
/// <item>The lobby is the flow that hands over to the most other flows, then the one handed over to by the fewest,
/// then the one with the most steps, then the first listed.</item>
/// <item>Starting from the lobby, breadth first, a flow that a placed flow hands over to becomes its room; the door is
/// on the placed flow's step with the most hand-overs into it (ties: the first listed step).</item>
/// <item>A flow no placed flow hands over to is a top-level room (the lobby's "Other rooms").</item>
/// </list>
/// Steps in no flow count as the lobby's.
/// </summary>
public sealed class ArchRoomTree
{
    private readonly Dictionary<string, ArchRoom> _byFlow;
    private readonly Dictionary<string, string> _flowOfStep;

    private ArchRoomTree(IReadOnlyList<ArchRoom> rooms, Dictionary<string, string> flowOfStep)
    {
        Rooms = rooms;
        _byFlow = rooms.ToDictionary(r => r.FlowId, StringComparer.OrdinalIgnoreCase);
        _flowOfStep = flowOfStep;
        Main = rooms[0];
    }

    /// <summary>The lobby.</summary>
    public ArchRoom Main { get; }

    /// <summary>Every room in tree order: the lobby, its rooms depth first (by their door step's order), then the top-level rooms.</summary>
    public IReadOnlyList<ArchRoom> Rooms { get; }

    public ArchRoom? Find(string? flowId) => flowId != null && _byFlow.TryGetValue(flowId, out var room) ? room : null;

    /// <summary>The room <paramref name="stepId"/> belongs to (steps in no flow: the lobby); null for an unknown step.</summary>
    public ArchRoom? RoomOfStep(string? stepId) =>
        stepId != null && _flowOfStep.TryGetValue(stepId, out var flowId) ? Find(flowId) : null;

    /// <summary>The ids of the steps in <paramref name="flowId"/>'s room (the lobby's include the steps in no flow).</summary>
    public IEnumerable<string> StepIdsOf(string flowId) =>
        _flowOfStep.Where(kv => string.Equals(kv.Value, flowId, StringComparison.OrdinalIgnoreCase)).Select(kv => kv.Key);

    /// <summary>The rooms entered from a step of <paramref name="flowId"/>.</summary>
    public IReadOnlyList<ArchRoom> ChildrenOf(string flowId) =>
        Rooms.Where(r => string.Equals(r.ParentFlowId, flowId, StringComparison.OrdinalIgnoreCase)).ToList();

    /// <summary>Rooms with no door into them (shown in the lobby's "Other rooms" strip).</summary>
    public IReadOnlyList<ArchRoom> TopLevelRooms => Rooms.Where(r => !r.IsMain && r.ParentFlowId == null).ToList();

    /// <summary>The lobby, then each room down to <paramref name="flowId"/> (just the lobby and it for a top-level room).</summary>
    public IReadOnlyList<ArchRoom> PathTo(string? flowId)
    {
        var path = new List<ArchRoom>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var room = Find(flowId); room != null && seen.Add(room.FlowId); room = Find(room.ParentFlowId)) path.Add(room);
        if (path.Count == 0 || !path[^1].IsMain) path.Add(Main);
        path.Reverse();
        return path;
    }

    /// <summary>True when <paramref name="flowId"/>'s room is pinned in <paramref name="record"/> (<see cref="ArchRoomPins"/>).</summary>
    public static bool IsRoomPinned(WorkspaceArchitectureRecord record, string subsystemId, string flowId)
    {
        string pin = ArchRoomPins.IdFor(subsystemId, flowId);
        return (record.SelectedNodeIds ?? Array.Empty<string>()).Any(p => string.Equals(p, pin, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Pins a room into the run scope as one pin (<see cref="ArchRoomPins"/>: the room's steps as they are at run time),
    /// or unpins it. Steps pinned on their own stay pinned either way.
    /// </summary>
    public static WorkspaceArchitectureRecord TogglePinRoom(WorkspaceArchitectureRecord record, string subsystemId, string flowId)
    {
        ArgumentNullException.ThrowIfNull(record);
        var graph = record.Subsystems.FirstOrDefault(s => Same(s.Id, subsystemId))?.Level1Graph;
        if (From(graph)?.Find(flowId) is not { } room) return record;
        var sub = record.Subsystems.First(s => Same(s.Id, subsystemId));
        string pin = ArchRoomPins.IdFor(sub.Id, room.FlowId);
        var pins = (record.SelectedNodeIds ?? Array.Empty<string>()).ToList();
        if (pins.Any(p => Same(p, pin))) pins = pins.Where(p => !Same(p, pin)).ToList();
        else pins.Add(pin);
        return record with { SelectedNodeIds = pins, UpdatedAtUtc = DateTime.UtcNow };
    }

    /// <summary>
    /// The fewest steps a room made by Map the rest or Expand into a room may have: a smaller one hides its steps behind a
    /// door and ghost steps for less than a column of the flow would show. The prompts ask for 4; this is the floor.
    /// </summary>
    public const int MinRoomSteps = 3;

    /// <summary>
    /// The rooms of <paramref name="graph"/>; null when it has fewer than two flows with steps. Built once per graph
    /// instance (a map is an immutable record, and a redraw asks for its rooms many times); the cache lets go of a graph
    /// when nothing else holds it.
    /// </summary>
    public static ArchRoomTree? From(ArchLevel1Graph? graph) =>
        graph == null ? null : TreeCache.GetValue(graph, g => new CachedTree(Build(g))).Tree;

    private sealed record CachedTree(ArchRoomTree? Tree);

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ArchLevel1Graph, CachedTree> TreeCache = new();

    private static ArchRoomTree? Build(ArchLevel1Graph graph)
    {
        var flows = graph.SafeFlows
            .Where(f => graph.Steps.Any(s => string.Equals(s.FlowId, f.Id, StringComparison.OrdinalIgnoreCase)))
            .GroupBy(f => f.Id, StringComparer.OrdinalIgnoreCase).Select(g => g.First())
            .ToList();
        if (flows.Count < 2) return null;

        var flowIds = new HashSet<string>(flows.Select(f => f.Id), StringComparer.OrdinalIgnoreCase);
        var stepOrder = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var flowOfStep = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var stepCount = flows.ToDictionary(f => f.Id, _ => 0, StringComparer.OrdinalIgnoreCase);

        // Steps in no flow (or an unknown one) are the lobby's; the lobby is not known yet, so they are filled in below.
        var unassigned = new List<string>();
        foreach (var step in graph.Steps)
        {
            if (!stepOrder.TryAdd(step.Id, stepOrder.Count)) continue;
            if (step.FlowId != null && flowIds.Contains(step.FlowId))
            {
                string id = flows.First(f => string.Equals(f.Id, step.FlowId, StringComparison.OrdinalIgnoreCase)).Id;
                flowOfStep[step.Id] = id;
                stepCount[id]++;
            }
            else
            {
                unassigned.Add(step.Id);
            }
        }

        // Hand-overs: edges between steps of two different flows. Read once to pick the lobby, and again once the steps
        // in no flow are the lobby's, so their edges count like the lobby's own (the projector draws doors for them).
        List<(string FromStep, string From, string To)> HandOvers() => graph.Edges
            .Where(e => flowOfStep.ContainsKey(e.SourceStepId) && flowOfStep.ContainsKey(e.TargetStepId))
            .Select(e => (FromStep: e.SourceStepId, From: flowOfStep[e.SourceStepId], To: flowOfStep[e.TargetStepId]))
            .Where(h => !string.Equals(h.From, h.To, StringComparison.OrdinalIgnoreCase))
            .ToList();
        var handOvers = HandOvers();

        var main = flows.FirstOrDefault(f => f.IsMain) ?? flows
            .Select((f, i) => (Flow: f, Index: i,
                Out: handOvers.Where(h => Same(h.From, f.Id)).Select(h => h.To).Distinct(StringComparer.OrdinalIgnoreCase).Count(),
                In: handOvers.Where(h => Same(h.To, f.Id)).Select(h => h.From).Distinct(StringComparer.OrdinalIgnoreCase).Count()))
            .OrderByDescending(x => x.Out)
            .ThenBy(x => x.In)
            .ThenByDescending(x => stepCount[x.Flow.Id])
            .ThenBy(x => x.Index)
            .First().Flow;
        foreach (var id in unassigned)
        {
            flowOfStep[id] = main.Id;
            stepCount[main.Id]++;
        }
        if (unassigned.Count > 0) handOvers = HandOvers();

        // Parents: stored ones first (when the step exists in another flow), then breadth first from the lobby.
        var parentStep = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var flow in flows)
        {
            if (Same(flow.Id, main.Id) || flow.ParentStepId == null) continue;
            if (flowOfStep.TryGetValue(flow.ParentStepId, out var parentFlow) && !Same(parentFlow, flow.Id)) parentStep[flow.Id] = flow.ParentStepId;
        }

        var placed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var roots = new List<ArchLevel1Flow>();
        var queue = new Queue<string>();
        // The lobby first; then each flow still unplaced (in listed order) is a top-level room with its own rooms.
        foreach (var root in new[] { main }.Concat(flows))
        {
            if (!placed.Add(root.Id)) continue;
            roots.Add(root);
            parentStep.Remove(root.Id);
            queue.Enqueue(root.Id);
            PlaceFrom();
        }

        void PlaceFrom()
        {
        while (queue.Count > 0)
        {
            string from = queue.Dequeue();
            foreach (var flow in flows)
            {
                if (placed.Contains(flow.Id)) continue;
                if (parentStep.TryGetValue(flow.Id, out var stored))
                {
                    if (!Same(flowOfStep[stored], from)) continue;
                }
                else
                {
                    var door = handOvers.Where(h => Same(h.From, from) && Same(h.To, flow.Id))
                        .GroupBy(h => h.FromStep, StringComparer.OrdinalIgnoreCase)
                        .OrderByDescending(g => g.Count())
                        .ThenBy(g => stepOrder.GetValueOrDefault(g.Key, int.MaxValue))
                        .FirstOrDefault();
                    if (door == null) continue;
                    parentStep[flow.Id] = door.Key;
                }
                placed.Add(flow.Id);
                queue.Enqueue(flow.Id);
            }
        }
        }

        // Tree order: the lobby, its rooms depth first by door step order, then the top-level rooms in listed order.
        var rooms = new List<ArchRoom>();
        void Add(ArchLevel1Flow flow, string? door, int depth)
        {
            rooms.Add(new ArchRoom(flow.Id, flow.Title, door, door == null ? null : flowOfStep[door], depth, Same(flow.Id, main.Id), stepCount[flow.Id]));
            var children = flows
                .Where(f => !roots.Contains(f) && parentStep.TryGetValue(f.Id, out var p) && Same(flowOfStep[p], flow.Id))
                .OrderBy(f => stepOrder.GetValueOrDefault(parentStep[f.Id], int.MaxValue))
                .ToList();
            foreach (var child in children) Add(child, parentStep[child.Id], depth + 1);
        }
        foreach (var root in roots) Add(root, null, Same(root.Id, main.Id) ? 0 : 1);
        return new ArchRoomTree(rooms, flowOfStep);
    }

    private static bool Same(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
