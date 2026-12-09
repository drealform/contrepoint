using System;
using System.Collections.Generic;
using System.Linq;
using WonderBuild.Architecture;
using WonderBuild.Architecture.Anchors;
using WonderBuild.Architecture.Level0;
using WonderBuild.Architecture.Level1;
using WonderBuild.Architecture.Runs;
using WonderBuild.Architecture.Staleness;
using WonderBuild.Core.Ipc;
using WonderBuild.Presentation.Common;
using WonderBuild.Presentation.Architecture.Graph;
using WonderBuild.Presentation.Staging.ViewModels.Graph;

namespace WonderBuild.Presentation.Architecture;

internal static partial class ArchGraphProjector
{
    public static ArchProjectedView ProjectLevel1(
        ArchSubsystemNode subsystem,
        ArchEvaluationReport report,
        ArchCanvasFilterResult filter,
        IReadOnlyDictionary<string, ArchLiveContextOverlay> overlays,
        string? focusedNodeId,
        ArchCardActionCallbacks actions,
        string? activeFlowId = null,
        ArchRoomTree? rooms = null)
    {
        var graph = new StagingGraph();
        var specItems = new List<ArchLinearSpecItem>();
        var level1 = subsystem.Level1Graph;
        if (level1 == null)
        {
            return new ArchProjectedView(graph, Array.Empty<ArchSubsystemVertex>(), Array.Empty<ArchSubsystemVertex>(), specItems, Array.Empty<ArchDivergenceEdge>());
        }

        report.SubsystemResults.TryGetValue(subsystem.Id, out var subStaleness);
        var divergences = subStaleness?.Level1Divergences ?? Array.Empty<ArchDivergenceEdge>();
        var vertexById = new Dictionary<string, IStagingVertex>(StringComparer.OrdinalIgnoreCase);
        // A room's view (rooms and a flow shown): only its own steps; other rooms are doors (ArchViewProjector.Rooms).
        var room = activeFlowId != null ? rooms?.Find(activeFlowId) : null;
        var flowFilter = room != null ? FlowFilter.ForRoom(rooms!, room) : FlowFilter.For(level1, activeFlowId);

        var starts = StartStepsOf(level1, flowFilter.InFlow, room != null ? rooms : null, room);
        foreach (var step in level1.Steps)
        {
            if (!filter.VisibleNodeIds.Contains(step.Id) || !flowFilter.Shows(step.Id)) continue;
            var card = CreateStepVertex(subsystem, step, subStaleness, filter, overlays, focusedNodeId, actions);
            if (flowFilter.IsNeighbor(step.Id)) card.CardOpacity = Math.Min(card.CardOpacity, OtherFlowOpacity);
            card.IsStart = starts.Contains(step.Id);
            graph.AddVertex(card);
            vertexById[step.Id] = card;
        }

        // With nothing drawn (a filter hides every step) the hops out are not drawn either: the view is empty.
        bool anyStepDrawn = vertexById.Count > 0;
        foreach (var portal in level1.Portals ?? Array.Empty<ArchExternalPortal>())
        {
            if (!anyStepDrawn) break;
            // A hop out of a step the filter hides would float with no step to hang from.
            if (portal.FromStepId is { } hiddenFrom && !vertexById.ContainsKey(hiddenFrom) &&
                level1.Steps.Any(s => string.Equals(s.Id, hiddenFrom, StringComparison.OrdinalIgnoreCase)) &&
                !filter.VisibleNodeIds.Contains(hiddenFrom))
            {
                continue;
            }
            // In a room: the portals of its own steps; one with no step (mapped before steps were asked for) is the lobby's.
            // A step no longer in the graph counts as none: the portal stays in the lobby rather than in no room at all.
            if (room != null && (portal.FromStepId is { } fromStep && rooms!.RoomOfStep(fromStep) is { } fromRoom
                    ? !string.Equals(fromRoom.FlowId, room.FlowId, StringComparison.OrdinalIgnoreCase)
                    : !room.IsMain))
            {
                continue;
            }
            var portalVertex = new ArchPortalVertex
            {
                NodeId = portal.Id,
                TargetSubsystemId = portal.TargetSubsystemId,
                TargetStepId = portal.TargetStepId,
                Label = portal.Label,
                IsIncoming = portal.IsIncoming,
                IsOutOfScope = false,
                NavigateCommand = new RelayCommand(() => actions.NavigateToNode(portal.TargetStepId ?? portal.TargetSubsystemId, portal.TargetSubsystemId))
            };
            graph.AddVertex(portalVertex);
            vertexById[portal.Id] = portalVertex;

            var anchorStep = portal.FromStepId != null && vertexById.ContainsKey(portal.FromStepId)
                ? level1.Steps.FirstOrDefault(s => string.Equals(s.Id, portal.FromStepId, StringComparison.OrdinalIgnoreCase))
                : portal.IsIncoming
                    ? level1.Steps.FirstOrDefault(s => vertexById.ContainsKey(s.Id))
                    : level1.Steps.LastOrDefault(s => vertexById.ContainsKey(s.Id));
            if (anchorStep != null && vertexById.TryGetValue(anchorStep.Id, out var stepVertex))
            {
                var (src, tgt) = portal.IsIncoming ? ((IStagingVertex)portalVertex, stepVertex) : (stepVertex, (IStagingVertex)portalVertex);
                graph.AddEdge(new StagingEdge(src, tgt, NormalEdgeColorHex) { Kind = StagingEdgeKind.ArchHop });
            }
        }

        // In a room: only the out-of-filter neighbours of its own drawn steps. A neighbour in another room is reached by
        // that room's door (same edge), and one of another room's step is not this room's.
        var stubs = room == null
            ? filter.ExternalPortals
            : filter.ExternalPortals.Where(stub =>
                    string.Equals(rooms!.RoomOfStep(stub.TargetNodeId)?.FlowId, room.FlowId, StringComparison.OrdinalIgnoreCase) &&
                    level1.Edges.Any(e =>
                        (string.Equals(e.SourceStepId, stub.TargetNodeId, StringComparison.OrdinalIgnoreCase) && vertexById.ContainsKey(e.TargetStepId)) ||
                        (string.Equals(e.TargetStepId, stub.TargetNodeId, StringComparison.OrdinalIgnoreCase) && vertexById.ContainsKey(e.SourceStepId))))
                .ToList();
        AddExternalPortals(graph, vertexById, stubs, actions, subsystem.Id);

        foreach (var edge in level1.Edges)
        {
            if (!TryResolveEndpoints(vertexById, edge.SourceStepId, edge.TargetStepId, out var src, out var tgt)) continue;
            string color = edge.IsErrorBranch ? ErrorBranchColorHex : NormalEdgeColorHex;

            graph.AddEdge(new StagingEdge(src, tgt, color)
            {
                Kind = StagingEdgeKind.Dependency,
                IsErrorBranch = edge.IsErrorBranch,
                IsParallel = edge.IsParallel,
                ConditionLabel = ArchStepEdge.DisplayLabelOf(edge.ConditionLabel, edge.IsParallel),
                Reason = ParallelReason(edge, edge.ConditionLabel ?? (edge.IsErrorBranch ? "Error / fallback branch" : string.Empty)),
                ArchEdgeId = ArchEdgeIds.Flow(edge.Id)
            });
        }

        foreach (var div in divergences)
        {
            if (!TryResolveEndpoints(vertexById, div.SourceNodeId, div.TargetNodeId, out var src, out var tgt)) continue;
            graph.AddEdge(new StagingEdge(src, tgt, DivergenceColorHex)
            {
                Kind = StagingEdgeKind.Divergence,
                Reason = div.Reason,
                ArchEdgeId = ArchEdgeIds.Divergence(div)
            });
        }

        foreach (var step in level1.Steps.Where(s => filter.VisibleNodeIds.Contains(s.Id) && flowFilter.InFlow(s.Id)))
        {
            ArchStepStalenessResult? stepSt = null;
            subStaleness?.StepResults.TryGetValue(step.Id, out stepSt);
            var outgoing = level1.Edges
                .Where(e => string.Equals(e.SourceStepId, step.Id, StringComparison.OrdinalIgnoreCase))
                .Select(e =>
                {
                    string targetTitle = level1.Steps.FirstOrDefault(s => string.Equals(s.Id, e.TargetStepId, StringComparison.OrdinalIgnoreCase))?.Title ?? e.TargetStepId;
                    return string.IsNullOrWhiteSpace(e.ConditionLabel) ? targetTitle : $"{targetTitle} ({e.ConditionLabel})";
                })
                .ToList();

            string anchors = step.SafeAnchors.Count == 0
                ? "Unanchored"
                : string.Join(", ", step.SafeAnchors.Select(a => $"{System.IO.Path.GetFileName(a.RelativeFilePath)}:{a.SymbolPath}"));

            specItems.Add(new ArchLinearSpecItem(
                NodeId: step.Id,
                KindLabel: step.Kind.ToString(),
                Title: step.Title,
                Summary: step.BehaviorSummary,
                InvariantNote: step.InvariantNote,
                AnchorsSummary: anchors,
                StalenessLabel: stepSt == null || stepSt.Staleness == ArchNodeStaleness.Clean ? null
                    : stepSt.Staleness == ArchNodeStaleness.Edited ? ArchStepVertex.EditedBadgeText(stepSt.IsUnsaved, stepSt.IsUncommitted)
                    // Broken shows as Stale everywhere the user reads it (the stored name stays).
                    : stepSt.Staleness == ArchNodeStaleness.Broken ? "Stale"
                    : stepSt.Staleness.ToString(),
                OutgoingSummary: outgoing.Count > 0 ? "Next: " + string.Join(" → ", outgoing) : null,
                FocusCommand: new RelayCommand(() => actions.NavigateToNode(step.Id, subsystem.Id))));
        }

        return new ArchProjectedView(graph, Array.Empty<ArchSubsystemVertex>(), Array.Empty<ArchSubsystemVertex>(), specItems, divergences);
    }

