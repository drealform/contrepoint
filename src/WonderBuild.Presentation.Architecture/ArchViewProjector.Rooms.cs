using System;
using System.Collections.Generic;
using System.Linq;
using WonderBuild.Architecture;
using WonderBuild.Architecture.Anchors;
using WonderBuild.Architecture.Level1;
using WonderBuild.Architecture.Staleness;
using WonderBuild.Presentation.Architecture.Graph;
using WonderBuild.Presentation.Common;
using WonderBuild.Presentation.Staging.Common;
using WonderBuild.Presentation.Staging.ViewModels.Graph;

namespace WonderBuild.Presentation.Architecture;

internal sealed partial class ArchViewProjector
{
    /// <summary>The most neighbouring-room cards a room shows; more go behind a "+N more rooms" card.</summary>
    internal const int MaxNeighbourCards = 4;

    /// <summary>The most ghost steps a connected room shows (its steps most of the edges here reach).</summary>
    internal const int MaxGhostSteps = 2;

    /// <summary>A room this one is connected to: its ways out (this room's steps calling it), ways in, or a room hung from a step.</summary>
    private sealed class Neighbour(ArchRoom room)
    {
        public ArchRoom Room { get; } = room;
        public List<(ArchStepEdge Edge, ArchStepVertex Step)> Out { get; } = new();
        public List<(ArchStepEdge Edge, ArchStepVertex Step)> In { get; } = new();
        /// <summary>A room expanded from this step, with no edge into it.</summary>
        public ArchStepVertex? ExpandedFrom { get; set; }
        /// <summary>This room was expanded from that room's step: entered here, with no edge.</summary>
        public ArchStepVertex? EnteredAt { get; set; }
        public IEnumerable<ArchStepVertex> Steps => Out.Select(o => o.Step).Concat(In.Select(i => i.Step))
            .Concat(ExpandedFrom != null ? new[] { ExpandedFrom } : Array.Empty<ArchStepVertex>())
            .Concat(EnteredAt != null ? new[] { EnteredAt } : Array.Empty<ArchStepVertex>());
    }

    /// <summary>A room card's edge hovered: "No listener · from Check Remaining Workers (Main flow)", "To Emit UI (Main flow)".</summary>
    private static string HoverText(string? label, string direction, string step, string room) =>
        string.IsNullOrWhiteSpace(label)
            ? $"{char.ToUpperInvariant(direction[0])}{direction[1..]} {step} ({room})"
            : $"{label} · {direction} {step} ({room})";

