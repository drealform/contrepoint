using System;
using System.Collections.Generic;
using System.Linq;
using WonderBuild.Architecture;
using WonderBuild.Architecture.Level0;
using WonderBuild.Architecture.Level1;
using WonderBuild.Presentation.Architecture.Graph;
using WonderBuild.Presentation.Common;
using WonderBuild.Presentation.Staging.ViewModels.Graph;

namespace WonderBuild.Presentation.Architecture;

/// <summary>The empty state the shells show instead of a canvas: title, text and up to two ways out.</summary>
internal readonly record struct ArchEmptyState(string? Title, string? Text, ArchActionItem? Action, ArchActionItem? SecondaryAction);

/// <summary>
/// Builds what the shells show around the canvas (UI thread, no state of its own): the view caption, the one primary
/// action, the overflow menu, the legend and the empty state. Paid actions only ever run on a click.
/// </summary>
internal sealed class ArchShellStateBuilder
{
    /// <summary>One label for Auto-group wherever it shows (the primary button and the ⋯ menu).</summary>
    public const string AutoGroupLabel = "Auto-group";

    private readonly IArchTabView _view;
    private readonly ArchRecordStore _store;
    private readonly ArchNavigation _navigation;
    private readonly ArchLlmActions _llm;
    private readonly Func<(int Count, int Tokens)?> _shownUpdateEstimate;
    private readonly IArchNodeActions _actions;

    /// <param name="shownUpdateEstimate">The Update estimate of the shown Level 1 flow (from the last projection).</param>
    public ArchShellStateBuilder(
        IArchTabView view,
        ArchRecordStore store,
        ArchNavigation navigation,
        ArchLlmActions llm,
        Func<(int Count, int Tokens)?> shownUpdateEstimate,
        IArchNodeActions actions)
    {
        _view = view;
        _store = store;
        _navigation = navigation;
        _llm = llm;
        _shownUpdateEstimate = shownUpdateEstimate;
        _actions = actions;
    }

    /// <summary>
    /// The badge after the breadcrumb, shown only when it tells something the caption does not. Level 0 (and a group)
    /// draws code dependencies between projects: "Dependencies · DAG", or the cycles when projects depend on each other.
    /// Level 1 draws a call flow: a badge only when it loops back (a retry). The Files view draws file references, where
    /// loops are normal: no badge. Which view is shown is the breadcrumb's and the Flow / Files switch's to say.
    /// </summary>
    public ArchGraphKindBadge BuildGraphKindBadge()
    {
        var arch = _store.Current;
        if (arch == null) return ArchGraphKindBadge.None;
        switch (_view.ViewLevel)
        {
            case ArchViewLevel.Level1:
            {
                if (_navigation.ResolveActiveSubsystem()?.Level1Graph is not { } flow) return ArchGraphKindBadge.None;
                var drawn = _view.ArchitectureGraph?.Vertices.OfType<ArchStepVertex>().Select(v => v.NodeId).ToList() ?? new List<string>();
                return FlowBadge(flow, drawn);
            }
            case ArchViewLevel.StructuralFiles:
                return ArchGraphKindBadge.None;
            default:
            {
                var group = _view.ViewLevel == ArchViewLevel.Group ? ArchSubsystemGrouping.FindGroup(arch, _view.ActiveGroupId) : null;
                return DependencyBadge(arch, group?.MemberIds);
            }
        }
    }