    /// <summary>The title of <paramref name="step"/>'s flow, or null when the graph is one flow or the step is in none.</summary>
    internal static string? FlowTitleOf(ArchLevel1Graph? graph, ArchStepNode step) =>
        step.FlowId == null ? null : graph?.SafeFlows.FirstOrDefault(f => string.Equals(f.Id, step.FlowId, StringComparison.OrdinalIgnoreCase))?.Title;

    /// <summary>
    /// An edge's hover text: <paramref name="text"/>, after "Runs in parallel" when the source does not wait for the
    /// target (<see cref="ArchStepEdge.IsParallel"/>).
    /// </summary>
    internal static string ParallelReason(ArchStepEdge edge, string text) =>
        !edge.IsParallel ? text
        : string.IsNullOrWhiteSpace(text) ? ParallelHoverText
        : $"{ParallelHoverText}: {text}";

    internal const string ParallelHoverText = "Runs in parallel (the step goes on without waiting)";

    /// <summary>
    /// The steps that get the Start badge: per flow (in a room's view, the room), each step no other step of it leads to
    /// and that leads somewhere in it (a step on its own starts nothing, unless it is the flow's only step). A flow where
    /// every step is led to (a loop) starts at <see cref="ArchViewProjector.EntryStepOf"/> in a room, else at its first
    /// step. Worked out on the whole flow, so a filter that hides its first step does not move the badge.
    /// </summary>
    internal static HashSet<string> StartStepsOf(ArchLevel1Graph level1, Func<string, bool> inView, ArchRoomTree? rooms, ArchRoom? room)
    {
        var starts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var shown = level1.Steps.Where(s => inView(s.Id)).ToList();
        string GroupOf(ArchStepNode s) => room != null ? room.FlowId : s.FlowId ?? string.Empty;
        var groupById = shown.ToDictionary(s => s.Id, GroupOf, StringComparer.OrdinalIgnoreCase);
        var inner = level1.Edges.Where(e =>
                !string.Equals(e.SourceStepId, e.TargetStepId, StringComparison.OrdinalIgnoreCase) &&
                groupById.TryGetValue(e.SourceStepId, out var g1) && groupById.TryGetValue(e.TargetStepId, out var g2) &&
                string.Equals(g1, g2, StringComparison.OrdinalIgnoreCase))
            .ToList();
        var led = new HashSet<string>(inner.Select(e => e.TargetStepId), StringComparer.OrdinalIgnoreCase);
        var leads = new HashSet<string>(inner.Select(e => e.SourceStepId), StringComparer.OrdinalIgnoreCase);
        foreach (var group in shown.GroupBy(GroupOf, StringComparer.OrdinalIgnoreCase))
        {
            var steps = group.ToList();
            var found = steps.Where(s => !led.Contains(s.Id) && (leads.Contains(s.Id) || steps.Count == 1)).Select(s => s.Id).ToList();
            if (found.Count == 0 && steps.Any(s => led.Contains(s.Id)))
            {
                string? entry = room != null && rooms != null ? ArchViewProjector.EntryStepOf(level1, rooms, room.FlowId) : null;
                found.Add(entry != null && groupById.ContainsKey(entry) ? entry : steps.First(s => led.Contains(s.Id)).Id);
            }
            starts.UnionWith(found);
        }
        return starts;
    }

