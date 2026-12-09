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

/// <summary>Actions injected by <see cref="ArchTabViewModel"/> into projected graph cards.</summary>
internal sealed record ArchCardActionCallbacks(
    Action<string> ZoomInSubsystem,
    Action<string> OpenStructuralView,
    Func<string, System.Threading.Tasks.Task> MapLevel1Async,
    Action<string> TogglePinScope,
    Action<IReadOnlyList<string>> AddPortalToScope,
    Action<string, string?> NavigateToNode,
    Action<string> QuickAskNode,
    Action<string, string?, string?> UpdateNodeMetadata,
    Action<string> ToggleFoundationTier,
    Action<string> JumpToStaging,
    Func<string, string, System.Threading.Tasks.Task> LocateAnchorAsync,
    Func<string, System.Threading.Tasks.Task> UpdateStepAsync,
    Action<string>? BeginForbidFromNode = null,
    Action<string>? OpenGroup = null,
    Action<string>? TogglePinGroup = null,
    Action<string, string?, string?>? RenameGroup = null,
    Action<string>? Ungroup = null);

/// <summary>Projected canvas bundle built deterministically from <see cref="WorkspaceArchitectureRecord"/>.</summary>
internal sealed record ArchProjectedView(
    StagingGraph Graph,
    IReadOnlyList<ArchSubsystemVertex> FoundationCards,
    IReadOnlyList<ArchSubsystemVertex> TestSuiteCards,
    IReadOnlyList<ArchLinearSpecItem> LinearSpecItems,
    IReadOnlyList<ArchDivergenceEdge> ActiveDivergences);

/// <summary>
/// Pure projection layer turning domain <see cref="WorkspaceArchitectureRecord"/> + evaluation reports +
/// <see cref="ArchScopeCoverageEvaluator"/> output into shared <see cref="StagingGraph"/> vertices/edges
/// consumed identically by WPF and Godot.
/// </summary>
internal static partial class ArchGraphProjector
{
    private const string DivergenceColorHex = ArchEdgeColors.Divergence;
    private const string ForbiddenColorHex = ArchEdgeColors.Forbidden;
    private const string ErrorBranchColorHex = ArchEdgeColors.ErrorBranch;
    private const string NormalEdgeColorHex = ArchEdgeColors.Normal;

    public static ArchProjectedView ProjectLevel0(
        WorkspaceArchitectureRecord architecture,
        WorkspaceSymbolMapPayload? symbolMap,
        ArchEvaluationReport report,
        ArchCanvasFilterResult filter,
        IReadOnlyDictionary<string, ArchLiveContextOverlay> overlays,
        string? focusedNodeId,
        ArchCardActionCallbacks actions)
    {
        var graph = new StagingGraph();
        var foundations = new List<ArchSubsystemVertex>();
        var testSuites = new List<ArchSubsystemVertex>();
        var specItems = new List<ArchLinearSpecItem>();
        var vertexById = new Dictionary<string, IStagingVertex>(StringComparer.OrdinalIgnoreCase);

        // Groups are an overlay: a grouped subsystem is drawn as its group's card (shown when any member is visible).
        var groups = ArchSubsystemGrouping.EffectiveGroups(architecture);
        var groupOfMember = ArchSubsystemGrouping.GroupOfMember(groups);
        var groupById = groups.ToDictionary(g => g.Id, StringComparer.OrdinalIgnoreCase);
        var titleByNode = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var s in architecture.Subsystems) titleByNode.TryAdd(s.Id, s.Title);
        foreach (var g in groups) titleByNode[g.Id] = g.Title;