    /// <summary>
    /// A flow's badge: the loops among the steps drawn (<paramref name="drawnStepIds"/>: a room or one flow shows part of
    /// the project's steps), the project's other loops only in the tooltip. With no step drawn (the flows overview),
    /// every step counts. INVARIANT, as on Level 0: the badge describes the drawn graph.
    /// </summary>
    internal static ArchGraphKindBadge FlowBadge(ArchLevel1Graph flow, IReadOnlyCollection<string> drawnStepIds)
    {
        const string explanation =
            "Call flow: each arrow is a call or the next step; dashed arrows are error paths. Not a state machine: steps are actions, not states.";
        var titles = flow.Steps.GroupBy(s => s.Id, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().Title, StringComparer.OrdinalIgnoreCase);
        var edges = flow.Edges.Select(e => (e.SourceStepId, e.TargetStepId)).ToList();
        var all = ArchGraphCycles.Find(flow.Steps.Select(s => s.Id), edges);
        if (drawnStepIds.Count == 0) return Badge("Call flow", "loop", all, titles, explanation);

        // Edges to steps not drawn are ignored by Find: only loops wholly in this view count.
        var shown = ArchGraphCycles.Find(drawnStepIds, edges);
        string note = all.Count != shown.Count
            ? $"{explanation}\n\nThis counts the steps drawn here. The whole project has {ArchGraphProjector.Plural(all.Count, "loop")} (some run through its rooms)."
            : explanation;
        return Badge("Call flow", "loop", shown, titles, note);
    }

    /// <summary>
    /// Level 0's badge: cycles among <paramref name="shownProjectIds"/> (an open group's members), or among every
    /// project when null. INVARIANT: the badge describes the drawn graph; cycles elsewhere only go in the tooltip.
    /// </summary>
    internal static ArchGraphKindBadge DependencyBadge(WorkspaceArchitectureRecord arch, IReadOnlyCollection<string>? shownProjectIds)
    {
        // Live dependencies only: an edge with no references left is gone.
        var titles = arch.Subsystems.ToDictionary(s => s.Id, s => s.Title, StringComparer.OrdinalIgnoreCase);
        var live = arch.SubsystemEdges.Where(e => e.ReferenceCount > 0).Select(e => (e.SourceId, e.TargetId)).ToList();
        const string explanation =
            "Dependencies between projects, from the references in the code. A DAG has no cycles: no project depends, even indirectly, on itself.";
        var all = ArchGraphCycles.Find(arch.Subsystems.Select(s => s.Id), live);
        if (shownProjectIds == null) return Badge("Dependencies", "cycle", all, titles, explanation, acyclicSuffix: "DAG");

        // Edges leaving the group are ignored by Find, so only loops wholly inside it count.
        var shown = ArchGraphCycles.Find(shownProjectIds, live);
        // A loop in the group can be part of a larger one in the workspace, so the counts are not subtracted.
        string note = all.Count != shown.Count
            ? $"{explanation}\n\nThis counts the projects in this group. The whole workspace has {ArchGraphProjector.Plural(all.Count, "cycle")} (see the top level)."
            : explanation;
        return Badge("Dependencies", "cycle", shown, titles, note, acyclicSuffix: "DAG");
    }

    internal static ArchGraphKindBadge Badge(
        string kind, string loopNoun, IReadOnlyList<ArchGraphCycles.Cycle> loops, IReadOnlyDictionary<string, string> titles,
        string explanation, string? acyclicSuffix = null)
    {
        // No loop: only a kind with a check to report (a DAG) has a badge; a flow without loops says nothing the caption does not.
        if (loops.Count == 0)
        {
            return acyclicSuffix == null ? ArchGraphKindBadge.None : new ArchGraphKindBadge($"{kind} · {acyclicSuffix}", explanation, false);
        }

        string Title(string id) => titles.TryGetValue(id, out var t) && !string.IsNullOrWhiteSpace(t) ? t : id;
        var lines = loops.Take(5).Select(l => "• " + string.Join(" → ", l.Path.Select(Title)));
        string more = loops.Count > 5 ? $"\n• and {loops.Count - 5} more" : string.Empty;
        string text = $"{kind} · {ArchGraphProjector.Plural(loops.Count, loopNoun)}";
        // Their nodes, so hovering the badge lights them on the canvas.
        var loopNodes = loops.SelectMany(l => l.NodeIds).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return new ArchGraphKindBadge(text, $"{explanation}\n\n{text} (hover to light them up):\n{string.Join("\n", lines)}{more}", true, loopNodes);
    }