    /// <summary>The opacity of another flow's step drawn because a step of the shown flow links to it.</summary>
    internal const double OtherFlowOpacity = 0.55;

    /// <summary>
    /// Which steps a Level 1 view narrowed to one flow shows: the flow's steps and the steps in no flow (steps the model
    /// left unassigned) in full, plus the other flows' steps one edge away, dimmed. No active flow: all.
    /// </summary>
    private sealed class FlowFilter
    {
        private readonly HashSet<string>? _inFlow;
        private readonly HashSet<string> _neighbors = new(StringComparer.OrdinalIgnoreCase);

        private FlowFilter(HashSet<string>? inFlow) => _inFlow = inFlow;

        public static FlowFilter For(ArchLevel1Graph graph, string? activeFlowId)
        {
            if (activeFlowId == null || !graph.SafeFlows.Any(f => string.Equals(f.Id, activeFlowId, StringComparison.OrdinalIgnoreCase)))
            {
                return new FlowFilter(null);
            }

            var inFlow = new HashSet<string>(
                graph.Steps.Where(s => s.FlowId == null || string.Equals(s.FlowId, activeFlowId, StringComparison.OrdinalIgnoreCase)).Select(s => s.Id),
                StringComparer.OrdinalIgnoreCase);
            var result = new FlowFilter(inFlow);
            foreach (var edge in graph.Edges)
            {
                bool src = inFlow.Contains(edge.SourceStepId), tgt = inFlow.Contains(edge.TargetStepId);
                if (src && !tgt) result._neighbors.Add(edge.TargetStepId);
                else if (tgt && !src) result._neighbors.Add(edge.SourceStepId);
            }
            return result;
        }