    /// <summary>A connected room's steps that get a ghost here: those most of the edges between the rooms reach, up to <see cref="MaxGhostSteps"/>.</summary>
    private static List<string> GhostIdsOf(
        IEnumerable<(ArchStepEdge Edge, ArchStepVertex Step)> outs, IEnumerable<(ArchStepEdge Edge, ArchStepVertex Step)> ins) =>
        outs.Select(o => o.Edge.TargetStepId).Concat(ins.Select(i => i.Edge.SourceStepId))
            .GroupBy(id => id, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(g => g.Count())
            .Take(MaxGhostSteps)
            .Select(g => g.Key)
            .ToList();

    /// <summary>The steps here joined to the other room's step <paramref name="otherId"/>, either way.</summary>
    private static List<ArchStepVertex> LocalsOf(
        IEnumerable<(ArchStepEdge Edge, ArchStepVertex Step)> outs, IEnumerable<(ArchStepEdge Edge, ArchStepVertex Step)> ins, string otherId) =>
        outs.Where(o => string.Equals(o.Edge.TargetStepId, otherId, StringComparison.OrdinalIgnoreCase)).Select(o => o.Step)
            .Concat(ins.Where(i => string.Equals(i.Edge.SourceStepId, otherId, StringComparison.OrdinalIgnoreCase)).Select(i => i.Step))
            .Distinct().ToList();

    /// <summary>"Emit UI", "Emit UI +2": the first name and how many more.</summary>
    private static string? WithMore(IEnumerable<string?> names)
    {
        var list = names.OfType<string>().Distinct(StringComparer.Ordinal).ToList();
        return list.Count == 0 ? null : list.Count == 1 ? list[0] : $"{list[0]} +{list.Count - 1}";
    }

    /// <summary>The most top-level rooms the lobby's "Other rooms" strip shows.</summary>
    internal const int MaxOtherRooms = 4;

    private const double RoomLinkGap = 90, OtherRoomsGap = 70;

    // The steps a Scope or Task filter shows in the open flow (null with no filter): set by each Level 1 projection.
    private IReadOnlySet<string>? _level1FilterVisible;

    /// <summary>The most room cards a filtered room with no step of its own shows.</summary>
    internal const int MaxFilteredRoomCards = 8;

    /// <summary>
    /// A room's view of a multi-flow map (<see cref="ArchRoomTree"/>): doors right of the steps that hand over to another
    /// room (and of the step a room is entered from when no edge says so), back links left of the steps another room
    /// hands over into, and in the lobby a strip of the rooms nothing hands over to. The hand-over edges end at the
    /// doors. Each link carries its room's colour, step count, steps to update, plan mark and "here" mark. Placed around
    /// the steps as they are now, on every draw; never saved.
    /// </summary>
    private void AddRoomLinks(StagingGraph graph, ArchEvaluationReport report, IReadOnlyDictionary<string, ArchLiveContextOverlay> overlays)
    {
        var steps = graph.Vertices.OfType<ArchStepVertex>().Where(s => s.SavedX.HasValue && s.SavedY.HasValue).ToList();
        if (_store.Current is not { } record) return;
        if (steps.Count == 0)
        {
            AddRoomsInFilter(graph, record);
            return;
        }
        var sub = ArchRecordQueries.FindSubsystem(record, steps[0].SubsystemId);
        if (sub?.Level1Graph is not { } level1) return;
        if (ArchRoomTree.From(level1) is not { } tree)
        {
            // A map of one flow is its own lobby: the unmapped areas go below it.
            AddAreaCards(graph, sub, steps, steps.Max(s => s.SavedY!.Value + ArchLevel1Layout.HeightOf(s)));
            return;
        }
        if (tree.Find(_navigation.ActiveFlowId) is not { } room) return;

        report.SubsystemResults.TryGetValue(sub.Id, out var st);
        var stepById = steps.ToDictionary(s => s.NodeId, StringComparer.OrdinalIgnoreCase);
        var titleOf = level1.Steps.GroupBy(s => s.Id, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First().Title, StringComparer.OrdinalIgnoreCase);
        bool InRoom(string stepId) => string.Equals(tree.RoomOfStep(stepId)?.FlowId, room.FlowId, StringComparison.OrdinalIgnoreCase);

        // Steps and portals are taken; the flow's edges as drawn now (step to step, to portals and to the room cards placed
        // so far) are followed as drawn, so no card hides one or its label.
        var paths = new ArchEdgePathCache();
        var placement = new ArchRoomPlacement(
            RectsOf(steps),
            graph.Vertices.OfType<ArchPortalVertex>().Where(p => p.SavedX.HasValue && p.SavedY.HasValue).Select(ArchCanvasGeometry.RectOf),
            () => graph.Edges.OfType<StagingEdge>()
                .Where(e => e.Source is IArchPositionedVertex { SavedX: not null, SavedY: not null } &&
                            e.Target is IArchPositionedVertex { SavedX: not null, SavedY: not null })
                .Select(paths.Of)
                .ToList());

        // The connected step nearest a card's centre: the step it sits beside.
        ArchStepVertex NearestTo(IReadOnlyList<ArchStepVertex> candidates, double x, double y, double w, double h) =>
            candidates[ArchCanvasGeometry.NearestTo(RectsOf(candidates), new ArchCanvasRect(x, y, w, h))];

        // A room's steps that need an update, the active plan's tasks that change them, and whether the open file is there.
        (int Dirty, List<int> Planned, bool Here) RoomStatusOf(string roomFlowId)
        {
            var ids = tree.StepIdsOf(roomFlowId).ToList();
            int dirty = ids.Count(id => st?.StepResults.TryGetValue(id, out var r) == true &&
                                        r.Staleness is ArchNodeStaleness.Broken or ArchNodeStaleness.Drifted or ArchNodeStaleness.Edited);
            var planned = ids.SelectMany(id => overlays.TryGetValue(id, out var o) ? o.PlannedTaskNumbers : Array.Empty<int>())
                .Distinct().OrderBy(n => n).ToList();
            bool here = ids.Any(id => overlays.TryGetValue(id, out var o) && o.IsActiveFile);
            return (dirty, planned, here);
        }

        ArchRoomLinkVertex Link(ArchRoomLinkKind kind, ArchRoom target, string? stepId, double x, double y, bool upward = false,
            string? besideStepId = null, int farStepCount = 0, string? outTo = null, string? inFrom = null)
        {
            var (dirty, planned, here) = RoomStatusOf(target.FlowId);
            string flowId = target.FlowId;
            string? select = stepId;
            var (px, py) = placement.Free(x, y, upward, ArchRoomLinkVertex.CardWidth, ArchRoomLinkVertex.CardHeight);
            var link = new ArchRoomLinkVertex
            {
                NodeId = $"{ArchRoomLinkVertex.IdPrefix}{kind.ToString().ToLowerInvariant()}:{target.FlowId}",
                Kind = kind,
                SubsystemId = sub.Id,
                RoomFlowId = target.FlowId,
                RoomTitle = target.Title,
                StepId = stepId,
                BesideStepId = besideStepId,
                FarStepCount = farStepCount,
                OutToTitle = outTo,
                InFromTitle = inFrom,
                StepTitle = stepId != null && titleOf.TryGetValue(stepId, out var t) ? t : string.Empty,
                StepCount = target.StepCount,
                DirtyStepCount = dirty,
                FlowColorHex = ArchFlowDeclutter.ColorOf(level1, target.FlowId),
                IsHere = here,
                StatusBadgeKind = planned.Count > 0 ? ArchStatusBadgeKind.Planned : ArchStatusBadgeKind.None,
                StatusBadgeText = planned.Count > 0 ? "Planned: " + string.Join(", ", planned.Select(n => $"#{n}")) : null,
                CardOpacity = 1.0,
                OpenCommand = new RelayCommand(() => _navigation.OpenRoom(flowId, select)),
                SavedX = px,
                SavedY = py
            };
            graph.AddVertex(link);
            return link;
        }

        // A ghost of one step of a connected room: faded, in the room's colour, with the step kind's symbol.
        ArchRoomLinkVertex Ghost(ArchRoom target, string stepId, double x, double y, bool upward, string besideStepId)
        {
            var (px, py) = placement.Free(x, y, upward, ArchRoomLinkVertex.GhostWidth, ArchRoomLinkVertex.GhostHeight);
            var kind = level1.Steps.FirstOrDefault(s => string.Equals(s.Id, stepId, StringComparison.OrdinalIgnoreCase))?.Kind ?? ArchStepKind.Step;
            string flowId = target.FlowId;
            var ghost = new ArchRoomLinkVertex
            {
                NodeId = $"{ArchRoomLinkVertex.IdPrefix}ghost:{stepId}",
                Kind = ArchRoomLinkKind.Ghost,
                BesideStepId = besideStepId,
                SubsystemId = sub.Id,
                RoomFlowId = flowId,
                RoomTitle = target.Title,
                StepId = stepId,
                StepTitle = titleOf.TryGetValue(stepId, out var t) ? t : stepId,
                StepCount = target.StepCount,
                JumpGlyph = kind switch { ArchStepKind.Decision => "◇", ArchStepKind.Boundary => "⇥", ArchStepKind.ErrorHandler => "⚠", _ => "●" },
                JumpKindColorHex = ArchStepKindColors.For(kind),
                FlowColorHex = ArchFlowDeclutter.ColorOf(level1, flowId),
                // Faint: a copy of a step that lives in another room.
                CardOpacity = 0.55,
                OpenCommand = new RelayCommand(() => _navigation.OpenRoom(flowId, stepId, blink: true)),
                SavedX = px,
                SavedY = py
            };
            graph.AddVertex(ghost);
            return ghost;
        }

        var more = new List<ArchRoom>();

        // One card per neighbouring room: every room this one hands over to or is entered from, both ways on one card.
        // The arrows say which way: from a step to the card is out of this room, from the card to a step is in.
        var neighbours = new Dictionary<string, Neighbour>(StringComparer.OrdinalIgnoreCase);
        Neighbour NeighbourOf(ArchRoom other)
        {
            if (!neighbours.TryGetValue(other.FlowId, out var n)) neighbours[other.FlowId] = n = new Neighbour(other);
            return n;
        }
        foreach (var e in level1.Edges)
        {
            if (stepById.TryGetValue(e.SourceStepId, out var from) && InRoom(e.SourceStepId) && !InRoom(e.TargetStepId) &&
                tree.RoomOfStep(e.TargetStepId) is { } outRoom)
            {
                NeighbourOf(outRoom).Out.Add((e, from));
            }
            else if (stepById.TryGetValue(e.TargetStepId, out var to) && InRoom(e.TargetStepId) && !InRoom(e.SourceStepId) &&
                     tree.RoomOfStep(e.SourceStepId) is { } inRoom)
            {
                NeighbourOf(inRoom).In.Add((e, to));
            }
        }
        // A room expanded from a step here, with no edge into it: out from that step.
        foreach (var child in tree.ChildrenOf(room.FlowId))
        {
            if (child.ParentStepId == null || !stepById.TryGetValue(child.ParentStepId, out var parentStep)) continue;
            var n = NeighbourOf(child);
            if (n.Out.Count == 0 && n.In.Count == 0) n.ExpandedFrom = parentStep;
        }
        // This room expanded from another room's step, with no edge here: in from that room, at the entry step.
        if (room.ParentStepId != null && room.ParentFlowId != null && tree.Find(room.ParentFlowId) is { } parentRoom &&
            EntryStepOf(level1, tree, room.FlowId) is { } entry && stepById.TryGetValue(entry, out var entryStep))
        {
            var n = NeighbourOf(parentRoom);
            if (n.Out.Count == 0 && n.In.Count == 0) n.EnteredAt = entryStep;
        }

        // A room expanded from a step of this room is that step seen from outside: no card of its own. The step is marked
        // (dashed outline, Go in), and the edges between this room and the room's steps end at the step; the step's own
        // calls into its room, and the room's calls back to it, are inside the step and not drawn.
        var hosted = new List<Neighbour>();
        foreach (var n in neighbours.Values)
        {
            if (n.Room.ParentStepId is not { } hostId || !string.Equals(n.Room.ParentFlowId, room.FlowId, StringComparison.OrdinalIgnoreCase) ||
                !level1.SafeFlows.Any(f => string.Equals(f.Id, n.Room.FlowId, StringComparison.OrdinalIgnoreCase) &&
                                           string.Equals(f.ParentStepId, hostId, StringComparison.OrdinalIgnoreCase)) ||
                !stepById.TryGetValue(hostId, out var host))
            {
                continue;
            }
            hosted.Add(n);
            string flowId = n.Room.FlowId;
            host.RoomFlowId = flowId;
            host.RoomTitle = n.Room.Title;
            host.RoomStepCount = n.Room.StepCount;
            host.RoomColorHex = ArchFlowDeclutter.ColorOf(level1, flowId);
            host.OpenRoomCommand = new RelayCommand(() => _navigation.OpenRoom(flowId, null));
            // What a room card showed: its steps that need an update, the plan's tasks there, the open file there.
            var (roomDirty, roomPlanned, roomHere) = RoomStatusOf(flowId);
            host.RoomDirtyStepCount = roomDirty;
            host.RoomPlannedText = roomPlanned.Count > 0 ? "Planned: " + string.Join(", ", roomPlanned.Select(t => $"#{t}")) : null;
            host.RoomIsHere = roomHere;
            // The card line shows the room's lines (its steps and inner rooms) in place of the step's own.
            if (host.Weight is { Anchors: > 0 } own)
            {
                var roomWeight = _llm.RoomSignalsOf(sub).RoomWeight(flowId);
                (host.RoomWeightFiles, host.RoomWeightLines) = (roomWeight.Files.Count, roomWeight.Lines);
                string ownLines = WeightLine(own);
                if (host.RoomWeightLines > 0 && host.CardMetaText.StartsWith(ownLines, StringComparison.Ordinal))
                    host.CardMetaText = FormatLines(host.RoomWeightLines) + host.CardMetaText[ownLines.Length..];
            }
            if (host.RoomStatusText is { Length: > 0 } roomStatus)
            {
                host.CardMetaText = string.IsNullOrEmpty(host.CardMetaText) ? roomStatus : $"{host.CardMetaText} · {roomStatus}";
            }
            // A step already joined to the host by an edge of this flow (a neighbour taken into the room by Expand with
            // keeps its edges on the host) keeps that one edge: a second would be drawn on top of it.
            bool Joined(IStagingVertex from, IStagingVertex to, bool error) => graph.Edges.OfType<StagingEdge>().Any(e =>
                ReferenceEquals(e.Source, from) && ReferenceEquals(e.Target, to) && e.IsErrorBranch == error);
            var outs = n.Out.Where(o => !ReferenceEquals(o.Step, host)).ToList();
            var ins = n.In.Where(i => !ReferenceEquals(i.Step, host)).ToList();
            // Ghosts: the room's steps most of these edges reach (up to MaxGhostSteps; a step taken in by Expand with … is
            // seen as the room step that maps its code), each beside the steps here it connects to and joined to the step
            // hosting the room, so an edge shows which step inside it reaches. The rest end at the host.
            var hostGhosts = new Dictionary<string, ArchRoomLinkVertex>(StringComparer.OrdinalIgnoreCase);
            foreach (string innerId in GhostIdsOf(outs, ins))
            {
                var locals = LocalsOf(outs, ins, innerId);
                var (gx, gy, gup) = placement.BestSpot(RectsOf(locals.Append(host)), ArchCanvasGeometry.RectOf(locals[0]),
                    ArchRoomLinkVertex.GhostWidth, ArchRoomLinkVertex.GhostHeight);
                var beside = NearestTo(locals, gx, gy, ArchRoomLinkVertex.GhostWidth, ArchRoomLinkVertex.GhostHeight);
                var ghost = Ghost(n.Room, innerId, gx, gy, gup, beside.NodeId);
                hostGhosts[innerId] = ghost;
                graph.AddEdge(new StagingEdge(ghost, host, NormalEdgeColorHex) { Kind = StagingEdgeKind.Structure });
            }
            foreach (var group in outs.Where(o => hostGhosts.ContainsKey(o.Edge.TargetStepId)).GroupBy(o => (o.Step, End: hostGhosts[o.Edge.TargetStepId], o.Edge.IsErrorBranch)))
            {
                AddHandOver(group, group.Key.End, outward: true, n.Room.Title);
            }
            foreach (var group in ins.Where(i => hostGhosts.ContainsKey(i.Edge.SourceStepId)).GroupBy(i => (i.Step, End: hostGhosts[i.Edge.SourceStepId], i.Edge.IsErrorBranch)))
            {
                AddHandOver(group, group.Key.End, outward: false, n.Room.Title);
            }
            foreach (var group in outs.Where(o => !hostGhosts.ContainsKey(o.Edge.TargetStepId)).GroupBy(o => (o.Step, o.Edge.IsErrorBranch)))
            {
                if (!Joined(group.Key.Step, host, group.Key.IsErrorBranch)) AddHandOver(group, host, outward: true, n.Room.Title);
            }
            foreach (var group in ins.Where(i => !hostGhosts.ContainsKey(i.Edge.SourceStepId)).GroupBy(i => (i.Step, i.Edge.IsErrorBranch)))
            {
                if (!Joined(host, group.Key.Step, group.Key.IsErrorBranch)) AddHandOver(group, host, outward: false, n.Room.Title);
            }
        }
        foreach (var n in hosted) neighbours.Remove(n.Room.FlowId);

        // The card sits beside the step with the most connections to that room (top row, then leftmost, on a tie). The
        // parent room first, then the cards by that step's place; over MaxNeighbourCards, the rest go behind "+N more".
        ArchStepVertex AnchorOf(Neighbour n) => n.Steps
            .GroupBy(s => s)
            .OrderByDescending(g => g.Count()).ThenBy(g => g.Key.SavedY!.Value).ThenBy(g => g.Key.SavedX!.Value)
            .First().Key;
        string? TitleOf(string id) => titleOf.TryGetValue(id, out var t) ? t : null;

        // One edge between a step here and a room's end (its card, a ghost, or the step hosting it) for a group of
        // hand-overs; the first gives the label. Hovered, it shows its label, as every edge does, then the step(s) on the
        // other side, which the card does not show per edge: "Listener registered · to Emit UI (Main flow)", or
        // "To Emit UI (Main flow)" with no label.
        void AddHandOver(IEnumerable<(ArchStepEdge Edge, ArchStepVertex Step)> group, IStagingVertex end, bool outward, string roomTitle)
        {
            var (edge, step) = group.First();
            string other = WithMore(group.Select(x => TitleOf(outward ? x.Edge.TargetStepId : x.Edge.SourceStepId))) ?? roomTitle;
            graph.AddEdge(new StagingEdge(outward ? step : end, outward ? end : step, edge.IsErrorBranch ? ErrorBranchColorHex : NormalEdgeColorHex)
            {
                Kind = StagingEdgeKind.Dependency,
                IsErrorBranch = edge.IsErrorBranch,
                ConditionLabel = ArchStepEdge.DisplayLabelOf(edge.ConditionLabel, edge.IsParallel),
                Reason = ArchGraphProjector.ParallelReason(edge, HoverText(edge.ConditionLabel, outward ? "to" : "from", other, roomTitle)),
                ArchEdgeId = ArchEdgeIds.Flow(edge.Id)
            });
        }
        ArchRoomLinkVertex? lastDoor = null;
        int shownNeighbours = 0;
        foreach (var n in neighbours.Values
                     .Where(n => n.Steps.Any())
                     .OrderByDescending(n => string.Equals(n.Room.FlowId, room.ParentFlowId, StringComparison.OrdinalIgnoreCase))
                     .ThenBy(n => AnchorOf(n).SavedY!.Value).ThenBy(n => AnchorOf(n).SavedX!.Value))
        {
            if (shownNeighbours >= MaxNeighbourCards)
            {
                more.Add(n.Room);
                continue;
            }
            shownNeighbours++;
            var anchor = AnchorOf(n);
            // Go in opens the room where the way out lands, else where the way in comes from, else at its start.
            string? opensAt = n.Out.Select(x => x.Edge.TargetStepId).FirstOrDefault()
                              ?? n.In.Select(x => x.Edge.SourceStepId).FirstOrDefault()
                              ?? (n.EnteredAt != null ? room.ParentStepId : EntryStepOf(level1, tree, n.Room.FlowId));
            string? outTo = n.Out.Count > 0 ? WithMore(n.Out.Select(x => TitleOf(x.Edge.TargetStepId))) : n.ExpandedFrom != null ? TitleOf(EntryStepOf(level1, tree, n.Room.FlowId) ?? string.Empty) : null;
            string? inFrom = n.In.Count > 0 ? WithMore(n.In.Select(x => TitleOf(x.Edge.SourceStepId))) : n.EnteredAt != null ? TitleOf(room.ParentStepId!) : null;
            int far = n.Steps.Distinct().Count() - 1;

            // Ghosts: the room's steps most of the edges here reach (up to MaxGhostSteps), each beside the steps here it
            // connects to, so an edge shows exactly which step it reaches. Their edges end at the ghost; the rest at the card.
            var ghosts = new Dictionary<string, ArchRoomLinkVertex>(StringComparer.OrdinalIgnoreCase);
            foreach (string otherId in GhostIdsOf(n.Out, n.In))
            {
                var locals = LocalsOf(n.Out, n.In, otherId);
                var (gx, gy, gup) = placement.BestSpot(RectsOf(locals), ArchCanvasGeometry.RectOf(locals[0]),
                    ArchRoomLinkVertex.GhostWidth, ArchRoomLinkVertex.GhostHeight);
                // Beside the step it landed by, as a room card is.
                var ghostBeside = NearestTo(locals, gx, gy, ArchRoomLinkVertex.GhostWidth, ArchRoomLinkVertex.GhostHeight);
                ghosts[otherId] = Ghost(n.Room, otherId, gx, gy, gup, ghostBeside.NodeId);
            }

            // With ghosts, the card takes only the edges no ghost took, and stands just beyond its ghosts, joined to them.
            double cw = ArchRoomLinkVertex.CardWidth, ch = ArchRoomLinkVertex.CardHeight;
            var connected = RectsOf(n.Steps.Distinct());
            // With ghosts the card hangs from them: it is placed by its ghosts and its links to them must cross nothing; an
            // edge from a step here that no ghost took may run far and becomes a jump, as any long edge does.
            var ghostBoxes = RectsOf(ghosts.Values);
            var (x, y, up) = ghosts.Count > 0
                ? placement.BeyondGhosts(ghostBoxes, connected, ghostBoxes, ArchCanvasGeometry.RectOf(anchor), cw, ch)
                : placement.BestSpot(connected, ArchCanvasGeometry.RectOf(anchor), cw, ch);
            // Beside the step the card landed by (not always its main step: the spot may serve another better), so the
            // edge from that step is the one that stays short and is never made a jump.
            var besideStep = NearestTo(n.Steps.Prepend(anchor).Distinct().ToList(), x, y, cw, ch);
            var card = Link(ArchRoomLinkKind.Door, n.Room, opensAt, x, y, up, besideStep.NodeId, far, outTo, inFrom);
            lastDoor = card;

            if (n.ExpandedFrom != null) graph.AddEdge(new StagingEdge(n.ExpandedFrom, card, NormalEdgeColorHex) { Kind = StagingEdgeKind.ArchHop });
            if (n.EnteredAt != null) graph.AddEdge(new StagingEdge(card, n.EnteredAt, NormalEdgeColorHex) { Kind = StagingEdgeKind.ArchHop });
            // A ghost hangs from its room's card: a thin link, no arrow.
            foreach (var ghost in ghosts.Values) graph.AddEdge(new StagingEdge(ghost, card, NormalEdgeColorHex) { Kind = StagingEdgeKind.Structure });
            // One edge per step each way and ghost or card.
            foreach (var group in n.Out.GroupBy(o => (o.Step, End: ghosts.TryGetValue(o.Edge.TargetStepId, out var g) ? g : card, o.Edge.IsErrorBranch)))
            {
                AddHandOver(group, group.Key.End, outward: true, n.Room.Title);
            }
            foreach (var group in n.In.GroupBy(i => (i.Step, End: ghosts.TryGetValue(i.Edge.SourceStepId, out var g) ? g : card, i.Edge.IsErrorBranch)))
            {
                AddHandOver(group, group.Key.End, outward: false, n.Room.Title);
            }
        }

        // The lobby's "Other rooms": rooms nothing hands over to, in a row below its steps.
        if (room.IsMain)
        {
            double bottom = placement.Bottom + OtherRoomsGap;
            double left = steps.Min(s => s.SavedX!.Value);
            int shown = 0;
            foreach (var other in tree.TopLevelRooms)
            {
                if (graph.Vertices.OfType<ArchRoomLinkVertex>().Any(v => string.Equals(v.RoomFlowId, other.FlowId, StringComparison.OrdinalIgnoreCase))) continue;
                if (shown >= MaxOtherRooms)
                {
                    more.Add(other);
                    continue;
                }
                Link(ArchRoomLinkKind.Other, other, EntryStepOf(level1, tree, other.FlowId),
                    left + shown * (ArchRoomLinkVertex.CardWidth + 24), bottom);
                shown++;
            }
            // Below everything placed so far (steps, doors stacked low, the Other rooms strip); taken space from then on.
            foreach (var card in AddAreaCards(graph, sub, steps, placement.Bottom))
            {
                placement.Take(new ArchCanvasRect(card.SavedX!.Value, card.SavedY!.Value, ArchRoomLinkVertex.CardWidth, ArchRoomLinkVertex.CardHeight));
            }
        }

        if (more.Count > 0)
        {
            // Under the last door, else the last room link (never an area card: that is not a room).
            var anchor = lastDoor ?? graph.Vertices.OfType<ArchRoomLinkVertex>().LastOrDefault(v => v.Kind != ArchRoomLinkKind.Area);
            double x = anchor?.SavedX ?? steps.Max(s => s.SavedX!.Value) + ArchLevel1Layout.StepCardWidth + RoomLinkGap;
            double y = (anchor?.SavedY ?? steps.Min(s => s.SavedY!.Value)) + ArchRoomLinkVertex.CardHeight + ArchRoomPlacement.StackGap;
            var (px, py) = placement.Free(x, y, upward: false, ArchRoomLinkVertex.CardWidth, ArchRoomLinkVertex.CardHeight);
            graph.AddVertex(new ArchRoomLinkVertex
            {
                NodeId = ArchRoomLinkVertex.IdPrefix + "more",
                Kind = ArchRoomLinkKind.More,
                MoreCount = more.Select(r => r.FlowId).Distinct(StringComparer.OrdinalIgnoreCase).Count(),
                OpenCommand = new RelayCommand(() => _navigation.ShowFlow(ArchNavigation.FlowsOverviewId)),
                CardOpacity = 0.8,
                SavedX = px,
                SavedY = py
            });
        }
    }

    /// <summary>
    /// A room with no step in the Scope or Task filter (a lobby whose pinned steps are all in a room behind it): instead
    /// of a blank canvas, a row of cards for the rooms that have steps in the filter, each opening that room.
    /// </summary>
    private void AddRoomsInFilter(StagingGraph graph, WorkspaceArchitectureRecord record)
    {
        if (_level1FilterVisible is not { } visible || _navigation.ResolveActiveSubsystem() is not { Level1Graph: { } level1 } sub) return;
        if (ArchRoomTree.From(level1) is not { } tree || tree.Find(_navigation.ActiveFlowId) is not { } shown) return;
        var titleOf = level1.Steps.GroupBy(s => s.Id, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First().Title, StringComparer.OrdinalIgnoreCase);
        int i = 0;
        foreach (var room in tree.Rooms.Where(r => !string.Equals(r.FlowId, shown.FlowId, StringComparison.OrdinalIgnoreCase)))
        {
            if (i >= MaxFilteredRoomCards) break;
            var inFilter = tree.StepIdsOf(room.FlowId).Where(visible.Contains).ToList();
            if (inFilter.Count == 0) continue;
            string flowId = room.FlowId, select = inFilter[0];
            string? entry = EntryStepOf(level1, tree, room.FlowId);
            graph.AddVertex(new ArchRoomLinkVertex
            {
                NodeId = $"{ArchRoomLinkVertex.IdPrefix}{ArchRoomLinkKind.Other.ToString().ToLowerInvariant()}:{room.FlowId}",
                Kind = ArchRoomLinkKind.Other,
                SubsystemId = sub.Id,
                RoomFlowId = room.FlowId,
                RoomTitle = room.Title,
                StepId = select,
                StepTitle = entry != null && titleOf.TryGetValue(entry, out var t) ? t : string.Empty,
                StepCount = room.StepCount,
                FlowColorHex = ArchFlowDeclutter.ColorOf(level1, room.FlowId),
                OpenCommand = new RelayCommand(() => _navigation.OpenRoom(flowId, select)),
                SavedX = Math.Round(i * (ArchRoomLinkVertex.CardWidth + 24), 1),
                SavedY = 0
            });
            i++;
        }
    }

    /// <summary>The most unmapped areas the lobby shows as cards; the rest are listed in the inspector.</summary>
    internal const int MaxAreaCards = 3;

    /// <summary>
    /// The lobby's unmapped areas (<see cref="ArchRoomSignals"/>): one dashed card each, largest first, in a row below
    /// the steps and the Other rooms strip, with Map this area as its card action. Never saved.
    /// </summary>
    private List<ArchRoomLinkVertex> AddAreaCards(StagingGraph graph, ArchSubsystemNode sub, IReadOnlyList<ArchStepVertex> steps, double bottom)
    {
        var cards = new List<ArchRoomLinkVertex>();
        var areas = _llm.RoomSignalsOf(sub).Areas;
        if (areas.Count == 0) return cards;
        double left = steps.Min(s => s.SavedX!.Value);
        int i = 0;
        foreach (var area in areas.Take(MaxAreaCards))
        {
            var card = new ArchRoomLinkVertex
            {
                NodeId = $"{ArchRoomLinkVertex.IdPrefix}area:{area.Id}",
                Kind = ArchRoomLinkKind.Area,
                SubsystemId = sub.Id,
                AreaId = area.Id,
                AreaFiles = area.Files,
                RoomTitle = area.Title,
                FileCount = area.Files.Count,
                Lines = area.Lines,
                CardOpacity = 0.85,
                SavedX = Math.Round(left + i * (ArchRoomLinkVertex.CardWidth + 24), 1),
                SavedY = Math.Round(bottom + OtherRoomsGap, 1)
            };
            graph.AddVertex(card);
            cards.Add(card);
            i++;
        }
        return cards;
    }

    /// <summary>The symbol of what a jump leads to: ▸ a door, ◂ a back link, ◇ ⇥ ⚠ a decision, boundary or error-handler step.</summary>
    private static string JumpTargetSymbol(IArchPositionedVertex far) => far switch
    {
        ArchRoomLinkVertex => "▸",
        ArchStepVertex { Kind: ArchStepKind.Decision } => "◇",
        ArchStepVertex { Kind: ArchStepKind.Boundary } => "⇥",
        ArchStepVertex { Kind: ArchStepKind.ErrorHandler } => "⚠",
        _ => string.Empty
    };

    private static string JumpTargetDescription(IArchPositionedVertex far) => far switch
    {
        ArchRoomLinkVertex { Kind: ArchRoomLinkKind.Ghost } ghost => $"a step of the {ghost.RoomTitle} room",
        ArchRoomLinkVertex => "a connected room",
        ArchStepVertex { Kind: ArchStepKind.Decision } => "a decision step",
        ArchStepVertex { Kind: ArchStepKind.Boundary } => "a boundary step",
        ArchStepVertex { Kind: ArchStepKind.ErrorHandler } => "an error-handler step",
        _ => "a step"
    };

    /// <summary>
    /// Edges too long to read become jumps (<see cref="ArchJumpPlanner"/>): drawn as a short edge from its step to a small
    /// jump card beside that step ("↩ Place Player Worker", "→ Passive Modifiers"), which selects the far end. The jump
    /// keeps the edge's id, so selecting or editing it still acts on the edge. Every other edge is drawn as it is; nothing
    /// is hidden. Recomputed on every draw from the cards as placed; never saved.
    /// </summary>
    private void AddJumps(StagingGraph graph)
    {
        var placed = graph.Vertices.OfType<IArchPositionedVertex>()
            .Where(v => v.SavedX.HasValue && v.SavedY.HasValue && v is not ArchLaneTitleVertex)
            .ToList();
        var steps = placed.OfType<ArchStepVertex>().ToList();
        if (steps.Count < 2 || _store.Current is not { } record) return;
        // All flows of a map seen as rooms keeps its own rule (hand-overs wait for a selected step there): jumps are
        // for a room, or a map of one flow.
        var sub = ArchRecordQueries.FindSubsystem(record, steps[0].SubsystemId);
        if (ArchRoomTree.From(sub?.Level1Graph) != null && _navigation.ActiveFlowOf(sub) == null) return;

        var allEdges = graph.Edges.OfType<StagingEdge>().ToList();
        var plan = ArchJumpPlanner.Plan(placed, allEdges);
        var moved = new Dictionary<string, (double X, double Y)>(StringComparer.OrdinalIgnoreCase);

        // A step whose one link would become a jump has nothing else holding it where it is: it moves beside the step
        // it is linked to instead, and the edge stays an edge (then the jumps are planned again).
        if (MoveLoneJumpTargets(graph, placed, plan, moved))
        {
            plan = ArchJumpPlanner.Plan(placed, allEdges);
        }
        // A jump a short move of its far step undoes (a curve grazing a card): the step moves instead.
        var nudged = ArchJumpPlanner.NudgeTargets(placed, allEdges, plan);
        if (nudged.Count > 0)
        {
            foreach (var (id, pos) in nudged) moved[id] = pos;
            plan = ArchJumpPlanner.Plan(placed, allEdges);
        }
        if (moved.Count > 0)
        {
            PersistPlacedPositions?.Invoke(moved);
        }

        foreach (var card in plan)
        {
            var vertex = JumpVertex(card);
            graph.AddVertex(vertex);
            foreach (var (edge, anchor) in card.Edges)
            {
                graph.RemoveEdge(edge);
                // The short edge keeps the long one's id (select, label, delete) and colour; the jump card shows its label.
                graph.AddEdge(new StagingEdge(card.AnchorIsSource ? anchor : vertex, card.AnchorIsSource ? vertex : anchor, edge.AccentColor)
                {
                    Kind = edge.Kind,
                    IsErrorBranch = edge.IsErrorBranch,
                    // A parallel call keeps its hollow double line up to the jump card.
                    IsParallel = edge.IsParallel,
                    Reason = edge.Reason,
                    ArchEdgeId = edge.ArchEdgeId
                });
            }
        }
    }

    /// <summary>
    /// Moves each jump's far step that has no other link (its one edge is the jump's) beside the step it is linked to:
    /// right of a caller, left of a step it calls, at the nearest free spot, recording the moved spots in
    /// <paramref name="moved"/>. Returns whether any moved. A step with other links stays: moving it would stretch those.
    /// </summary>
    private static bool MoveLoneJumpTargets(
        StagingGraph graph,
        IReadOnlyList<IArchPositionedVertex> placed,
        IReadOnlyList<ArchJumpCard> plan,
        Dictionary<string, (double X, double Y)> moved)
    {
        int before = moved.Count;
        foreach (var card in plan)
        {
            if (card.Far is not ArchStepVertex far || card.Anchors.Count != 1 || moved.ContainsKey(far.NodeId)) continue;
            int links = graph.Edges.Count(e => ReferenceEquals(e.Source, far) || ReferenceEquals(e.Target, far));
            if (links != 1) continue;

            var anchor = card.Anchors[0];
            double gap = ArchLevel1Layout.StepCardWidth + NewColumnGap;
            double wantX = anchor.SavedX!.Value + (card.AnchorIsSource ? gap : -gap);
            var occupied = placed.Where(v => !ReferenceEquals(v, far)).Select(ArchCanvasGeometry.RectOf).ToList();
            var (x, y) = NearestFree(occupied, wantX, anchor.SavedY!.Value, ArchLevel1Layout.HeightOf(far));
            far.SavedX = Math.Round(x, 1);
            far.SavedY = Math.Round(y, 1);
            moved[far.NodeId] = (far.SavedX.Value, far.SavedY.Value);
        }

        return moved.Count > before;
    }

    private ArchRoomLinkVertex JumpVertex(ArchJumpCard card)
    {
        string farId = card.Far.NodeId;
        // Labels of a shared card in the order of its steps, left to right.
        string label = string.Join(" · ", card.Edges
            .OrderBy(x => x.Anchor.SavedX).Select(x => x.Edge.ConditionLabel)
            .Where(l => !string.IsNullOrWhiteSpace(l)).Distinct(StringComparer.Ordinal));
        return new ArchRoomLinkVertex
        {
            // Unique per card: two cards may share a far end and step (one each way, or one on each side).
            NodeId = $"{ArchRoomLinkVertex.IdPrefix}jump:{farId}|{card.IsError}|{(card.AnchorIsSource ? "out" : "in")}|{(card.Over ? "over" : "under")}|{card.Anchors[0].NodeId}",
            Kind = ArchRoomLinkKind.Jump,
            SubsystemId = card.Anchors[0].SubsystemId,
            RoomFlowId = card.Far is ArchRoomLinkVertex farLink ? farLink.RoomFlowId : string.Empty,
            RoomTitle = card.Far.DisplayTitle,
            JumpTargetId = farId,
            JumpStepId = card.Far is ArchRoomLinkVertex { Kind: ArchRoomLinkKind.Ghost } farGhost ? farGhost.StepId : null,
            // The arrow, then what it leads to: ▸ / ◂ for another room, the step kind's symbol for a step.
            JumpGlyph = JumpTargetSymbol(card.Far) is { Length: > 0 } symbol ? $"{card.Glyph} {symbol}" : card.Glyph,
            JumpToRoom = card.Far is ArchRoomLinkVertex,
            JumpKindColorHex = card.Far is ArchStepVertex farStep ? ArchStepKindColors.For(farStep.Kind) : null,
            JumpTargetDescription = JumpTargetDescription(card.Far),
            JumpLabel = label.Length == 0 ? null : label,
            BesideStepId = card.Anchors[0].NodeId,
            FlowColorHex = (card.Far as ArchRoomLinkVertex)?.FlowColorHex,
            CardOpacity = 0.9,
            OpenCommand = new RelayCommand(() => _navigation.ShowNode(farId)),
            SavedX = card.X,
            SavedY = card.Y
        };
    }

    private static List<ArchCanvasRect> RectsOf(IEnumerable<IArchPositionedVertex> cards) => cards.Select(ArchCanvasGeometry.RectOf).ToList();

    /// <summary>
    /// Each step's weight and the room suggestions (<see cref="ArchRoomSignals"/>), so both shells show them with no change
    /// of their own:
    /// <list type="bullet">
    /// <item>The card line's anchor count becomes the step's own lines ("140 lines"); a step expanded into a room shows
    /// the room's lines instead (its steps and inner rooms; set in <see cref="AddRoomLinks"/>, which marks those steps).
    /// Anchors and files are in the tooltip.</item>
    /// <item>A suggested step's card line gains "▸ room: 5 files, 4.2k lines". Expand into a room is in the step's inspector.</item>
    /// </list>
    /// </summary>
    private void AddRoomSuggestions(StagingGraph graph, ArchSubsystemNode sub)
    {
        var signals = _llm.RoomSignalsOf(sub);
        foreach (var step in graph.Vertices.OfType<ArchStepVertex>())
        {
            if (signals.For(step.NodeId) is not { } signal) continue;
            step.Weight = signal.Weight;
            step.RoomSignal = signal;
            // The anchor count leads the line (ArchGraphProjector.CreateStepVertex).
            string anchors = ArchGraphProjector.Plural(signal.Weight.Anchors, "anchor");
            if (signal.Weight.Anchors > 0 && step.CardMetaText.StartsWith(anchors, StringComparison.Ordinal))
                step.CardMetaText = WeightLine(signal.Weight) + step.CardMetaText[anchors.Length..];

            if (!signal.IsSuggested) continue;
            string room = signal.Files.Count > 0
                ? $"▸ room: {ArchGraphProjector.Plural(signal.Files.Count, "file")}, {FormatLines(signal.Lines)}"
                : "▸ room suggested";
            step.CardMetaText = string.IsNullOrWhiteSpace(step.CardMetaText) ? room : $"{step.CardMetaText} · {room}";
        }
    }

    /// <summary>"640 lines", "4.2k lines".</summary>
    internal static string FormatLines(int lines) =>
        lines >= 1000 ? $"{lines / 1000.0:0.#}k lines" : ArchGraphProjector.Plural(lines, "line");

    /// <summary>The card line's size: "140 lines"; "code gone" when every anchored file is gone (moved or deleted).</summary>
    internal const string CodeGoneText = "code gone";

    /// <summary>The card line's size when its files hold nothing to measure (no symbol in their outline).</summary>
    internal const string SizeUnknownText = "size unknown";

    internal static string WeightLine(ArchStepWeight weight) =>
        weight.IsCodeGone ? CodeGoneText : weight.IsSizeUnknown ? SizeUnknownText : FormatLines(weight.Lines);

    /// <summary>
    /// "3 anchors · 2 files · 140 lines"; a file that is gone is said so ("2 files (1 gone)"), and with all of them gone
    /// the lines are left out: "2 anchors · 1 file gone".
    /// </summary>
    internal static string WeightSizeText(ArchStepWeight weight)
    {
        string anchors = ArchGraphProjector.Plural(weight.Anchors, "anchor");
        int gone = weight.SafeMissingFiles.Count;
        if (weight.IsCodeGone) return $"{anchors} · {ArchGraphProjector.Plural(gone, "file")} gone";
        string files = ArchGraphProjector.Plural(weight.Files.Count, "file") + (gone > 0 ? $" ({gone} gone)" : string.Empty);
        return $"{anchors} · {files} · {WeightLine(weight)}";
    }

    /// <summary>Where a room starts: its first step no step of the same room leads to (else its first step).</summary>
    internal static string? EntryStepOf(ArchLevel1Graph level1, ArchRoomTree tree, string flowId)
    {
        var ids = new HashSet<string>(tree.StepIdsOf(flowId), StringComparer.OrdinalIgnoreCase);
        var led = new HashSet<string>(
            level1.Edges.Where(e => ids.Contains(e.SourceStepId) && ids.Contains(e.TargetStepId)).Select(e => e.TargetStepId),
            StringComparer.OrdinalIgnoreCase);
        var inRoom = level1.Steps.Where(s => ids.Contains(s.Id)).ToList();
        return (inRoom.FirstOrDefault(s => !led.Contains(s.Id)) ?? inRoom.FirstOrDefault())?.Id;
    }

    private const string NormalEdgeColorHex = ArchEdgeColors.Normal, ErrorBranchColorHex = ArchEdgeColors.ErrorBranch;
}