    /// <summary>
    /// The caption's counts ("3 groups · 1 project" of "3 groups · 1 project · arrows = code dependencies"): its leading
    /// parts that start with a number. A caption that starts with none ("Flow not mapped yet") keeps its first part.
    /// </summary>
    public static string ShortCaption(string caption)
    {
        if (string.IsNullOrWhiteSpace(caption)) return string.Empty;
        var parts = caption.Split(" · ");
        var counts = parts.TakeWhile(p => p.Length > 0 && char.IsDigit(p[0])).ToList();
        return counts.Count > 0 ? string.Join(" · ", counts) : parts[0];
    }

    public string BuildViewCaption()
    {
        if (_store.Current == null) return string.Empty;
        var vertices = _view.ArchitectureGraph?.Vertices.ToList() ?? new List<IStagingVertex>();
        switch (_view.ViewLevel)
        {
            case ArchViewLevel.Group:
                return $"{ArchGraphProjector.Plural(vertices.OfType<ArchSubsystemVertex>().Count(), "project")} · arrows = code dependencies · pills = links outside the group";
            case ArchViewLevel.Level1:
            {
                if (_navigation.ResolveActiveSubsystem()?.Level1Graph == null) return "Flow not mapped yet";
                // The Flows overview draws one card per flow and no steps: count the flows, not "0 steps".
                int flows = vertices.OfType<ArchFlowCardVertex>().Count();
                if (flows > 0) return $"{ArchGraphProjector.Plural(flows, "flow")} · arrows = hand-overs · open a card for its steps";
                string steps = $"{ArchGraphProjector.Plural(vertices.OfType<ArchStepVertex>().Count(), "step")} · arrows = calls · dashed = error path";
                // A room's view: one card per connected room (jump cards and areas are not rooms).
                // A step expanded into a room is that room seen from outside: it counts too.
                int rooms = vertices.OfType<ArchRoomLinkVertex>().Count(l => l.Kind == ArchRoomLinkKind.Door) +
                            vertices.OfType<ArchStepVertex>().Count(s => s.HasRoom);
                int areas = vertices.OfType<ArchRoomLinkVertex>().Count(l => l.Kind == ArchRoomLinkKind.Area);
                if (rooms > 0) steps += $" · {ArchGraphProjector.Plural(rooms, "connected room")}";
                return areas > 0 ? $"{steps} · {ArchGraphProjector.Plural(areas, "unmapped area")}" : steps;
            }
            case ArchViewLevel.StructuralFiles when _navigation.FocusStepId is { } focusId && ArchRecordQueries.FindStep(_store.Current, focusId) is { } focus:
                return $"Code of \"{focus.Step.Title}\": {ArchGraphProjector.Plural(vertices.OfType<ArchStructuralFileVertex>().Count(), "file")} · bright = its anchors, dim = files they use or are used by · arrows = references";
            case ArchViewLevel.StructuralFiles:
                return $"{ArchGraphProjector.Plural(vertices.OfType<ArchStructuralFileVertex>().Count(), "file")} · arrows = references";
            default:
            {
                int groups = vertices.OfType<ArchGroupVertex>().Count();
                var cards = vertices.OfType<ArchSubsystemVertex>().ToList();
                int ghosts = vertices.OfType<ArchGhostVertex>().Count();
                var parts = new List<string>();
                if (groups > 0) parts.Add(ArchGraphProjector.Plural(groups, "group"));
                if (cards.Count > 0) parts.Add(ArchGraphProjector.Plural(cards.Count, "project"));
                if (ghosts > 0) parts.Add($"{ghosts} planned");
                if (parts.Count == 0) return "Nothing on the map";
                parts.Add("arrows = code dependencies");
                return string.Join(" · ", parts);
            }
        }
    }