        /// <summary>A room's view: its own steps (the lobby's include the steps in no flow) and no neighbours.</summary>
        public static FlowFilter ForRoom(ArchRoomTree rooms, ArchRoom room) =>
            new(new HashSet<string>(
                rooms.StepIdsOf(room.FlowId),
                StringComparer.OrdinalIgnoreCase));

        public bool InFlow(string stepId) => _inFlow == null || _inFlow.Contains(stepId);

        public bool IsNeighbor(string stepId) => _neighbors.Contains(stepId);

        public bool Shows(string stepId) => InFlow(stepId) || IsNeighbor(stepId);
    }

    public static ArchProjectedView ProjectStructuralFiles(
        ArchSubsystemNode subsystem,
        WorkspaceSymbolMapPayload symbolMap,
        ArchSubsystemMembership membership,
        DeterministicLevel0Builder builder,
        ArchCardActionCallbacks actions,
        IReadOnlySet<string>? focusFiles = null)
    {
        var view = builder.BuildStructuralView(subsystem, symbolMap, membership);
        // Level 2: only the focused step's files and the files they reference or are referenced by.
        HashSet<string>? keep = null;
        if (focusFiles is { Count: > 0 })
        {
            keep = new HashSet<string>(focusFiles, StringComparer.OrdinalIgnoreCase);
            foreach (var edge in view.FileEdges)
            {
                if (focusFiles.Contains(edge.SourceFile)) keep.Add(edge.TargetFile);
                if (focusFiles.Contains(edge.TargetFile)) keep.Add(edge.SourceFile);
            }
        }
        var graph = new StagingGraph();
        var specItems = new List<ArchLinearSpecItem>();
        var vertexByFile = new Dictionary<string, ArchStructuralFileVertex>(StringComparer.OrdinalIgnoreCase);

        foreach (var file in view.Files)
        {
            if (keep != null && !keep.Contains(file.RelativeFilePath)) continue;
            bool isFocus = focusFiles?.Contains(file.RelativeFilePath) == true;
            var topSymbols = file.Types
                .Take(6)
                .Select(t => $"{t.Kind} {t.Name}")
                .ToList();

            string relPath = file.RelativeFilePath;
            var card = new ArchStructuralFileVertex
            {
                NodeId = $"file:{relPath}",
                RelativeFilePath = relPath,
                FileName = System.IO.Path.GetFileName(relPath),
                SymbolCount = file.Types.Count,
                TopSymbols = topSymbols,
                CardMetaText = Plural(file.Types.Count, "type"),
                StatusBadgeKind = isFocus ? ArchStatusBadgeKind.StepCode : ArchStatusBadgeKind.None,
                StatusBadgeText = isFocus ? "this step" : null,
                CardOpacity = keep == null || isFocus ? 1.0 : 0.6,
                LocateFileCommand = new AsyncRelayCommand(() => actions.LocateAnchorAsync(relPath, file.Types.FirstOrDefault()?.Name ?? string.Empty))
            };
            graph.AddVertex(card);
            vertexByFile[relPath] = card;

            specItems.Add(new ArchLinearSpecItem(
                NodeId: card.NodeId,
                KindLabel: "File",
                Title: card.FileName,
                Summary: card.SymbolsSummary,
                InvariantNote: null,
                AnchorsSummary: relPath,
                StalenessLabel: null,
                OutgoingSummary: file.ReferencedFiles.Count > 0
                    ? "References: " + string.Join(", ", file.ReferencedFiles.Select(System.IO.Path.GetFileName))
                    : null,
                FocusCommand: card.LocateFileCommand));
        }

        foreach (var edge in view.FileEdges)
        {
            if (vertexByFile.TryGetValue(edge.SourceFile, out var src) &&
                vertexByFile.TryGetValue(edge.TargetFile, out var tgt))
            {
                graph.AddEdge(new StagingEdge(src, tgt, NormalEdgeColorHex)
                {
                    Kind = StagingEdgeKind.Dependency,
                    Weight = Math.Max(1, edge.ReferencedTypes.Count),
                    ReferenceNames = edge.ReferencedTypes,
                    Reason = edge.ReferencedTypes.Count > 0 ? string.Join(", ", edge.ReferencedTypes) : string.Empty
                });
            }
        }

        return new ArchProjectedView(graph, Array.Empty<ArchSubsystemVertex>(), Array.Empty<ArchSubsystemVertex>(), specItems, Array.Empty<ArchDivergenceEdge>());
    }

