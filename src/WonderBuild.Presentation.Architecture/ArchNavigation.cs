using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using WonderBuild.Architecture;
using WonderBuild.Architecture.Level0;
using WonderBuild.Architecture.Anchors;
using WonderBuild.Architecture.Level1;
using WonderBuild.Core.Ipc;
using WonderBuild.Presentation.Architecture.Graph;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.Common;
using WonderBuild.Presentation.Staging.ViewModels.Graph;

namespace WonderBuild.Presentation.Architecture;

/// <summary>
/// Where the Architecture tab is and what is selected: the view level with its active subsystem or group, the
/// breadcrumb, going up and opening nodes, the focused and selected node and the cards the last projection drew, and
/// locating anchors in the editor.
/// </summary>
internal sealed class ArchNavigation : IArchViewNavigator
{
    private readonly IArchTabView _view;
    private readonly ArchRecordStore _store;
    private readonly ArchExactCheckCoordinator _exact;
    private readonly ArchEditActions _edit;
    private readonly IEditorPeripheral _peripheral;
    private readonly Dictionary<string, IArchPositionedVertex> _shownVertices = new(StringComparer.OrdinalIgnoreCase);

    private readonly IHostDockingService? _hostDocking;

    public ArchNavigation(
        IArchTabView view, ArchRecordStore store, ArchExactCheckCoordinator exact, ArchEditActions edit, IEditorPeripheral peripheral,
        IHostDockingService? hostDocking = null)
    {
        _hostDocking = hostDocking;
        _view = view;
        _store = store;
        _exact = exact;
        _edit = edit;
        _peripheral = peripheral;
    }

    /// <summary>The node the next projection centers on (navigated to).</summary>
    public string? FocusedNodeId { get; set; }

    public string? SelectedNodeId { get; private set; }

    /// <summary>The selected edge (<see cref="ArchEdgeIds"/>); a node and an edge are never selected together.</summary>
    public string? SelectedEdgeId { get; private set; }

    /// <summary>The card under the mouse, from the shells; a busy card's hidden links show while it is hovered.</summary>
    public string? HoveredNodeId { get; private set; }

    public void HoverNode(string? nodeId)
    {
        if (string.IsNullOrWhiteSpace(nodeId)) nodeId = null;
        if (string.Equals(HoveredNodeId, nodeId, StringComparison.OrdinalIgnoreCase)) return;
        HoveredNodeId = nodeId;
        // Only collapsible links react to hover: redraw edges only when the view has any.
        if (_view.ArchitectureGraph?.Edges.OfType<StagingEdge>().Any(e => e.IsCollapsible) != true) return;
        ApplyDivergenceVisibility();
        _view.Notify(nameof(ArchTabViewModel.HoveredNodeId));
    }

    /// <summary>The cards the last projection drew, by node id.</summary>
    public IReadOnlyDictionary<string, IArchPositionedVertex> ShownVertices => _shownVertices;

    public ArchSubsystemNode? ResolveActiveSubsystem() =>
        _store.Current == null ? null : ArchRecordQueries.FindSubsystem(_store.Current, _view.ActiveSubsystemId);

    /// <summary>The most entries a crumb's sibling menu lists.</summary>
    public const int MaxCrumbSiblings = 40;

    /// <summary>The most entries the root crumb's menu lists (every group and project of the workspace).</summary>
    public const int MaxRootEntries = 120;

    /// <summary>
    /// How deep the view shown is, for the zoom between two views (<see cref="ArchViewTransitions"/>): the breadcrumb's
    /// length, except a step's Files view, whose breadcrumb leaves out the rooms: it is one deeper than the step's room
    /// (or flow), so opening it from any room zooms in and leaving it to the room zooms out.
    /// </summary>
    public int ViewDepth()
    {
        int depth = BuildBreadcrumb().Count;
        if (_view.ViewLevel != ArchViewLevel.StructuralFiles || FocusStepId == null || _store.Current is not { } arch ||
            ArchRecordQueries.FindStep(arch, FocusStepId) is not { } focus || focus.Parent.Level1Graph is not { } graph)
        {
            return depth;
        }
        // The room's crumbs (the lobby, then each room down to the step's), or the one flow crumb of a map of named flows.
        if (ArchRoomTree.From(graph) is { } tree) return depth + tree.PathTo(tree.RoomOfStep(focus.Step.Id)?.FlowId).Count;
        return graph.SafeFlows.Count > 0 ? depth + 1 : depth;
    }