    public ArchActionItem? BuildPrimaryAction()
    {
        var arch = _store.Current;
        if (arch == null) return null;
        switch (_view.ViewLevel)
        {
            case ArchViewLevel.Level0:
            {
                int ungrouped = ArchSubsystemGrouping.UngroupedPrimaryCount(arch);
                return ungrouped > ArchSubsystemGrouping.SuggestAutoGroupThreshold
                    ? new ArchActionItem(
                        AutoGroupLabel,
                        _view.AutoGroupCommand,
                        $"Groups the {ungrouped} ungrouped projects by name prefix or folder (0 LLM tokens).")
                    : null;
            }
            case ArchViewLevel.Level1:
            {
                if (_navigation.ResolveActiveSubsystem() is not { } sub) return null;
                if (sub.Level1Graph == null) return _llm.MapFlowAction(sub);
                return _shownUpdateEstimate() is { } update ? _llm.UpdateAction(sub, update) : null;
            }
            case ArchViewLevel.StructuralFiles:
                return _navigation.ResolveActiveSubsystem() is { } filesSub ? _llm.MapFlowAction(filesSub) : null;
            default:
                return null;
        }
    }

    /// <summary>
    /// The ⋯ menu: only actions on the whole view as drawn. What acts on the shown project, group or room is in the
    /// overview inspector (nothing selected), and the paid follow-ups drop down from the primary button.
    /// </summary>
    public IReadOnlyList<ArchActionItem> BuildMenuActions()
    {
        var arch = _store.Current;
        if (arch == null) return Array.Empty<ArchActionItem>();
        // The Files view (laid out on every draw) and an unmapped flow have nothing to copy or lay out.
        bool hasView = _view.ViewLevel switch
        {
            ArchViewLevel.Level0 => true,
            ArchViewLevel.Group => ArchSubsystemGrouping.FindGroup(arch, _view.ActiveGroupId) != null,
            ArchViewLevel.Level1 => _navigation.ResolveActiveSubsystem() is { Level1Graph: not null },
            _ => false
        };
        if (!hasView) return Array.Empty<ArchActionItem>();
        return new[]
        {
            new ArchActionItem(
                "Show uncommitted changes", new AsyncRelayCommand(_actions.ShowUncommittedChangesAsync),
                "Lights the parts of the map whose files have uncommitted changes and dims the rest (0 tok)."),
            new ArchActionItem(
                "Copy as Markdown", new AsyncRelayCommand(_actions.CopyMarkdownAsync), "Copies this view as Markdown with a Mermaid diagram, rules and invariants (0 tok)."),
            new ArchActionItem("Sort", _view.ResetLayoutCommand, ArchHeaderToolTips.Sort)
        };
    }

    /// <summary>
    /// The next steps beside the primary one, in a dropdown on the primary button: on the top level Auto-group (when it
    /// is not the primary) and Refine names; inside a mapped flow its paid redos (Map called files, Map the rest, Remap
    /// this room, Remap flow). Empty elsewhere.
    /// </summary>
    public IReadOnlyList<ArchActionItem> BuildFollowUpActions(ArchActionItem? primary)
    {
        var arch = _store.Current;
        if (arch == null) return Array.Empty<ArchActionItem>();
        var items = new List<ArchActionItem>();
        switch (_view.ViewLevel)
        {
            case ArchViewLevel.Level0:
                if (primary == null) items.Add(AutoGroupAction(_view));
                if (_llm.RefineNamesAction() is { } refine) items.Add(refine);
                break;
            case ArchViewLevel.Level1 when _navigation.ResolveActiveSubsystem() is { Level1Graph: not null } flowSub:
                if (_llm.MapCalledAction(flowSub) is { } called) items.Add(called);
                if (_llm.MapRestAction(flowSub) is { } rest) items.Add(rest);
                if (ArchRoomTree.From(flowSub.Level1Graph)?.Find(_navigation.ActiveFlowId) is { } room &&
                    _llm.RemapRoomAction(flowSub, room.FlowId) is { } remapRoom)
                {
                    items.Add(remapRoom);
                }
                if (_llm.RemapFlowAction(flowSub) is { } remap) items.Add(remap);
                break;
        }
        return items;
    }