    private static ArchSubsystemVertex CreateSubsystemVertex(
        ArchSubsystemNode sub,
        ArchEvaluationReport report,
        ArchCanvasFilterResult filter,
        IReadOnlyDictionary<string, ArchLiveContextOverlay> overlays,
        string? focusedNodeId,
        ArchCardActionCallbacks actions)
    {
        report.SubsystemResults.TryGetValue(sub.Id, out var st);
        filter.CoverageByNodeId.TryGetValue(sub.Id, out var cov);
        overlays.TryGetValue(sub.Id, out var overlay);
        var subBadge = PickStatusBadge(
            st?.BrokenStepCount ?? 0, st?.DriftedStepCount ?? 0, st?.EditedStepCount ?? 0, st?.UnmappedFiles.Count ?? 0,
            overlay?.StagedChangeCount ?? 0, overlay?.PlannedTaskNumbers, overlay?.IsBlastRadius ?? false, splitScope: false,
            unsaved: st?.UnsavedStepCount ?? 0, uncommitted: st?.UncommittedStepCount ?? 0);

        var card = new ArchSubsystemVertex
        {
            NodeId = sub.Id,
            Title = sub.Title,
            Summary = sub.Summary,
            Tier = sub.Tier,
            FolderPatternSummary = sub.FolderPatterns.Count > 0 ? string.Join(", ", sub.FolderPatterns.Take(2)) : string.Empty,
            FileCount = sub.FileCount,
            InvariantNote = sub.InvariantNote,
            IsUserPinned = sub.IsUserPinned,
            IsScopePinned = cov?.IsPinnedInScope ?? false,
            HasLevel1Graph = sub.Level1Graph != null,
            Level1StepCount = sub.Level1Graph?.Steps.Count ?? 0,
            Level1CoveredFileCount = st?.CoveredFileCount ?? 0,
            Level1OwnedFileCount = st?.OwnedFileCount ?? 0,
            Staleness = st?.OverallStaleness ?? ArchNodeStaleness.Clean,
            StalenessPillText = FormatSubsystemStaleness(sub, st),
            ScopeBadgeText = cov?.ScopeBadgeText,
            StagedBadgeText = overlay?.StagedBadgeText,
            PlannedBadgeText = overlay?.PlannedBadgeText,
            IsBlastRadius = overlay?.IsBlastRadius ?? false,
            IsActiveFile = overlay?.IsActiveFile ?? false,
            IsFocused = string.Equals(focusedNodeId, sub.Id, StringComparison.OrdinalIgnoreCase),
            CardOpacity = cov?.CardOpacity ?? 1.0,
            SavedX = sub.SavedX,
            SavedY = sub.SavedY,
            CardMetaText = SubsystemMetaText(sub),
            StatusBadgeText = subBadge.Text,
            StatusBadgeKind = subBadge.Kind,
            ZoomInCommand = new RelayCommand(() => actions.ZoomInSubsystem(sub.Id)),
            OpenStructuralViewCommand = new RelayCommand(() => actions.OpenStructuralView(sub.Id)),
            MapLevel1Command = new AsyncRelayCommand(() => actions.MapLevel1Async(sub.Id)),
            TogglePinScopeCommand = new RelayCommand(() => actions.TogglePinScope(sub.Id)),
            QuickAskCommand = new RelayCommand(() => actions.QuickAskNode(sub.Id)),
            ToggleFoundationCommand = new RelayCommand(() => actions.ToggleFoundationTier(sub.Id)),
            JumpToStagingCommand = new RelayCommand(() => actions.JumpToStaging(sub.Id)),
            ForbidFromCommand = actions.BeginForbidFromNode == null
                ? null
                : new RelayCommand(() => actions.BeginForbidFromNode(sub.Id))
        };
        card.MetadataEdited = (title, note) => actions.UpdateNodeMetadata(sub.Id, title, note);
        return card;
    }