    /// <summary>
    /// <c>MyApp › Core › CoreKernel</c> (the root is the workspace folder's name); every crumb but the current one
    /// navigates. The root's menu lists every group and project (a project opens its flow); every other crumb's lists
    /// its siblings (<see cref="ArchBreadcrumbItem.Siblings"/>). In a map of rooms the lobby crumb lists every room (nested
    /// ones indented) and the Flows overview; any other room crumb lists the rooms inside it, or has no menu.
    /// </summary>
    public IReadOnlyList<ArchBreadcrumbItem> BuildBreadcrumb()
    {
        var items = new List<ArchBreadcrumbItem>();
        bool atRoot = _view.ViewLevel == ArchViewLevel.Level0;
        var arch = _store.Current;
        items.Add(new ArchBreadcrumbItem(WorkspaceName(arch), atRoot ? null : _view.NavigateToLevel0Command, atRoot,
            arch == null ? null : RootEntries(arch, atRoot ? null : _view.ActiveSubsystemId), "Open a project's flow, or a group"));
        if (arch == null || atRoot) return items;

        if (_view.ViewLevel == ArchViewLevel.Group)
        {
            var shown = ArchSubsystemGrouping.FindGroup(arch, _view.ActiveGroupId);
            items.Add(new ArchBreadcrumbItem(shown?.Title ?? "Group", null, true, TopLevelSiblings(arch, shown?.Id)));
            return items;
        }

        var sub = ResolveActiveSubsystem();
        var group = ArchRecordQueries.GroupIdOf(arch, sub?.Id) is { } groupId ? ArchSubsystemGrouping.FindGroup(arch, groupId) : null;
        if (group != null)
        {
            string id = group.Id;
            items.Add(new ArchBreadcrumbItem(group.Title, new RelayCommand(() => OpenGroup(id)), false, TopLevelSiblings(arch, id)));
        }

        // A project in a group lists the group's other projects; a top-level one lists none: the workspace crumb's ▾
        // already lists every project, and a second copy of that list one crumb on reads as a list of something else.
        var projectSiblings = group != null ? GroupSiblings(arch, group, sub?.Id) : null;
        if (_view.ViewLevel == ArchViewLevel.StructuralFiles && FocusStepId != null && sub?.Level1Graph != null &&
            ArchRecordQueries.FindStep(arch, FocusStepId) is { } focus)
        {
            string subId = sub.Id;
            items.Add(new ArchBreadcrumbItem(sub.Title, new RelayCommand(() => ZoomInSubsystem(subId)), false, projectSiblings));
            items.Add(new ArchBreadcrumbItem(focus.Step.Title, null, true, StepSiblings(sub, focus.Step.Id)));
            return items;
        }
        if (_view.ViewLevel == ArchViewLevel.Level1 && sub?.Level1Graph is { } flowGraph && ArchRoomTree.From(flowGraph) is { } tree)
        {
            // A map seen as rooms: the project crumb goes to the lobby, then the rooms down to the one shown.
            var active = ActiveFlowOf(sub);
            bool overview = IsFlowsOverview(sub);
            var room = tree.Find(active?.Id);
            items.Add(new ArchBreadcrumbItem(sub.Title, room?.IsMain == true ? null : new RelayCommand(() => ShowFlow(tree.Main.FlowId)), false, projectSiblings));
            if (room == null)
            {
                items.Add(new ArchBreadcrumbItem(overview ? FlowsOverviewLabel : AllFlowsLabel, null, true,
                    FlowSiblings(flowGraph, overview ? FlowsOverviewId : null)));
                return items;
            }
            foreach (var step in tree.PathTo(room.FlowId))
            {
                bool current = string.Equals(step.FlowId, room.FlowId, StringComparison.OrdinalIgnoreCase);
                string id = step.FlowId;
                // The lobby's menu is the map of rooms: every room, nested ones indented, then Flows overview and All
                // flows. Any other room's menu lists only the rooms inside it (none: no menu); its siblings are one crumb up.
                var menu = step.IsMain ? FlowSiblings(flowGraph, step.FlowId) : InnerRooms(tree, step);
                items.Add(new ArchBreadcrumbItem(step.Title, current ? null : new RelayCommand(() => ShowFlow(id)), current,
                    menu.Count > 0 ? menu : null, step.IsMain ? "Go to any room of this project" : "Go into a room inside this one"));
            }
            return items;
        }
        if (_view.ViewLevel == ArchViewLevel.Level1 && sub?.Level1Graph is { } oneFlow && oneFlow.SafeFlows.Count > 0)
        {
            // Flows named but only one with steps: the project crumb shows all, the flow crumb picks one.
            var active = ActiveFlowOf(sub);
            items.Add(new ArchBreadcrumbItem(sub.Title, active == null ? null : new RelayCommand(() => ShowFlow(null)), false, projectSiblings));
            items.Add(new ArchBreadcrumbItem(active?.Title ?? AllFlowsLabel, null, true, FlowSiblings(oneFlow, active?.Id)));
            return items;
        }
        items.Add(new ArchBreadcrumbItem(sub?.Title ?? _view.ActiveSubsystemId ?? "Project", null, true, projectSiblings));
        return items;
    }

    public const string AllFlowsLabel = "All flows";

    /// <summary>The <see cref="ActiveFlowId"/> of the Flows overview (one card per flow of a big graph).</summary>
    public const string FlowsOverviewId = "flows:overview";
    public const string FlowsOverviewLabel = "Flows overview";

    /// <summary>
    /// The verb for a card that leads to another card on the same map (a jump): selects and scrolls to it. Go to is
    /// for one that opens another map (a ghost's room, a linked project).
    /// </summary>
    public const string ShowLabel = "Show";

    /// <summary>True when <paramref name="sub"/>'s flow shows as its Flows overview (a map of two or more rooms has one).</summary>
    public bool IsFlowsOverview(ArchSubsystemNode? sub) =>
        string.Equals(ActiveFlowId, FlowsOverviewId, StringComparison.Ordinal) && ArchRoomTree.From(sub?.Level1Graph) != null;

    /// <summary>
    /// True when <paramref name="sub"/> shows All flows of a big multi-flow graph: the edges between flows and the
    /// condition labels wait for a selected step there.
    /// </summary>
    private bool DeclutterAllFlows(ArchSubsystemNode? sub) =>
        _view.ViewLevel == ArchViewLevel.Level1 && ActiveFlowOf(sub) == null && !IsFlowsOverview(sub) &&
        ArchFlowDeclutter.IsActive(sub?.Level1Graph);

    /// <summary>
    /// The flow Level 1 is narrowed to (<see cref="ArchLevel1Graph.Flows"/>), or null for all. Kept while the same
    /// subsystem stays open; cleared when another opens.
    /// </summary>
    public string? ActiveFlowId { get; private set; }

    /// <summary>The active flow when <paramref name="sub"/>'s graph still has it; null shows all flows.</summary>
    public ArchLevel1Flow? ActiveFlowOf(ArchSubsystemNode? sub) =>
        ActiveFlowId == null || sub?.Level1Graph == null
            ? null
            : sub.Level1Graph.SafeFlows.FirstOrDefault(f => string.Equals(f.Id, ActiveFlowId, StringComparison.OrdinalIgnoreCase));

    /// <summary>Narrows the open flow to <paramref name="flowId"/> (null: all flows).</summary>
    public void ShowFlow(string? flowId)
    {
        if (!_view.IsArchitectureDagEnabled) return;
        ActiveFlowId = flowId;
        _view.RequestReproject();
    }

    /// <summary>Goes into a room (a door, a back link, a flow card) with <paramref name="stepId"/> selected when it is drawn.</summary>
    public void OpenRoom(string flowId, string? stepId, bool blink = false)
    {
        if (!_view.IsArchitectureDagEnabled) return;
        // Go to from a ghost step: the room opens on its whole flow, so the step is brought into view and blinked, as a
        // jump from the Staging Area is. Set first: showing the room may project at once.
        if (blink && stepId != null) _locateOnProjection = stepId;
        ShowFlow(flowId);
        if (stepId != null) SetSelection(stepId);
    }