    /// <summary>The dropdown's name when there is no primary button to hang it on ("Map ▾", "Groups ▾").</summary>
    public string FollowUpMenuLabel => _view.ViewLevel == ArchViewLevel.Level0 ? "Groups" : "Map";

    /// <summary>Auto-group (0 tok): the top level's grouping by name prefix or folder.</summary>
    public static ArchActionItem AutoGroupAction(IArchTabView view) =>
        new(AutoGroupLabel, view.AutoGroupCommand, "Groups projects by name prefix or folder (0 LLM tokens).") { Section = ArchActionSection.Edit };

    public IReadOnlyList<ArchLegendItem> BuildLegend()
    {
        if (_store.Current == null) return Array.Empty<ArchLegendItem>();
        return _view.ViewLevel switch
        {
            ArchViewLevel.Level1 => new[]
            {
                new ArchLegendItem(ArchLegendSwatch.SolidArrow, "Call / next step"),
                new ArchLegendItem(ArchLegendSwatch.DashedErrorArrow, "Error or fallback path"),
                new ArchLegendItem(ArchLegendSwatch.ParallelArrow, "Runs in parallel: the step does not wait for it"),
                new ArchLegendItem(ArchLegendSwatch.StartChip, "Start: where the flow or room begins"),
                new ArchLegendItem(ArchLegendSwatch.DivergenceArrow, "Call the flow does not show (selected step)"),
                new ArchLegendItem(ArchLegendSwatch.DecisionStep, "Decision: the flow branches"),
                new ArchLegendItem(ArchLegendSwatch.BoundaryStep, "Boundary: leaves the code (I/O, network, process)"),
                new ArchLegendItem(ArchLegendSwatch.ErrorHandlerStep, "Error handler: runs when something fails"),
                new ArchLegendItem(ArchLegendSwatch.PortalPill, "Link to another project"),
                new ArchLegendItem(ArchLegendSwatch.DashedLinkArrow, "To another project, or between a step and a room"),
                new ArchLegendItem(ArchLegendSwatch.BrokenBadge, "Stale: anchored code is gone"),
                new ArchLegendItem(ArchLegendSwatch.DriftedBadge, "Drifted: signature changed"),
                new ArchLegendItem(ArchLegendSwatch.InProgressBadge, "● Unsaved / Uncommitted: your edit in progress (save / commit clears it)"),
                new ArchLegendItem(ArchLegendSwatch.EditedBadge, "Edited: body changed and committed (Still correct clears it, 0 tok)")
            },
            ArchViewLevel.StructuralFiles => new[]
            {
                new ArchLegendItem(ArchLegendSwatch.SolidArrow, "File uses a type of another file")
            },
            ArchViewLevel.Group => new[]
            {
                new ArchLegendItem(ArchLegendSwatch.SolidArrow, "Code dependency"),
                new ArchLegendItem(ArchLegendSwatch.ForbiddenArrow, "Dependency to avoid (select a node to show)"),
                new ArchLegendItem(ArchLegendSwatch.PortalPill, "Link outside the group"),
                new ArchLegendItem(ArchLegendSwatch.DriftedBadge, "Flow needs an update"),
                new ArchLegendItem(ArchLegendSwatch.StagedBadge, "Staged changes")
            },
            _ => Level0Legend()
        };
    }

    private IReadOnlyList<ArchLegendItem> Level0Legend()
    {
        var items = new List<ArchLegendItem>
        {
            new(ArchLegendSwatch.SolidArrow, "Code dependency"),
            new(ArchLegendSwatch.ForbiddenArrow, "Dependency to avoid (select a node to show)")
        };
        if (_view.ArchitectureGraph?.Vertices.OfType<ArchGroupVertex>().Any() == true)
        {
            items.Add(new ArchLegendItem(ArchLegendSwatch.GroupCard, "Group of projects (double-click to open)"));
        }
        if (_view.ArchitectureGraph?.Vertices.OfType<ArchGhostVertex>().Any() == true)
        {
            items.Add(new ArchLegendItem(ArchLegendSwatch.GhostCard, "Project the plan creates (no code yet)"));
        }
        items.Add(new ArchLegendItem(ArchLegendSwatch.DriftedBadge, "Flow needs an update"));
        items.Add(new ArchLegendItem(ArchLegendSwatch.StagedBadge, "Staged changes"));
        items.Add(new ArchLegendItem(ArchLegendSwatch.BlastRadiusBadge, "Touched outside the pinned scope"));
        return items;
    }