    private static ArchStepVertex CreateStepVertex(
        ArchSubsystemNode subsystem,
        ArchStepNode step,
        ArchSubsystemStalenessResult? subStaleness,
        ArchCanvasFilterResult filter,
        IReadOnlyDictionary<string, ArchLiveContextOverlay> overlays,
        string? focusedNodeId,
        ArchCardActionCallbacks actions)
    {
        ArchStepStalenessResult? stepSt = null;
        subStaleness?.StepResults.TryGetValue(step.Id, out stepSt);
        filter.CoverageByNodeId.TryGetValue(step.Id, out var cov);
        overlays.TryGetValue(step.Id, out var overlay);

        var staleness = stepSt?.Staleness ?? ArchNodeStaleness.Clean;
        var anchorStByKey = (stepSt?.Anchors ?? Array.Empty<ArchAnchorStalenessResult>())
            .GroupBy(a => $"{a.Anchor.RelativeFilePath}::{a.Anchor.SymbolPath}", StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First().Staleness, StringComparer.OrdinalIgnoreCase);

        var firstAnchor = step.SafeAnchors.FirstOrDefault();
        bool isSplit = cov?.CoverageKind == ArchScopeCoverageKind.SplitScope;
        var stepBadge = PickStatusBadge(
            staleness == ArchNodeStaleness.Broken ? 1 : 0,
            staleness == ArchNodeStaleness.Drifted ? 1 : 0,
            staleness == ArchNodeStaleness.Edited ? 1 : 0,
            unmappedFiles: 0,
            overlay?.StagedChangeCount ?? 0,
            overlay?.PlannedTaskNumbers,
            overlay?.IsBlastRadius ?? false,
            isSplit,
            isStep: true,
            unsaved: staleness == ArchNodeStaleness.Edited && stepSt?.IsUnsaved == true ? 1 : 0,
            uncommitted: staleness == ArchNodeStaleness.Edited && stepSt?.IsUncommitted == true ? 1 : 0);
        var card = new ArchStepVertex
        {
            NodeId = step.Id,
            SubsystemId = subsystem.Id,
            Title = step.Title,
            BehaviorSummary = step.BehaviorSummary,
            Kind = step.Kind,
            InvariantNote = step.InvariantNote,
            FlowTitle = FlowTitleOf(subsystem.Level1Graph, step),
            FlowId = step.FlowId,
            FlowColorHex = ArchFlowDeclutter.ColorOf(subsystem.Level1Graph, step.FlowId),
            IsUserPinned = step.IsUserPinned,
            // Pinned itself (or through its room): a project pinned whole pins every step, which would mark them all.
            IsScopePinned = cov?.IsPinnedItself ?? false,
            Staleness = staleness,
            IsUnsavedEdit = staleness == ArchNodeStaleness.Edited && stepSt?.IsUnsaved == true,
            IsUncommittedEdit = staleness == ArchNodeStaleness.Edited && stepSt?.IsUncommitted == true,
            ScopeBadgeText = cov?.CoverageKind == ArchScopeCoverageKind.SplitScope ? null : cov?.ScopeBadgeText,
            SplitScopeWarningText = cov?.CoverageKind == ArchScopeCoverageKind.SplitScope ? cov.WarningText : null,
            StagedBadgeText = overlay?.StagedBadgeText,
            PlannedBadgeText = overlay?.PlannedBadgeText,
            IsBlastRadius = overlay?.IsBlastRadius ?? false,
            IsFocused = string.Equals(focusedNodeId, step.Id, StringComparison.OrdinalIgnoreCase),
            CardOpacity = cov?.CardOpacity ?? 1.0,
            SavedX = step.SavedX,
            SavedY = step.SavedY,
            CardMetaText = step.SafeAnchors.Count == 0 ? "No anchors" : Plural(step.SafeAnchors.Count, "anchor"),
            StatusBadgeText = stepBadge.Text,
            StatusBadgeKind = stepBadge.Kind,
            LocatePrimaryAnchorCommand = firstAnchor != null
                ? new AsyncRelayCommand(() => actions.LocateAnchorAsync(firstAnchor.RelativeFilePath, firstAnchor.SymbolPath))
                : null,
            TogglePinScopeCommand = new RelayCommand(() => actions.TogglePinScope(step.Id)),
            UpdateStepCommand = new AsyncRelayCommand(() => actions.UpdateStepAsync(step.Id)),
            QuickAskCommand = new RelayCommand(() => actions.QuickAskNode(step.Id)),
            JumpToStagingCommand = new RelayCommand(() => actions.JumpToStaging(step.Id))
        };

        foreach (var anchor in step.SafeAnchors)
        {
            string key = $"{anchor.RelativeFilePath}::{anchor.SymbolPath}";
            var aStaleness = anchorStByKey.TryGetValue(key, out var s) ? s : ArchNodeStaleness.Clean;
            string rel = anchor.RelativeFilePath;
            string sym = anchor.SymbolPath;
            card.Anchors.Add(new ArchAnchorChipViewModel(
                rel,
                sym,
                aStaleness,
                new AsyncRelayCommand(() => actions.LocateAnchorAsync(rel, sym))));
        }

        card.MetadataEdited = (title, note) => actions.UpdateNodeMetadata(step.Id, title, note);
        return card;
    }