        foreach (var sub in architecture.Subsystems)
        {
            if (groupOfMember.TryGetValue(sub.Id, out var groupId))
            {
                if (vertexById.ContainsKey(groupId)) continue;
                var group = groupById[groupId];
                if (!group.MemberIds.Any(filter.VisibleNodeIds.Contains)) continue;
                var groupCard = CreateGroupVertex(group, architecture, report, filter, overlays, focusedNodeId, actions);
                graph.AddVertex(groupCard);
                vertexById[groupId] = groupCard;
                continue;
            }

            var card = CreateSubsystemVertex(sub, report, filter, overlays, focusedNodeId, actions);
            if (sub.Tier == ArchSubsystemTier.SharedFoundation)
            {
                foundations.Add(card);
                continue;
            }

            if (sub.Tier == ArchSubsystemTier.TestSuite)
            {
                testSuites.Add(card);
                continue;
            }

            if (!filter.VisibleNodeIds.Contains(sub.Id)) continue;

            graph.AddVertex(card);
            vertexById[sub.Id] = card;
        }

        var primaryIds = new HashSet<string>(
            architecture.Subsystems.Where(s => s.Tier == ArchSubsystemTier.Primary).Select(s => s.Id),
            StringComparer.OrdinalIgnoreCase);
        // A hidden grouped neighbour is one portal for its group, whatever the direction, as a hidden ungrouped node is one
        // portal. The portal stays keyed by the member the first edge reaches (its node id), and the group id resolves to
        // it too, so the edges aggregated onto the group reach it. Add to Scope pins every member it stands for: each
        // hidden member of the group a stub reaches.
        var primaryPortals = new List<ArchScopePortalStub>();
        var groupPortals = new List<(string MemberId, string GroupId)>();
        var seenPortalNodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var scopeIdsByPortal = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        var portalOfGroup = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var stub in filter.ExternalPortals.Where(p => primaryIds.Contains(p.TargetNodeId)))
        {
            string node = ArchSubsystemGrouping.NodeOf(stub.TargetNodeId, groupOfMember);
            if (vertexById.ContainsKey(node)) continue;
            if (!seenPortalNodes.Add(node))
            {
                // Another member of a group that already has its portal: folded into it.
                if (stub.CanAddToScope && portalOfGroup.TryGetValue(node, out var first) &&
                    !scopeIdsByPortal[first].Contains(stub.TargetNodeId, StringComparer.OrdinalIgnoreCase))
                {
                    scopeIdsByPortal[first].Add(stub.TargetNodeId);
                }
                continue;
            }
            if (string.Equals(node, stub.TargetNodeId, StringComparison.OrdinalIgnoreCase))
            {
                primaryPortals.Add(stub);
                continue;
            }

            primaryPortals.Add(stub with { TargetTitle = titleByNode[node], Label = stub.Label.Replace(stub.TargetTitle, titleByNode[node], StringComparison.Ordinal) });
            groupPortals.Add((stub.TargetNodeId, node));
            portalOfGroup[node] = stub.TargetNodeId;
            scopeIdsByPortal[stub.TargetNodeId] = new List<string> { stub.TargetNodeId };
        }
        AddExternalPortals(graph, vertexById, primaryPortals, actions,
            scopeIdsByNode: scopeIdsByPortal.ToDictionary(p => p.Key, p => (IReadOnlyList<string>)p.Value, StringComparer.OrdinalIgnoreCase));
        foreach (var (memberId, groupId) in groupPortals)
        {
            if (vertexById.TryGetValue(memberId, out var portal)) vertexById.TryAdd(groupId, portal);
        }

        var aggregatedEdges = ArchSubsystemGrouping.AggregateEdges(architecture.SubsystemEdges, groupOfMember);
        AddLevel0Edges(graph, vertexById, aggregatedEdges);
        AddLevel0Divergences(graph, vertexById, ArchSubsystemGrouping.AggregateDivergences(report.Level0Divergences, groupOfMember));

        var emittedGroups = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var sub in architecture.Subsystems.Where(s => s.Tier == ArchSubsystemTier.Primary))
        {
            if (groupOfMember.TryGetValue(sub.Id, out var groupId))
            {
                // Only a shown group card has a spec item; a hidden group's id resolves to its portal.
                if (!emittedGroups.Add(groupId) || vertexById.GetValueOrDefault(groupId) is not ArchGroupVertex) continue;
                var group = groupById[groupId];
                var badges = ArchSubsystemGrouping.AggregateBadges(group, report, overlays, filter, ArchRoomPins.Expand(architecture, architecture.SelectedNodeIds).ToList());
                specItems.Add(new ArchLinearSpecItem(
                    NodeId: group.Id,
                    KindLabel: "Group",
                    Title: group.Title,
                    Summary: group.Summary ?? string.Empty,
                    InvariantNote: null,
                    AnchorsSummary: string.Join(", ", group.MemberIds.Select(m => titleByNode.TryGetValue(m, out var t) ? t : m)),
                    StalenessLabel: badges.StalenessText,
                    OutgoingSummary: OutgoingSummary(group.Id, aggregatedEdges, titleByNode),
                    FocusCommand: new RelayCommand(() => actions.OpenGroup?.Invoke(group.Id))));
                continue;
            }

            if (!filter.VisibleNodeIds.Contains(sub.Id)) continue;
            report.SubsystemResults.TryGetValue(sub.Id, out var st);
            specItems.Add(new ArchLinearSpecItem(
                NodeId: sub.Id,
                KindLabel: "Project",
                Title: sub.Title,
                Summary: sub.Summary,
                InvariantNote: sub.InvariantNote,
                AnchorsSummary: string.Join(", ", sub.FolderPatterns),
                StalenessLabel: FormatSubsystemStaleness(sub, st),
                OutgoingSummary: OutgoingSummary(sub.Id, aggregatedEdges, titleByNode),
                FocusCommand: new RelayCommand(() => actions.ZoomInSubsystem(sub.Id))));
        }

        return new ArchProjectedView(graph, foundations, testSuites, specItems, report.Level0Divergences);
    }

    /// <summary>
    /// An opened group: its members as normal subsystem cards (all their actions), the edges and divergences between
    /// them, and one portal per outside node (a subsystem or another group) for the edges and divergences that leave
    /// or enter the group. The canvas filter applies to the members as on Level 0. Its foundations are the ones its
    /// projects depend on; test suites stay on Level 0 (nothing ties a suite to the projects it tests).
    /// </summary>
    public static ArchProjectedView ProjectGroup(
        WorkspaceArchitectureRecord architecture,
        ArchSubsystemGroup group,
        ArchEvaluationReport report,
        ArchCanvasFilterResult filter,
        IReadOnlyDictionary<string, ArchLiveContextOverlay> overlays,
        string? focusedNodeId,
        ArchCardActionCallbacks actions)
    {
        var graph = new StagingGraph();
        var specItems = new List<ArchLinearSpecItem>();
        var vertexById = new Dictionary<string, IStagingVertex>(StringComparer.OrdinalIgnoreCase);
        var members = new HashSet<string>(group.MemberIds, StringComparer.OrdinalIgnoreCase);
        var groups = ArchSubsystemGrouping.EffectiveGroups(architecture);
        var groupOfMember = ArchSubsystemGrouping.GroupOfMember(groups);
        var titleByNode = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var s in architecture.Subsystems) titleByNode.TryAdd(s.Id, s.Title);
        foreach (var g in groups) titleByNode[g.Id] = g.Title;
        var groupIds = new HashSet<string>(groups.Select(g => g.Id), StringComparer.OrdinalIgnoreCase);

        foreach (var sub in architecture.Subsystems.Where(s => members.Contains(s.Id)))
        {
            if (!filter.VisibleNodeIds.Contains(sub.Id)) continue;
            var card = CreateSubsystemVertex(sub, report, filter, overlays, focusedNodeId, actions);
            graph.AddVertex(card);
            vertexById[sub.Id] = card;
        }

        // Scope / Task filter stubs for members it hides.
        AddExternalPortals(graph, vertexById, filter.ExternalPortals.Where(p => members.Contains(p.TargetNodeId)).ToList(), actions);

        // Portals for everything outside the group, keyed by direction and outside node (group-folded).
        IStagingVertex Portal(string outsideNode, bool incoming)
        {
            string key = $"portal:{(incoming ? "in" : "out")}:{outsideNode}";
            if (vertexById.TryGetValue(key, out var existing)) return existing;
            string title = titleByNode.TryGetValue(outsideNode, out var t) ? t : outsideNode;
            bool isGroup = groupIds.Contains(outsideNode);
            var portal = new ArchPortalVertex
            {
                NodeId = key,
                TargetSubsystemId = outsideNode,
                Label = isGroup ? $"{title} (group)" : title,
                IsIncoming = incoming,
                IsOutOfScope = false,
                NavigateCommand = new RelayCommand(() =>
                {
                    if (isGroup && actions.OpenGroup != null) actions.OpenGroup(outsideNode);
                    else actions.NavigateToNode(outsideNode, outsideNode);
                })
            };
            graph.AddVertex(portal);
            vertexById[key] = portal;
            return portal;
        }

        bool TryEnds(string sourceId, string targetId, out IStagingVertex src, out IStagingVertex tgt)
        {
            src = null!;
            tgt = null!;
            bool srcIn = members.Contains(sourceId);
            bool tgtIn = members.Contains(targetId);
            if (srcIn && tgtIn) return TryResolveEndpoints(vertexById, sourceId, targetId, out src, out tgt);
            if (srcIn && vertexById.TryGetValue(sourceId, out var s1) && titleByNode.ContainsKey(targetId))
            {
                src = s1;
                tgt = Portal(ArchSubsystemGrouping.NodeOf(targetId, groupOfMember), incoming: false);
                return true;
            }
            if (tgtIn && vertexById.TryGetValue(targetId, out var t1) && titleByNode.ContainsKey(sourceId))
            {
                src = Portal(ArchSubsystemGrouping.NodeOf(sourceId, groupOfMember), incoming: true);
                tgt = t1;
                return true;
            }
            return false;
        }

        var primaryIds = new HashSet<string>(
            architecture.Subsystems.Where(s => s.Tier == ArchSubsystemTier.Primary).Select(s => s.Id),
            StringComparer.OrdinalIgnoreCase);
        foreach (var edge in architecture.SubsystemEdges)
        {
            if (!primaryIds.Contains(edge.SourceId) || !primaryIds.Contains(edge.TargetId)) continue;
            if (!TryEnds(edge.SourceId, edge.TargetId, out var src, out var tgt)) continue;
            // The projects themselves: an outside group's card stands for several, and a merged line names each.
            graph.AddEdge(CreateLevel0Edge(src, tgt, edge,
                titleByNode.TryGetValue(edge.SourceId, out var sourceTitle) ? sourceTitle : edge.SourceId,
                titleByNode.TryGetValue(edge.TargetId, out var targetTitle) ? targetTitle : edge.TargetId));
        }

        var groupDivergences = new List<ArchDivergenceEdge>();
        foreach (var div in report.Level0Divergences)
        {
            if (!members.Contains(div.SourceNodeId) && !members.Contains(div.TargetNodeId)) continue;
            groupDivergences.Add(div);
            if (!TryEnds(div.SourceNodeId, div.TargetNodeId, out var src, out var tgt)) continue;
            graph.AddEdge(new StagingEdge(src, tgt, div.IsForbidden ? ForbiddenColorHex : DivergenceColorHex)
            {
                Kind = StagingEdgeKind.Divergence,
                Reason = div.Reason,
                IsForbidden = div.IsForbidden,
                ArchEdgeId = ArchEdgeIds.Divergence(div)
            });
        }

        foreach (var sub in architecture.Subsystems.Where(s => members.Contains(s.Id) && filter.VisibleNodeIds.Contains(s.Id)))
        {
            report.SubsystemResults.TryGetValue(sub.Id, out var st);
            var outgoing = architecture.SubsystemEdges
                .Where(e => string.Equals(e.SourceId, sub.Id, StringComparison.OrdinalIgnoreCase) && titleByNode.ContainsKey(e.TargetId))
                .Select(e => titleByNode[e.TargetId])
                .ToList();
            specItems.Add(new ArchLinearSpecItem(
                NodeId: sub.Id,
                KindLabel: "Project",
                Title: sub.Title,
                Summary: sub.Summary,
                InvariantNote: sub.InvariantNote,
                AnchorsSummary: string.Join(", ", sub.FolderPatterns),
                StalenessLabel: FormatSubsystemStaleness(sub, st),
                OutgoingSummary: outgoing.Count > 0 ? "Depends on: " + string.Join(", ", outgoing) : null,
                FocusCommand: new RelayCommand(() => actions.ZoomInSubsystem(sub.Id))));
        }

        // The foundations its projects use, for the strip under the canvas (the group's projects' code dependencies on them).
        var used = new HashSet<string>(
            architecture.SubsystemEdges.Where(e => members.Contains(e.SourceId)).Select(e => e.TargetId),
            StringComparer.OrdinalIgnoreCase);
        var foundations = architecture.Subsystems
            .Where(s => s.Tier == ArchSubsystemTier.SharedFoundation && used.Contains(s.Id))
            .Select(s => CreateSubsystemVertex(s, report, filter, overlays, focusedNodeId, actions))
            .ToList();

        return new ArchProjectedView(graph, foundations, Array.Empty<ArchSubsystemVertex>(), specItems, groupDivergences);
    }

    private static string? OutgoingSummary(string nodeId, IReadOnlyList<ArchSubsystemEdge> edges, IReadOnlyDictionary<string, string> titleByNode)
    {
        var outgoing = edges
            .Where(e => string.Equals(e.SourceId, nodeId, StringComparison.OrdinalIgnoreCase))
            .Select(e => titleByNode.TryGetValue(e.TargetId, out var t) ? t : e.TargetId)
            .ToList();
        return outgoing.Count > 0 ? "Depends on: " + string.Join(", ", outgoing) : null;
    }

    private static void AddLevel0Edges(StagingGraph graph, Dictionary<string, IStagingVertex> vertexById, IReadOnlyList<ArchSubsystemEdge> edges)
    {
        foreach (var edge in edges)
        {
            if (!TryResolveEndpoints(vertexById, edge.SourceId, edge.TargetId, out var src, out var tgt)) continue;
            graph.AddEdge(CreateLevel0Edge(src, tgt, edge));
        }
    }

    private static StagingEdge CreateLevel0Edge(IStagingVertex src, IStagingVertex tgt, ArchSubsystemEdge edge,
        string? memberSourceTitle = null, string? memberTargetTitle = null)
    {
        string contracts = edge.ReferencedContracts is { Count: > 0 }
            ? string.Join(", ", edge.ReferencedContracts.Take(5))
            : string.Empty;
        string reason = string.IsNullOrEmpty(contracts)
            ? $"{edge.ReferenceCount} refs"
            : $"{edge.ReferenceCount} refs: {contracts}";

        return new StagingEdge(src, tgt, NormalEdgeColorHex)
        {
            Kind = StagingEdgeKind.Dependency,
            Reason = reason,
            Weight = edge.ReferenceCount,
            MemberSourceTitle = memberSourceTitle,
            MemberTargetTitle = memberTargetTitle,
            ReferenceNames = edge.ReferencedContracts ?? (IReadOnlyList<string>)Array.Empty<string>(),
            ConditionLabel = edge.ReferenceCount > 0 ? $"{edge.ReferenceCount} refs" : string.Empty,
            ArchEdgeId = ArchEdgeIds.Dependency(edge.SourceId, edge.TargetId)
        };
    }

    private static void AddLevel0Divergences(StagingGraph graph, Dictionary<string, IStagingVertex> vertexById, IReadOnlyList<ArchDivergenceEdge> divergences)
    {
        foreach (var div in divergences)
        {
            if (!TryResolveEndpoints(vertexById, div.SourceNodeId, div.TargetNodeId, out var src, out var tgt)) continue;
            graph.AddEdge(new StagingEdge(src, tgt, div.IsForbidden ? ForbiddenColorHex : DivergenceColorHex)
            {
                Kind = StagingEdgeKind.Divergence,
                Reason = div.Reason,
                IsForbidden = div.IsForbidden,
                ArchEdgeId = ArchEdgeIds.Divergence(div)
            });
        }
    }

    private static ArchGroupVertex CreateGroupVertex(
        ArchSubsystemGroup group,
        WorkspaceArchitectureRecord architecture,
        ArchEvaluationReport report,
        ArchCanvasFilterResult filter,
        IReadOnlyDictionary<string, ArchLiveContextOverlay> overlays,
        string? focusedNodeId,
        ArchCardActionCallbacks actions)
    {
        var badges = ArchSubsystemGrouping.AggregateBadges(group, report, overlays, filter, ArchRoomPins.Expand(architecture, architecture.SelectedNodeIds).ToList());
        var titleById = architecture.Subsystems.ToDictionary(s => s.Id, s => s.Title, StringComparer.OrdinalIgnoreCase);
        bool hasScope = filter.CoverageByNodeId.Values.Any(c => c.CoverageKind != ArchScopeCoverageKind.NoActiveScope);
        string groupId = group.Id;
        int broken = 0, drifted = 0, edited = 0, unsaved = 0, uncommitted = 0;
        foreach (var memberId in group.MemberIds)
        {
            if (!report.SubsystemResults.TryGetValue(memberId, out var memberSt)) continue;
            broken += memberSt.BrokenStepCount;
            drifted += memberSt.DriftedStepCount;
            edited += memberSt.EditedStepCount;
            unsaved += memberSt.UnsavedStepCount;
            uncommitted += memberSt.UncommittedStepCount;
        }
        var groupBadge = PickStatusBadge(
            broken, drifted, edited, badges.UnmappedFileCount, badges.StagedChangeCount, badges.PlannedTaskNumbers, badges.IsBlastRadius, splitScope: false,
            unsaved: unsaved, uncommitted: uncommitted);

        var card = new ArchGroupVertex
        {
            NodeId = groupId,
            Title = group.Title,
            Summary = group.Summary,
            MemberCount = group.MemberIds.Count,
            MemberTitles = group.MemberIds.Select(m => titleById.TryGetValue(m, out var t) ? t : m).ToList(),
            IsUserEdited = group.IsUserEdited,
            Source = group.Source,
            Staleness = badges.Staleness,
            StalenessPillText = badges.StalenessText,
            ScopeBadgeText = hasScope && badges.InScopeMemberCount > 0
                ? $"{SymbolGlyphs.Scope} {badges.InScopeMemberCount}/{group.MemberIds.Count} in scope"
                : null,
            StagedBadgeText = badges.StagedBadgeText,
            PlannedBadgeText = badges.PlannedBadgeText,
            IsBlastRadius = badges.IsBlastRadius,
            IsActiveFile = badges.IsActiveFile,
            IsScopePinned = badges.AllMembersPinned,
            IsFocused = string.Equals(focusedNodeId, groupId, StringComparison.OrdinalIgnoreCase),
            CardOpacity = badges.CardOpacity,
            SavedX = group.SavedX,
            SavedY = group.SavedY,
            CardMetaText = Plural(group.MemberIds.Count, "project"),
            StatusBadgeText = groupBadge.Text,
            StatusBadgeKind = groupBadge.Kind,
            OpenCommand = new RelayCommand(() => actions.OpenGroup?.Invoke(groupId)),
            TogglePinScopeCommand = new RelayCommand(() => actions.TogglePinGroup?.Invoke(groupId)),
            UngroupCommand = new RelayCommand(() => actions.Ungroup?.Invoke(groupId)),
            JumpToStagingCommand = new RelayCommand(() => actions.JumpToStaging(groupId))
        };
        card.MetadataEdited = (title, summary) => actions.RenameGroup?.Invoke(groupId, title, summary);
        return card;
    }
}