    /// <summary>
    /// The rooms inside <paramref name="room"/>: those behind its doors, and theirs in turn, indented below the first
    /// level, in tree order. Empty for a room with no door to another.
    /// </summary>
    private IReadOnlyList<ArchActionItem> InnerRooms(ArchRoomTree tree, ArchRoom room)
    {
        var parentOf = tree.Rooms.ToDictionary(r => r.FlowId, r => r.ParentFlowId, StringComparer.OrdinalIgnoreCase);
        bool Inside(ArchRoom candidate)
        {
            for (string? parent = candidate.ParentFlowId; parent != null; parent = parentOf.GetValueOrDefault(parent))
            {
                if (string.Equals(parent, room.FlowId, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        return tree.Rooms.Where(Inside).Select(r =>
        {
            string id = r.FlowId;
            string indent = new(' ', Math.Max(0, r.Depth - room.Depth - 1) * 2);
            return new ArchActionItem($"{indent}{r.Title} · {ArchGraphProjector.Plural(r.StepCount, "step")}",
                new RelayCommand(() => ShowFlow(id)), $"Go into the {r.Title} room");
        }).Take(MaxCrumbSiblings).ToList();
    }

    /// <summary>The rooms (indented by depth, lobby first), then Flows overview and All flows; the current entry left out.</summary>
    private IReadOnlyList<ArchActionItem> FlowSiblings(ArchLevel1Graph graph, string? currentFlowId)
    {
        var items = new List<ArchActionItem>();
        if (ArchRoomTree.From(graph) is { } tree)
        {
            foreach (var room in tree.Rooms.Where(r => !string.Equals(r.FlowId, currentFlowId, StringComparison.OrdinalIgnoreCase)))
            {
                string id = room.FlowId;
                string indent = new(' ', Math.Max(0, room.Depth) * 2);
                string label = room.IsMain ? $"{room.Title} (lobby)" : room.Title;
                items.Add(new ArchActionItem($"{indent}{label} · {ArchGraphProjector.Plural(room.StepCount, "step")}", new RelayCommand(() => ShowFlow(id)),
                    room.IsMain ? "The lobby: the main flow, with doors to the other rooms" : $"Go into the {room.Title} room"));
            }
            if (!string.Equals(currentFlowId, FlowsOverviewId, StringComparison.Ordinal))
            {
                items.Add(new ArchActionItem(FlowsOverviewLabel, new RelayCommand(() => ShowFlow(FlowsOverviewId)), "The floor plan: one card per room and the hand-overs between them"));
            }
            if (currentFlowId != null)
            {
                items.Add(new ArchActionItem(AllFlowsLabel, new RelayCommand(() => ShowFlow(null)), "Show every step of this project at once"));
            }
            return items.Take(MaxCrumbSiblings).ToList();
        }

        if (currentFlowId != null)
        {
            items.Add(new ArchActionItem(AllFlowsLabel, new RelayCommand(() => ShowFlow(null)), "Show every flow of this project"));
        }
        foreach (var flow in graph.SafeFlows.Where(f => !string.Equals(f.Id, currentFlowId, StringComparison.OrdinalIgnoreCase)))
        {
            string id = flow.Id;
            int steps = graph.Steps.Count(s => string.Equals(s.FlowId, id, StringComparison.OrdinalIgnoreCase));
            items.Add(new ArchActionItem($"{flow.Title} · {ArchGraphProjector.Plural(steps, "step")}", new RelayCommand(() => ShowFlow(id)),
                $"Show only the {flow.Title} flow"));
        }
        return items.Take(MaxCrumbSiblings).ToList();
    }

    /// <summary>The workspace folder's name ("MyApp"); "Workspace" before the editor said which folder it is.</summary>
    private static string WorkspaceName(WorkspaceArchitectureRecord? arch)
    {
        string root = (arch?.WorkspaceRoot ?? string.Empty).Replace('\\', '/').TrimEnd('/');
        string leaf = root.Length == 0 ? string.Empty : root[(root.LastIndexOf('/') + 1)..];
        return leaf.Length == 0 || leaf.EndsWith(':') ? "Workspace" : leaf;
    }

    /// <summary>The cards Level 0 shows: groups (they open) and the projects in no group (they open their flow or files).</summary>
    private IReadOnlyList<ArchActionItem> TopLevelSiblings(WorkspaceArchitectureRecord arch, string? currentId)
    {
        var groups = ArchSubsystemGrouping.EffectiveGroups(arch);
        var grouped = ArchSubsystemGrouping.GroupOfMember(groups);
        var items = groups
            .Where(g => !string.Equals(g.Id, currentId, StringComparison.OrdinalIgnoreCase))
            .OrderBy(g => g.Title, StringComparer.OrdinalIgnoreCase)
            .Select(g =>
            {
                string id = g.Id;
                return new ArchActionItem($"{g.Title} · {ArchGraphProjector.Plural(g.MemberIds.Count, "project")}",
                    new RelayCommand(() => OpenGroup(id)), $"Open the {g.Title} group");
            })
            .Concat(arch.Subsystems
                .Where(s => !grouped.ContainsKey(s.Id) && !string.Equals(s.Id, currentId, StringComparison.OrdinalIgnoreCase))
                .OrderBy(s => s.Title, StringComparer.OrdinalIgnoreCase)
                .Select(ProjectItem));
        return items.Take(MaxCrumbSiblings).ToList();
    }

    /// <summary>
    /// The root crumb's menu: each group (opens it) followed by its projects, indented, then the projects in no group;
    /// a project opens its flow (its files when none is mapped). The project shown is left out.
    /// </summary>
    private IReadOnlyList<ArchActionItem> RootEntries(WorkspaceArchitectureRecord arch, string? currentId)
    {
        var groups = ArchSubsystemGrouping.EffectiveGroups(arch);
        var grouped = ArchSubsystemGrouping.GroupOfMember(groups);
        var items = new List<ArchActionItem>();
        foreach (var group in groups.OrderBy(g => g.Title, StringComparer.OrdinalIgnoreCase))
        {
            string groupId = group.Id;
            items.Add(new ArchActionItem($"{group.Title} · {ArchGraphProjector.Plural(group.MemberIds.Count, "project")}",
                new RelayCommand(() => OpenGroup(groupId)), $"Open the {group.Title} group"));
            var members = new HashSet<string>(group.MemberIds, StringComparer.OrdinalIgnoreCase);
            items.AddRange(arch.Subsystems
                .Where(s => members.Contains(s.Id) && !string.Equals(s.Id, currentId, StringComparison.OrdinalIgnoreCase))
                .OrderBy(s => s.Title, StringComparer.OrdinalIgnoreCase)
                .Select(s => RootProjectItem(s, "  ")));
        }
        items.AddRange(arch.Subsystems
            .Where(s => !grouped.ContainsKey(s.Id) && !string.Equals(s.Id, currentId, StringComparison.OrdinalIgnoreCase))
            .OrderBy(s => s.Title, StringComparer.OrdinalIgnoreCase)
            .Select(s => RootProjectItem(s, string.Empty)));
        return items.Take(MaxRootEntries).ToList();
    }

    /// <summary>"Core · 14 steps", "Tools · not mapped".</summary>
    private ArchActionItem RootProjectItem(ArchSubsystemNode s, string indent)
    {
        var item = ProjectItem(s);
        string detail = s.Level1Graph is { } graph ? ArchGraphProjector.Plural(graph.Steps.Count, "step") : "not mapped";
        return item with { Label = $"{indent}{s.Title} · {detail}" };
    }

    /// <summary>The group's other projects.</summary>
    private IReadOnlyList<ArchActionItem> GroupSiblings(WorkspaceArchitectureRecord arch, ArchSubsystemGroup group, string? currentId)
    {
        var members = new HashSet<string>(group.MemberIds, StringComparer.OrdinalIgnoreCase);
        return arch.Subsystems
            .Where(s => members.Contains(s.Id) && !string.Equals(s.Id, currentId, StringComparison.OrdinalIgnoreCase))
            .OrderBy(s => s.Title, StringComparer.OrdinalIgnoreCase)
            .Select(ProjectItem)
            .Take(MaxCrumbSiblings)
            .ToList();
    }

    /// <summary>The flow's other steps (each opens its files, as the step crumb does).</summary>
    private IReadOnlyList<ArchActionItem> StepSiblings(ArchSubsystemNode sub, string currentStepId) =>
        (sub.Level1Graph?.Steps ?? Array.Empty<ArchStepNode>())
            .Where(st => !string.Equals(st.Id, currentStepId, StringComparison.OrdinalIgnoreCase))
            .Select(st =>
            {
                string id = st.Id;
                return new ArchActionItem(st.Title, new RelayCommand(() => OpenStepFiles(id)), $"Show the code of {st.Title}");
            })
            .Take(MaxCrumbSiblings)
            .ToList();

    private ArchActionItem ProjectItem(ArchSubsystemNode s)
    {
        string id = s.Id;
        return new ArchActionItem(s.Title, new RelayCommand(() => ZoomInSubsystem(id)),
            s.Level1Graph != null ? $"Open the flow of {s.Title}" : $"Open the files of {s.Title} (no flow mapped yet)");
    }

    // ================================================================== Levels

    public void NavigateToLevel0()
    {
        ShowLevel0();
        _view.RequestReproject();
    }

    /// <summary>
    /// Another workspace's map was committed: back to its Level 0, with no redraw (the refresh that loaded it redraws).
    /// A jump still waiting for its cards named the previous workspace's node, so it is dropped too.
    /// </summary>
    public void ResetForAnotherWorkspace()
    {
        _locateOnProjection = null;
        // A card of the new map can share the old selection's id; it was not picked there, so nothing stays selected.
        SelectedNodeId = null;
        SelectedEdgeId = null;
        _view.Notify(nameof(ArchTabViewModel.SelectedNodeId));
        _view.Notify(nameof(ArchTabViewModel.SelectedEdgeId));
        ShowLevel0();
    }

    /// <inheritdoc/>
    public void ShowWorkspace() => ShowLevel0();

    /// <inheritdoc/>
    public void EnterFlow(string subsystemId)
    {
        if (_store.Current is not { } arch || ArchRecordQueries.FindSubsystem(arch, subsystemId) is not { } sub) return;
        FocusStepId = null;
        ResetFlowOnEnter(sub);
        _view.ActiveGroupId = null;
        _view.ActiveSubsystemId = sub.Id;
        _view.ViewLevel = ArchViewLevel.Level1;
    }

    private void ShowLevel0()
    {
        _exact.Cancel();
        _edit.ClearPick();
        FocusStepId = null;
        ActiveFlowId = null;
        _view.ActiveSubsystemId = null;
        _view.ActiveGroupId = null;
        _view.ViewLevel = ArchViewLevel.Level0;
    }

    public void ZoomInSubsystem(string subsystemId)
    {
        var architecture = _store.Current;
        if (architecture == null) return;
        var sub = architecture.Subsystems.FirstOrDefault(s => string.Equals(s.Id, subsystemId, StringComparison.OrdinalIgnoreCase));
        if (sub == null) return;

        FocusStepId = null;
        ResetFlowOnEnter(sub);
        _view.ActiveSubsystemId = sub.Id;
        if (sub.Level1Graph != null)
        {
            _view.ViewLevel = ArchViewLevel.Level1;
            _view.RequestReproject();
            _exact.Start(sub.Id);
        }
        else
        {
            _view.ViewLevel = ArchViewLevel.StructuralFiles;
            _view.RequestReproject();
        }
    }

    /// <summary>
    /// Entering another subsystem (by any view) drops the previous one's flow: a map of two or more flows opens on its
    /// lobby (<see cref="ArchRoomTree.Main"/>), any other on its one flow. Entering by Files and toggling to Flow then
    /// lands there too.
    /// </summary>
    private void ResetFlowOnEnter(ArchSubsystemNode? sub)
    {
        if (sub == null || string.Equals(_view.ActiveSubsystemId, sub.Id, StringComparison.OrdinalIgnoreCase)) return;
        ActiveFlowId = ArchRoomTree.From(sub.Level1Graph)?.Main.FlowId;
    }

    public void OpenStructuralView(string subsystemId)
    {
        _exact.Cancel();
        FocusStepId = null;
        ResetFlowOnEnter(_store.Current is { } arch ? ArchRecordQueries.FindSubsystem(arch, subsystemId) : null);
        _view.ActiveSubsystemId = subsystemId;
        _view.ViewLevel = ArchViewLevel.StructuralFiles;
        _view.RequestReproject();
    }

    /// <summary>The step the Files view is focused on (Level 2): its files bright, their 1-hop neighbours dimmed.</summary>
    public string? FocusStepId { get; private set; }

    /// <summary>Level 2: the Files view of a step's subsystem, narrowed to the step's files and their neighbours.</summary>
    public void OpenStepFiles(string stepId)
    {
        if (!_view.IsArchitectureDagEnabled || _store.Current is not { } arch || ArchRecordQueries.FindStep(arch, stepId) is not { } found) return;
        _exact.Cancel();
        ResetFlowOnEnter(found.Parent);
        _view.ActiveSubsystemId = found.Parent.Id;
        _view.ViewLevel = ArchViewLevel.StructuralFiles;
        FocusStepId = found.Step.Id;
        _view.RequestReproject();
    }

    /// <summary>Opens a Level 0 group: its members as subsystem cards plus portals for the edges that leave it.</summary>
    public void OpenGroup(string groupId)
    {
        if (!_view.IsArchitectureDagEnabled || ArchSubsystemGrouping.FindGroup(_store.Current, groupId) is not { } group) return;
        _exact.Cancel();
        FocusStepId = null;
        _view.ActiveSubsystemId = null;
        _view.ActiveGroupId = group.Id;
        _view.ViewLevel = ArchViewLevel.Group;
        _view.RequestReproject();
    }

    /// <summary>Shows <paramref name="subsystemId"/>'s flow (Level 1); an unmapped flow shows the Map flow empty state.</summary>
    public void OpenFlow(string subsystemId)
    {
        var architecture = _store.Current;
        if (!_view.IsArchitectureDagEnabled || architecture == null || ArchRecordQueries.FindSubsystem(architecture, subsystemId) is not { } sub) return;
        _exact.Cancel();
        ResetFlowOnEnter(sub);
        _view.ActiveSubsystemId = sub.Id;
        _view.ViewLevel = ArchViewLevel.Level1;
        _view.RequestReproject();
        if (sub.Level1Graph != null) _exact.Start(sub.Id);
    }

    // A jump from another tab (a staging card's ▣ chip): the next projection asks the canvas to bring this card into view.
    private string? _locateOnProjection;

    public void NavigateToNode(string nodeId, string? subsystemId, bool activateTab)
    {
        if (!_view.IsArchitectureDagEnabled) return;
        if (activateTab) _locateOnProjection = nodeId;
        FocusedNodeId = nodeId;
        // The node navigated to is also selected (inspector), once the projection shows it.
        SelectedNodeId = nodeId;

        var architecture = _store.Current;
        if (architecture != null)
        {
            var sub = architecture.Subsystems.FirstOrDefault(s =>
                string.Equals(s.Id, subsystemId ?? nodeId, StringComparison.OrdinalIgnoreCase))
                ?? (subsystemId == null ? ArchRecordQueries.FindStep(architecture, nodeId)?.Parent : null);
            if (sub != null && !string.Equals(nodeId, sub.Id, StringComparison.OrdinalIgnoreCase) && sub.Level1Graph != null)
            {
                // A step outside the flow shown: show its own flow (a step in no flow shows in every flow).
                var stepFlow = sub.Level1Graph.Steps.FirstOrDefault(s => string.Equals(s.Id, nodeId, StringComparison.OrdinalIgnoreCase))?.FlowId;
                if (ArchRoomTree.From(sub.Level1Graph) is { } tree && tree.RoomOfStep(nodeId) is { } stepRoom)
                {
                    // A map seen as rooms: the step's room (steps in no flow are the lobby's), unless All flows shows it already.
                    bool allFlows = ActiveFlowId == null && string.Equals(_view.ActiveSubsystemId, sub.Id, StringComparison.OrdinalIgnoreCase);
                    if (!allFlows) ActiveFlowId = stepRoom.FlowId;
                }
                else
                {
                    if (!string.Equals(_view.ActiveSubsystemId, sub.Id, StringComparison.OrdinalIgnoreCase)) ActiveFlowId = null;
                    if (ActiveFlowId != null && stepFlow != null && !string.Equals(stepFlow, ActiveFlowId, StringComparison.OrdinalIgnoreCase)) ActiveFlowId = stepFlow;
                    // The Flows overview draws no step: go to the step's flow (all flows for a step in none).
                    if (string.Equals(ActiveFlowId, FlowsOverviewId, StringComparison.Ordinal)) ActiveFlowId = stepFlow;
                }
                _view.ActiveSubsystemId = sub.Id;
                _view.ViewLevel = ArchViewLevel.Level1;
                _view.RequestReproject();
                _exact.Start(sub.Id);
            }
            else if (ArchSubsystemGrouping.FindGroup(architecture, nodeId) is { } group)
            {
                _view.ActiveSubsystemId = null;
                _view.ActiveGroupId = group.Id;
                _view.ViewLevel = ArchViewLevel.Group;
                _view.RequestReproject();
            }
            else if (sub != null && ArchSubsystemGrouping.GroupOfMember(ArchSubsystemGrouping.EffectiveGroups(architecture))
                         .TryGetValue(sub.Id, out var groupId))
            {
                // A grouped subsystem is drawn inside its group: open the group with the card focused.
                _view.ActiveSubsystemId = null;
                _view.ActiveGroupId = groupId;
                _view.ViewLevel = ArchViewLevel.Group;
                _view.RequestReproject();
            }
            else
            {
                _view.ActiveSubsystemId = null;
                _view.ActiveGroupId = null;
                _view.ViewLevel = ArchViewLevel.Level0;
                _view.RequestReproject();
            }
        }

        if (activateTab)
        {
            _view.RaiseActivationRequested();
        }
    }

    public void GoUp()
    {
        if (!_view.IsArchitectureDagEnabled) return;
        switch (_view.ViewLevel)
        {
            case ArchViewLevel.Group:
            {
                string? from = _view.ActiveGroupId;
                NavigateToLevel0();
                SetSelection(from);
                break;
            }
            case ArchViewLevel.StructuralFiles when FocusStepId != null && _view.ActiveSubsystemId is { } flowId:
            {
                // Level 2 → back to the flow, with the step selected: in a map seen as rooms, the step's own room (a
                // sibling step picked at Level 2 may be in another room than the one Level 2 was opened from).
                string step = FocusStepId;
                ZoomInSubsystem(flowId);
                if (RoomTreeOf(flowId) is { } stepTree && stepTree.RoomOfStep(step) is { } stepRoom && ActiveFlowId != null &&
                    !string.Equals(ActiveFlowId, stepRoom.FlowId, StringComparison.OrdinalIgnoreCase))
                {
                    ActiveFlowId = stepRoom.FlowId;
                    _view.RequestReproject();
                }
                SetSelection(step);
                break;
            }
            case ArchViewLevel.Level1 when RoomTreeOf(_view.ActiveSubsystemId) is { } tree && tree.Find(ActiveFlowId) is not { IsMain: true }:
            {
                // A room → its parent room (its door step selected) → the lobby → Level 0. The Flows overview and All
                // flows go to the lobby too.
                var room = tree.Find(ActiveFlowId);
                if (room?.ParentFlowId is { } parentFlow) OpenRoom(parentFlow, room.ParentStepId);
                else ShowFlow(tree.Main.FlowId);
                break;
            }
            case ArchViewLevel.Level1:
            case ArchViewLevel.StructuralFiles:
            {
                string? from = _view.ActiveSubsystemId;
                string? groupId = ArchRecordQueries.GroupIdOf(_store.Current, from);
                if (groupId != null) OpenGroup(groupId);
                else NavigateToLevel0();
                SetSelection(from);
                break;
            }
        }
    }

    private ArchRoomTree? RoomTreeOf(string? subsystemId) =>
        ArchRoomTree.From(_store.Current is { } architecture ? ArchRecordQueries.FindSubsystem(architecture, subsystemId)?.Level1Graph : null);

    /// <summary>
    /// Double-click: a group opens; a subsystem opens its flow when mapped, else its files; a step is selected and its
    /// first anchor located in the editor; a link (portal) goes where it points; a file opens in the editor. Ignored
    /// while a pick is pending (the click that selects the target completes it).
    /// </summary>
    public void OpenNode(string nodeId)
    {
        var architecture = _store.Current;
        if (!_view.IsLive || architecture == null || string.IsNullOrWhiteSpace(nodeId) || _edit.IsPickMode) return;

        _shownVertices.TryGetValue(nodeId, out var shown);
        switch (shown)
        {
            case ArchPortalVertex portal:
                portal.NavigateCommand?.Execute(null);
                return;
            case ArchStructuralFileVertex file:
                SetSelection(file.NodeId);
                file.LocateFileCommand?.Execute(null);
                return;
            case ArchGhostVertex ghost:
                SetSelection(ghost.NodeId);
                return;
            case ArchFlowCardVertex flowCard:
                ShowFlow(flowCard.FlowId);
                return;
            case ArchRoomLinkVertex roomLink:
                roomLink.OpenCommand?.Execute(null);
                return;
            // A step expanded into a room: double-click goes in, as on a room card.
            case ArchStepVertex { OpenRoomCommand: { } openRoom }:
                openRoom.Execute(null);
                return;
        }

        if (ArchSubsystemGrouping.FindGroup(architecture, nodeId) is { } group)
        {
            OpenGroup(group.Id);
            return;
        }

        if (ArchRecordQueries.FindSubsystem(architecture, nodeId) is { } sub)
        {
            if (sub.Level1Graph != null) ZoomInSubsystem(sub.Id);
            else OpenStructuralView(sub.Id);
            return;
        }

        if (ArchRecordQueries.FindStep(architecture, nodeId) is { } found)
        {
            // Double-click a step zooms in (Level 2: its files); its card's Code button opens the code.
            if (found.Step.SafeAnchors.Count > 0)
            {
                OpenStepFiles(found.Step.Id);
                return;
            }
            if (!_shownVertices.ContainsKey(found.Step.Id)) NavigateToNode(found.Step.Id, found.Parent.Id, activateTab: false);
            SetSelection(found.Step.Id);
        }
    }

    // ================================================================== Selection

    /// <summary>
    /// Click: selects a node (null clears). While a pick is pending the click names its target instead and completes
    /// the Avoid… / Group with… (an invalid target keeps the pick and says why). A node of the record that is not in the
    /// current view (a grouped subsystem, a step) is navigated to first.
    /// </summary>
    public void SelectNode(string? nodeId)
    {
        if (!_view.IsLive) return;
        if (string.IsNullOrWhiteSpace(nodeId))
        {
            SetSelection(null);
            return;
        }

        if (_edit.IsPickMode)
        {
            if (_edit.CompletePick(nodeId)) SetSelection(nodeId);
            return;
        }

        // A lane title is a way into its flow, not a node to inspect.
        if (_shownVertices.TryGetValue(nodeId, out var lane) && lane is ArchLaneTitleVertex title)
        {
            ShowFlow(title.FlowId);
            return;
        }

        if (!_shownVertices.ContainsKey(nodeId) && _store.Current != null && ArchRecordQueries.NodeExists(_store.Current, nodeId))
        {
            NavigateToNode(nodeId, null, activateTab: false);
        }

        SetSelection(nodeId);
    }

    /// <summary>
    /// A jump card's Show: selects where its edge leads, brings that card into view and blinks it three times, since a
    /// selected card far across the flow is easy to miss.
    /// </summary>
    public void ShowNode(string nodeId)
    {
        SelectNode(nodeId);
        if (!string.Equals(SelectedNodeId, nodeId, StringComparison.OrdinalIgnoreCase)) return;
        if (_view.ArchitectureGraph is { } graph && _shownVertices.TryGetValue(nodeId, out var target) && graph.ContainsVertex(target))
        {
            graph.RequestLocate(new IStagingVertex[] { target }, blink: true);
        }
    }

    public void SetSelection(string? nodeId)
    {
        // While the canvas is shown only drawn nodes can be selected; while hidden the next projection decides.
        if (nodeId != null && _view.IsTabActive && !_view.IsViewDirty && !_shownVertices.ContainsKey(nodeId)) nodeId = null;

        bool edgeCleared = SelectedEdgeId != null;
        if (edgeCleared) SetEdgeSelectionCore(null);

        if (!string.Equals(SelectedNodeId, nodeId, StringComparison.OrdinalIgnoreCase))
        {
            SelectedNodeId = nodeId;
            foreach (var vertex in _shownVertices.Values)
            {
                vertex.IsSelected = string.Equals(vertex.NodeId, nodeId, StringComparison.OrdinalIgnoreCase);
            }
            ApplyDivergenceVisibility();
            _view.Notify(nameof(ArchTabViewModel.SelectedNodeId));
        }
        else if (edgeCleared)
        {
            ApplyDivergenceVisibility();
        }

        _view.RefreshInspector();
    }

    /// <summary>
    /// Click on an edge: selects it (null clears) and drops the node selection; the inspector shows the edge. Ignored
    /// while a Connect / Forbid pick waits for its target node.
    /// </summary>
    public void SelectEdge(string? edgeId)
    {
        if (!_view.IsLive || _edit.IsPickMode) return;
        if (edgeId != null && FindShownEdge(edgeId) == null) edgeId = null;

        if (SelectedNodeId != null)
        {
            SelectedNodeId = null;
            foreach (var vertex in _shownVertices.Values) vertex.IsSelected = false;
            _view.Notify(nameof(ArchTabViewModel.SelectedNodeId));
        }

        SetEdgeSelectionCore(edgeId);
        ApplyDivergenceVisibility();
        _view.RefreshInspector();
    }

    private void SetEdgeSelectionCore(string? edgeId)
    {
        if (string.Equals(SelectedEdgeId, edgeId, StringComparison.Ordinal)) return;
        SelectedEdgeId = edgeId;
        ApplyEdgeSelectionFlags();
        _view.Notify(nameof(ArchTabViewModel.SelectedEdgeId));
    }

    private void ApplyEdgeSelectionFlags()
    {
        if (_view.ArchitectureGraph == null) return;
        foreach (var edge in _view.ArchitectureGraph.Edges.OfType<StagingEdge>())
        {
            edge.IsSelected = SelectedEdgeId != null && string.Equals(edge.ArchEdgeId, SelectedEdgeId, StringComparison.Ordinal);
        }
    }

    /// <summary>The drawn edge with <paramref name="edgeId"/>, or null when this view does not draw it.</summary>
    public StagingEdge? FindShownEdge(string edgeId) =>
        _view.ArchitectureGraph?.Edges.OfType<StagingEdge>()
            .FirstOrDefault(e => string.Equals(e.ArchEdgeId, edgeId, StringComparison.Ordinal));

    /// <summary>After a projection: indexes the drawn cards and keeps the selection when its node is still drawn.</summary>
    public void ApplySelectionToProjection()
    {
        _shownVertices.Clear();
        if (_view.ArchitectureGraph != null)
        {
            foreach (var v in _view.ArchitectureGraph.Vertices.OfType<IArchPositionedVertex>()) _shownVertices.TryAdd(v.NodeId, v);
        }
        foreach (var v in _view.FoundationSubsystems) _shownVertices.TryAdd(v.NodeId, v);
        foreach (var v in _view.TestSuiteSubsystems) _shownVertices.TryAdd(v.NodeId, v);

        if (SelectedNodeId != null && !_shownVertices.ContainsKey(SelectedNodeId)) SelectedNodeId = null;
        _view.Notify(nameof(ArchTabViewModel.SelectedNodeId));

        foreach (var vertex in _shownVertices.Values)
        {
            vertex.IsSelected = SelectedNodeId != null && string.Equals(vertex.NodeId, SelectedNodeId, StringComparison.OrdinalIgnoreCase);
        }

        // The selected edge stays selected while the new view still draws it.
        if (SelectedEdgeId != null && FindShownEdge(SelectedEdgeId) == null)
        {
            SelectedEdgeId = null;
            _view.Notify(nameof(ArchTabViewModel.SelectedEdgeId));
        }
        ApplyEdgeSelectionFlags();
        ApplyDivergenceVisibility();

        // Once per jump: the first projection after it that the user sees (the tab switches first), whether or not it
        // draws the card (a filtered-out card stays hidden).
        if (_locateOnProjection is { } locateId && _view.IsTabActive)
        {
            _locateOnProjection = null;
            if (_view.ArchitectureGraph is { } graph && _shownVertices.TryGetValue(locateId, out var target) && graph.ContainsVertex(target))
            {
                // Blinked three times: the map opens on a whole flow, so the eye needs a cue to find the card.
                graph.RequestLocate(new IStagingVertex[] { target }, blink: true);
                Serilog.Log.Debug("[Architecture] Jump: locating {NodeId} with a blink.", locateId);
            }
            else
            {
                Serilog.Log.Debug("[Architecture] Jump: {NodeId} is not drawn in this view; nothing to locate.", locateId);
            }
        }
    }

    /// <summary>
    /// Divergence edges (unmapped calls, dependencies to avoid) are hints, not the map: at
    /// every level they are drawn only for the selected node, so the canvas shows the architecture rather than a list of
    /// warnings. The Hints list still names every one, and selecting a hint shows its edges.
    /// </summary>
    private void ApplyDivergenceVisibility()
    {
        if (_view.ArchitectureGraph == null) return;
        bool declutter = DeclutterAllFlows(ResolveActiveSubsystem());
        foreach (var edge in _view.ArchitectureGraph.Edges.OfType<StagingEdge>())
        {
            bool touchesSelection = SelectedNodeId != null &&
                (IsNode(edge.Source, SelectedNodeId) || IsNode(edge.Target, SelectedNodeId));
            bool isSelectedEdge = SelectedEdgeId != null && string.Equals(edge.ArchEdgeId, SelectedEdgeId, StringComparison.Ordinal);
            if (edge.Kind == StagingEdgeKind.Divergence)
            {
                edge.IsHidden = !touchesSelection && !isSelectedEdge;
                continue;
            }

            // A busy card's minor link (ArchBusyLinks): shown while a card it touches is hovered or selected.
            if (edge.IsCollapsible)
            {
                bool touchesHover = HoveredNodeId != null && (IsNode(edge.Source, HoveredNodeId) || IsNode(edge.Target, HoveredNodeId));
                edge.IsHidden = !touchesSelection && !touchesHover && !isSelectedEdge;
                continue;
            }


            // A hand-over to or from a ghost: its label would lie across the ghost card, so it waits for the ghost (or the
            // edge itself) to be selected. Hovered, the edge still shows it.
            if (edge.Source is ArchRoomLinkVertex { Kind: ArchRoomLinkKind.Ghost } || edge.Target is ArchRoomLinkVertex { Kind: ArchRoomLinkKind.Ghost })
            {
                var ghost = edge.Source is ArchRoomLinkVertex { Kind: ArchRoomLinkKind.Ghost } g ? g : (ArchRoomLinkVertex)edge.Target;
                edge.IsLabelHidden = !isSelectedEdge && !(SelectedNodeId != null && IsNode(ghost, SelectedNodeId));
                continue;
            }

            // All flows of a big graph: a hand-over between flows, and every condition label, waits for its step.
            if (edge.Source is ArchStepVertex from && edge.Target is ArchStepVertex to)
            {
                bool shown = touchesSelection || isSelectedEdge;
                bool crossFlow = from.FlowId != null && to.FlowId != null && !string.Equals(from.FlowId, to.FlowId, StringComparison.OrdinalIgnoreCase);
                edge.IsHidden = declutter && crossFlow && !shown;
                edge.IsLabelHidden = declutter && !shown;
            }
        }
    }

    private static bool IsNode(IStagingVertex vertex, string nodeId) =>
        vertex is IArchPositionedVertex v && string.Equals(v.NodeId, nodeId, StringComparison.OrdinalIgnoreCase);

    // ================================================================== Editor

    /// <summary>Reads the workspace's symbol map again (the tab's Refresh); null when not wired.</summary>
    internal Func<Task>? RefreshMapAsync { get; set; }

    /// <summary>Shows a line in the tab's status (from any thread); null when not wired.</summary>
    internal Action<string>? ShowStatus { get; set; }

    /// <summary>
    /// Whether <c>path</c> is gone from the workspace at <c>root</c> (a root that is not on disk, as in tests, never
    /// counts: nothing can be checked there).
    /// </summary>
    internal Func<string, string, bool> IsMissingOnDisk { get; set; } = (root, path) => Directory.Exists(root) && !File.Exists(path);

    public async Task LocateAnchorInEditorAsync(string relativeFilePath, string symbolPath)
    {
        if (string.IsNullOrWhiteSpace(relativeFilePath) || !_peripheral.IsConnected) return;
        // A relative path is the file's in whichever workspace root has it (the first root when none can be checked).
        string? targetPath = Path.IsPathRooted(relativeFilePath) ? relativeFilePath : OnDisk(relativeFilePath);
        string? opened = null;

        // The file was moved or deleted outside the app (the map is read again only on Refresh): read the map again,
        // so the steps anchored there show as Stale, and open the file where it is now. The anchors are not changed:
        // Update the flow (or Remap) moves them. Never looked up in the map held before: it still names the old file,
        // and its other files of that name are not where this one went.
        if (targetPath == null)
        {
            var before = _store.SymbolMap is { } held ? FilesOf(held) : null;
            if (RefreshMapAsync != null) await RefreshMapAsync().ConfigureAwait(false);
            string oldPath = ArchSymbolUtilities.NormalizeRelativePath(relativeFilePath);
            string? moved = _store.SymbolMap is { } fresh ? MovedFileOf(fresh, relativeFilePath, symbolPath, before) : null;
            targetPath = moved != null ? OnDisk(moved) : null;
            if (targetPath == null)
            {
                ShowStatus?.Invoke($"{oldPath} is no longer on disk: the steps anchored there show as Stale. Update the flow to anchor them again.");
                return;
            }
            opened = $"Opened {moved}: the map still names {oldPath} (moved). Update the flow to move its anchors.";
        }

        string? activationToken = _hostDocking?.PrepareHostActivation();
        bool tokenHandedOver = false;
        try
        {
            // "Locate" goes to the symbol by its dotted path (Hands resolves it through the document's symbols).
            await _peripheral.NavigateAndSelectAsync(
                targetPath,
                searchAnchor: symbolPath ?? string.Empty,
                targetSymbol: symbolPath,
                isFullSymbol: true,
                action: "Locate").ConfigureAwait(false);
            if (opened != null) ShowStatus?.Invoke(opened);

            // The editor opened the file (also when it missed the symbol): bring its window in front of the app,
            // the same way Arm does, stepping the app aside where the desktop lets no app raise another (GNOME Wayland).
            if (_hostDocking != null)
            {
                tokenHandedOver = true;
                await _hostDocking.FocusHostOrStepAsideAsync(activationToken, forPaste: false).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            Serilog.Log.Debug(ex, "[Architecture] Locate anchor failed for {File}:{Symbol}.", relativeFilePath, symbolPath);
        }
        finally
        {
            // A token the editor never gets keeps the desktop's busy cursor until its timeout.
            if (!tokenHandedOver) _hostDocking?.CancelHostActivation(activationToken);
        }
    }

    /// <summary>
    /// The workspace roots a relative path may be under: the map's root, then every root of the symbol map (a multi-root
    /// workspace), each once.
    /// </summary>
    private IReadOnlyList<string> WorkspaceRoots()
    {
        var roots = new List<string>();
        void Add(string? root)
        {
            if (string.IsNullOrWhiteSpace(root)) return;
            string key = root.Replace('\\', '/').TrimEnd('/');
            if (!roots.Any(r => string.Equals(r.Replace('\\', '/').TrimEnd('/'), key, StringComparison.OrdinalIgnoreCase))) roots.Add(root);
        }
        Add(_store.Current?.WorkspaceRoot);
        Add(_store.SymbolMap?.WorkspaceRoot);
        foreach (var root in _store.SymbolMap?.WorkspaceRoots ?? Array.Empty<string>()) Add(root);
        return roots;
    }

    /// <summary>
    /// <paramref name="relativeFilePath"/> under the first workspace root that has it on disk; under the first root when no
    /// root can be checked (none on disk); the path as given with no root; null when every root that can be checked lacks it.
    /// </summary>
    private string? OnDisk(string relativeFilePath)
    {
        var roots = WorkspaceRoots();
        if (roots.Count == 0) return relativeFilePath;
        foreach (string root in roots)
        {
            string path = Path.Combine(root, relativeFilePath);
            if (!IsMissingOnDisk(root, path)) return path;
        }
        return null;
    }

    /// <summary>The files of <paramref name="map"/>, relative to their root and '/'-separated.</summary>
    internal static IReadOnlySet<string> FilesOf(WorkspaceSymbolMapPayload map)
    {
        var roots = WorkspaceSymbolFormatter.NormalizeRoots(map.WorkspaceRoot, map.WorkspaceRoots);
        return new HashSet<string>(map.Outlines.Select(o => ArchSymbolUtilities.NormalizeRelativePath(o.FilePath, roots)).Where(p => p.Length > 0),
            StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Where the file <paramref name="relativeFilePath"/> is now, by <paramref name="map"/>: the one other file of the same
    /// name holding <paramref name="symbolPath"/>, else the one of them under the file's old folder. With no symbol to tell,
    /// only files new since <paramref name="before"/> (the files of the map held before) count: a file already there is
    /// another file, not this one moved. Of those, the only one, else the one under the old folder. Null when there is
    /// none, or no single one. Relative to the workspace root, '/'-separated.
    /// </summary>
    internal static string? MovedFileOf(WorkspaceSymbolMapPayload map, string relativeFilePath, string? symbolPath, IReadOnlySet<string>? before = null)
    {
        string oldPath = ArchSymbolUtilities.NormalizeRelativePath(relativeFilePath);
        string name = Path.GetFileName(oldPath);
        if (name.Length == 0) return null;
        var roots = WorkspaceSymbolFormatter.NormalizeRoots(map.WorkspaceRoot, map.WorkspaceRoots);
        var candidates = map.Outlines
            .Select(o => (Path: ArchSymbolUtilities.NormalizeRelativePath(o.FilePath, roots), Outline: o))
            .Where(c => c.Path.Length > 0 && !string.Equals(c.Path, oldPath, StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(Path.GetFileName(c.Path), name, StringComparison.OrdinalIgnoreCase))
            .Where(c => string.IsNullOrWhiteSpace(symbolPath) || ArchSymbolUtilities.ResolveAnchorSymbols(c.Outline, symbolPath).Count > 0)
            .Select(c => c.Path)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        bool bySymbol = !string.IsNullOrWhiteSpace(symbolPath);
        if (bySymbol && candidates.Count == 1) return candidates[0];
        if (!bySymbol && before != null)
        {
            candidates = candidates.Where(c => !before.Contains(c)).ToList();
            if (candidates.Count == 1) return candidates[0];
        }
        string oldFolder = (Path.GetDirectoryName(oldPath) ?? string.Empty).Replace('\\', '/');
        var under = candidates.Where(c => oldFolder.Length == 0 || c.StartsWith(oldFolder + "/", StringComparison.OrdinalIgnoreCase)).ToList();
        return under.Count == 1 ? under[0] : null;
    }
}