    private static void AddExternalPortals(
        StagingGraph graph,
        Dictionary<string, IStagingVertex> vertexById,
        IReadOnlyList<ArchScopePortalStub> stubs,
        ArchCardActionCallbacks actions,
        string? currentSubsystemId = null,
        IReadOnlyDictionary<string, IReadOnlyList<string>>? scopeIdsByNode = null)
    {
        foreach (var stub in stubs)
        {
            if (vertexById.ContainsKey(stub.TargetNodeId)) continue;
            string targetSubId = currentSubsystemId ?? stub.TargetNodeId;
            string? targetStepId = currentSubsystemId != null ? stub.TargetNodeId : null;
            string nodeId = stub.TargetNodeId;
            // What Add to Scope pins: the node itself, or every member a hidden group's portal stands for.
            IReadOnlyList<string> scopeIds = scopeIdsByNode != null && scopeIdsByNode.TryGetValue(nodeId, out var ids) ? ids : new[] { nodeId };

            var portal = new ArchPortalVertex
            {
                NodeId = $"portal:{nodeId}",
                TargetSubsystemId = targetSubId,
                TargetStepId = targetStepId,
                Label = stub.Label,
                IsIncoming = stub.IsIncoming,
                IsOutOfScope = stub.CanAddToScope,
                NavigateCommand = new RelayCommand(() => actions.NavigateToNode(nodeId, targetSubId)),
                AddToScopeCommand = stub.CanAddToScope
                    ? new RelayCommand(() => actions.AddPortalToScope(scopeIds))
                    : null
            };
            graph.AddVertex(portal);
            vertexById[nodeId] = portal;
        }
    }