    private static readonly ArchEmptyState LoadingState = new("Loading the map…", "Drawing the projects and their links (0 LLM tokens).", null, null);

    public ArchEmptyState BuildEmptyState()
    {
        var arch = _store.Current;
        if (_view.IsWaitingForEditor && (arch == null || arch.Subsystems.Count == 0))
        {
            // No button: the tab asks again by itself, and the saved map loads as soon as the editor answers.
            return new ArchEmptyState(
                "Waiting for the editor…",
                "The editor is still starting and has sent no files yet. The saved map loads as soon as it answers; nothing is rebuilt or saved before that.",
                null,
                null);
        }

        if (arch == null)
        {
            return _view.IsBusy
                ? new ArchEmptyState("Building the map…", "Reading the workspace's projects and references (0 LLM tokens).", null, null)
                : new ArchEmptyState(
                    "No map yet",
                    "The map is built from the editor's code outline when this tab opens (0 LLM tokens).",
                    new ArchActionItem("Build map", _view.RefreshCommand),
                    null);
        }

        if (arch.Subsystems.Count == 0)
        {
            return new ArchEmptyState(
                "No projects found",
                "The editor sent no source files. Open the workspace folder in the editor; the map refreshes on its own.",
                new ArchActionItem("Refresh", _view.RefreshCommand),
                null);
        }

        var graph = _view.ArchitectureGraph;
        bool nothingDrawn = graph == null || !graph.Vertices.Any();
        if (_view.ViewLevel == ArchViewLevel.Level1 && _navigation.ResolveActiveSubsystem() is { Level1Graph: null } unmapped)
        {
            string unmappedId = unmapped.Id;
            var files = new ArchActionItem("Files view", new RelayCommand(() => _actions.OpenStructuralView(unmappedId)));
            var map = _llm.MapFlowAction(unmapped);
            return new ArchEmptyState(
                "This project's flow isn't mapped yet",
                map != null
                    ? $"Mapping asks the model once for {unmapped.Title}'s steps and their code anchors. Nothing is sent until you click; the Files view is free."
                    : $"{unmapped.Title} has no mapped flow. The Files view shows its files and references for free.",
                map ?? files,
                map != null ? files : null);
        }

        if (!nothingDrawn) return new ArchEmptyState(null, null, null, null);

        // Not drawn yet: the record has loaded but the canvas still holds the graph from before it (the shell state is
        // refreshed before the projection runs, or the tab is waiting to redraw). A loading title, never "Only
        // foundations", over a map that is about to show.
        if (graph == null || _view.IsViewDirty) return LoadingState;

        if (_view.FilterMode != ArchCanvasFilterMode.All)
        {
            return new ArchEmptyState(
                "Nothing to show with this filter",
                _view.FilterMode == ArchCanvasFilterMode.Scope
                    ? "Nothing here is in the pinned nodes or folder scopes."
                    : "Nothing here is touched by the current task or plan.",
                new ArchActionItem("Show all", _view.SetFilterAllCommand),
                null);
        }

        if (_view.ViewLevel == ArchViewLevel.StructuralFiles)
        {
            return new ArchEmptyState("No source files", $"{_navigation.ResolveActiveSubsystem()?.Title ?? "This project"} owns no files in the editor's outline.", null, null);
        }

        // Only when it is true: a record with projects outside the strip means the canvas is between projections.
        if (arch.Subsystems.Any(s => s.Tier == ArchSubsystemTier.Primary)) return LoadingState;

        return new ArchEmptyState(
            "Only foundations and tests",
            "Every project here is a shared foundation or a test suite; they are listed below the canvas.",
            null,
            null);
    }
}