    private static bool TryResolveEndpoints(
        Dictionary<string, IStagingVertex> vertexById,
        string sourceId,
        string targetId,
        out IStagingVertex source,
        out IStagingVertex target)
    {
        source = null!;
        target = null!;
        return !string.Equals(sourceId, targetId, StringComparison.OrdinalIgnoreCase)
            && vertexById.TryGetValue(sourceId, out source!)
            && vertexById.TryGetValue(targetId, out target!);
    }

    internal static string Plural(int count, string noun) => Plural(count, noun, noun + "s");

    internal static string Plural(int count, string singular, string plural) =>
        $"{count.ToString(System.Globalization.CultureInfo.InvariantCulture)} {(count == 1 ? singular : plural)}";

    /// <summary>"31 files · 9 steps" for a mapped subsystem, "31 files" otherwise.</summary>
    internal static string SubsystemMetaText(ArchSubsystemNode sub)
    {
        string files = Plural(sub.FileCount, "file");
        return sub.Level1Graph != null ? $"{files} · {Plural(sub.Level1Graph.Steps.Count, "step")}" : files;
    }

    /// <summary>
    /// The one badge a slim card shows, highest first: Broken &gt; Drifted (new unmapped files count as drift) &gt;
    /// work in progress (Unsaved / Uncommitted) &gt; Staged &gt; Planned &gt; Blast radius &gt; Split scope &gt; Edited.
    /// Edited (committed since the map was made) is quiet and last, so a pile of committed edits never hides anything.
    /// <paramref name="unsaved"/> and <paramref name="uncommitted"/> count the Edited steps whose change is unsaved only
    /// or uncommitted (part of <paramref name="edited"/>); for a step they are 0 or 1.
    /// </summary>
    internal static (string? Text, ArchStatusBadgeKind Kind) PickStatusBadge(
        int broken,
        int drifted,
        int edited,
        int unmappedFiles,
        int stagedChanges,
        IReadOnlyList<int>? plannedTasks,
        bool isBlastRadius,
        bool splitScope,
        bool isStep = false,
        int unsaved = 0,
        int uncommitted = 0)
    {
        if (broken > 0) return (isStep ? "Stale" : $"{broken} stale", ArchStatusBadgeKind.Broken);
        if (drifted > 0) return (isStep ? "Drifted" : $"{drifted} drifted", ArchStatusBadgeKind.Drifted);
        if (unmappedFiles > 0) return ($"{Plural(unmappedFiles, "new file")}", ArchStatusBadgeKind.Drifted);
        int inProgress = unsaved + uncommitted;
        if (inProgress > 0)
        {
            // Unsaved changes are not committed either: a mix counts as uncommitted.
            var kind = uncommitted > 0 ? ArchStatusBadgeKind.Uncommitted : ArchStatusBadgeKind.Unsaved;
            string text = isStep
                ? ArchStepVertex.EditedBadgeText(isUnsaved: uncommitted == 0, isUncommitted: uncommitted > 0)
                : uncommitted > 0 ? $"{inProgress} uncommitted" : $"● {inProgress} unsaved";
            return (text, kind);
        }
        if (stagedChanges > 0) return ($"{stagedChanges} staged", ArchStatusBadgeKind.Staged);
        if (plannedTasks is { Count: > 0 })
        {
            return ("Planned " + string.Join(", ", plannedTasks.Select(n => $"#{n}")), ArchStatusBadgeKind.Planned);
        }
        if (isBlastRadius) return ("Blast radius", ArchStatusBadgeKind.BlastRadius);
        if (splitScope) return ("Split scope", ArchStatusBadgeKind.SplitScope);
        if (edited > 0) return (isStep ? "Edited" : $"{edited} edited", ArchStatusBadgeKind.Edited);
        return (null, ArchStatusBadgeKind.None);
    }

    private static string FormatSubsystemStaleness(ArchSubsystemNode sub, ArchSubsystemStalenessResult? st)
    {
        if (st == null) return "Clean";
        if (st.BrokenStepCount > 0) return $"{st.BrokenStepCount} stale";
        if (st.DriftedStepCount > 0) return $"{st.DriftedStepCount} drifted";
        if (st.EditedStepCount > 0) return $"{st.EditedStepCount} edited";
        return st.UnmappedFiles.Count > 0 ? $"{st.UnmappedFiles.Count} unmapped" : "Clean";
    }
}
