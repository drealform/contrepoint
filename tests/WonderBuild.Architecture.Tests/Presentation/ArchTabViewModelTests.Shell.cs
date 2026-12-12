using WonderBuild.Architecture;
using WonderBuild.Architecture.Tests.TestSupport;
using WonderBuild.Core.Ipc;
using WonderBuild.Core.Llm;
using WonderBuild.Architecture.Llm;
using WonderBuild.Architecture.Anchors;
using WonderBuild.Architecture.Level0;
using WonderBuild.Core.Prompts;
using WonderBuild.Core.Vcs;
using WonderBuild.Presentation.Staging.ViewModels.Components;
using WonderBuild.Presentation.Staging.ViewModels.Graph;
using WonderBuild.Presentation.Architecture;
using WonderBuild.Presentation.Architecture.Graph;

namespace WonderBuild.Architecture.Tests.Presentation;

/// <summary>The shell-facing layer of the Architecture tab: where am I, actions, issues, inspector, pick mode, empty states.</summary>
public sealed partial class ArchTabShellTests : ArchTabTestBase
{
    [Fact]
    public async Task Breadcrumb_level_badge_and_caption_follow_the_view_and_GoUp_returns_with_the_node_selected()
    {
        var harness = CreateHarness(enableArchDag: true);
        using var vm = harness.ViewModel;
        await vm.RefreshWithSymbolMapAsync(CreateGroupedSymbolMap()); // auto-grouped on this first load

        Assert.Equal("3 groups · 1 project · arrows = code dependencies", vm.ViewCaptionText);
        Assert.Equal("3 groups · 1 project", vm.ViewCaptionShortText); // the counts, for a narrow header
        // The badge after the breadcrumb: project dependencies here, with no loop between these projects.
        Assert.Equal("Dependencies · DAG", vm.GraphKindText);
        Assert.False(vm.GraphKindHasLoops);
        var root = Assert.Single(vm.Breadcrumb);
        Assert.Equal("FakeRepo", root.Label);
        Assert.True(root.IsCurrent);
        Assert.Null(root.NavigateCommand);
        // The root's ▾ lists every group with its projects indented under it, then the loose project.
        var rootMenu = root.Siblings!.Select(a => a.Label).ToList();
        int coreGroup = rootMenu.IndexOf("Core · 3 projects");
        Assert.True(coreGroup >= 0);
        Assert.Equal("  Acme.Core.A · not mapped", rootMenu[coreGroup + 1]);
        Assert.Equal("Open a project's flow, or a group", root.MenuButtonToolTip);
        Assert.False(vm.CanGoUp);
        Assert.False(vm.GoUpCommand.CanExecute(null));

        vm.OpenNode("grp:core");
        Assert.True(vm.IsGroupView);
        // A group is a zoom inside Level 0, not a level: the group is a crumb.
        Assert.Equal(new[] { "FakeRepo", "Core" }, vm.Breadcrumb.Select(c => c.Label));
        // Its ▾ lists the other Level 0 cards (the other groups, then the loose project), not itself.
        var groupSiblings = vm.Breadcrumb[1].Siblings!.Select(a => a.Label).ToList();
        Assert.Equal(3, groupSiblings.Count);
        Assert.DoesNotContain(groupSiblings, l => l.StartsWith("Core ", StringComparison.Ordinal));
        Assert.NotNull(vm.Breadcrumb[0].NavigateCommand);
        Assert.True(vm.Breadcrumb[1].IsCurrent);
        Assert.Equal("3 projects · arrows = code dependencies · pills = links outside the group", vm.ViewCaptionText);
        Assert.Equal("3 projects", vm.ViewCaptionShortText);

        // An unmapped subsystem opens on its files.
        var memberA = vm.CurrentArchitecture!.Subsystems.Single(s => s.Title == "Acme.Core.A");
        vm.OpenNode(memberA.Id);
        Assert.True(vm.IsStructuralView);
        Assert.Equal(new[] { "FakeRepo", "Core", "Acme.Core.A" }, vm.Breadcrumb.Select(c => c.Label));
        // A grouped project's ▾ lists the group's other projects; picking one goes there.
        Assert.Equal(new[] { "Acme.Core.B", "Acme.Core.C" }, vm.Breadcrumb[2].Siblings!.Select(a => a.Label));
        vm.Breadcrumb[2].Siblings![0].Command.Execute(null);
        Assert.Equal("Acme.Core.B", vm.Breadcrumb[^1].Label);
        vm.OpenNode(memberA.Id);
        Assert.Equal("1 file · arrows = references", vm.ViewCaptionText);
        // File references often loop: the Files view has no badge (the caption says what the arrows are).
        Assert.Equal(string.Empty, vm.GraphKindText);
        // A file card's one action opens the file, with a label as short as a step's "Editor ↗".
        var fileCard = Assert.Single(vm.ArchitectureGraph!.Vertices.OfType<ArchStructuralFileVertex>());
        Assert.Equal("Editor ↗", fileCard.CardAction?.Label);
        Assert.Same(fileCard.LocateFileCommand, fileCard.CardAction!.Command);
        Assert.True(vm.ShowFlowCommand.CanExecute(null));

        // The group crumb goes back into the group.
        vm.Breadcrumb[1].NavigateCommand!.Execute(null);
        Assert.True(vm.IsGroupView);
        vm.OpenNode(memberA.Id);

        Assert.True(vm.GoUpCommand.CanExecute(null));
        vm.GoUpCommand.Execute(null);
        Assert.True(vm.IsGroupView);
        Assert.Equal(memberA.Id, vm.SelectedNodeId);
        Assert.True(vm.ArchitectureGraph!.Vertices.OfType<ArchSubsystemVertex>().Single(v => v.NodeId == memberA.Id).IsSelected);

        vm.GoUp();
        Assert.True(vm.IsLevel0);
        Assert.Equal("grp:core", vm.SelectedNodeId);
        Assert.Equal("Group", vm.Inspector.KindLabel);

        // List / graph switches.
        Assert.True(vm.ShowListCommand.CanExecute(null));
        vm.ShowListCommand.Execute(null);
        Assert.True(vm.IsLinearSpecMode);
        Assert.False(vm.ShowListCommand.CanExecute(null));
        vm.ShowGraphCommand.Execute(null);
        Assert.True(vm.IsGraphMode);
    }

    [Fact]
    public async Task Level1_shows_its_level_caption_legend_and_menu_and_Files_has_no_menu()
    {
        var (repo, coreId) = await SeedRepoWithEngineStepAsync();
        var harness = CreateHarness(enableArchDag: true, repo: repo);
        using var vm = harness.ViewModel;
        await vm.RefreshWithSymbolMapAsync(CreateSampleSymbolMap());

        // ⋯ holds only actions on the view as drawn; Auto-group drops down from the primary button ("Groups ▾" with no
        // primary) and is in the overview inspector.
        Assert.Equal(new[] { "Show uncommitted changes", "Copy as Markdown", "Sort" }, Labels(vm.MenuActions));
        Assert.Equal(new[] { "Auto-group" }, Labels(vm.FollowUpActions));
        Assert.Equal("Groups ▾", vm.FollowUpButtonText);
        Assert.Contains(vm.Inspector.Actions, a => a.Label == "Auto-group");
        Assert.DoesNotContain(vm.MenuActions, a => a.Label.Contains("Refresh", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(vm.Legend, l => l.Swatch == ArchLegendSwatch.ForbiddenArrow);
        Assert.Null(vm.PrimaryAction);

        string coreTitle = vm.CurrentArchitecture!.Subsystems.Single(s => s.Id == coreId).Title;
        vm.OpenNode(coreId); // mapped: opens the flow
        Assert.True(vm.IsLevel1);
        Assert.Equal("1 step · arrows = calls · dashed = error path", vm.ViewCaptionText);
        // A flow with no loop has no badge: the caption already says what the arrows are.
        Assert.Equal(string.Empty, vm.GraphKindText);
        Assert.Equal(new[] { "FakeRepo", coreTitle }, vm.Breadcrumb.Select(c => c.Label));
        Assert.Equal(new[] { "Show uncommitted changes", "Copy as Markdown", "Sort" }, Labels(vm.MenuActions));
        // The shown flow's own actions are in the overview inspector, destructive last.
        Assert.Equal("Remove flow map", vm.Inspector.Actions[^1].Label);
        Assert.Contains(vm.Legend, l => l.Swatch == ArchLegendSwatch.DashedErrorArrow);
        Assert.Contains(vm.Legend, l => l.Swatch == ArchLegendSwatch.DashedLinkArrow);
        Assert.Contains(vm.Legend, l => l.Swatch == ArchLegendSwatch.ParallelArrow);
        Assert.Contains(vm.Legend, l => l.Swatch == ArchLegendSwatch.StartChip);
        Assert.Contains(vm.Legend, l => l.Swatch == ArchLegendSwatch.DecisionStep);
        Assert.Contains(vm.Legend, l => l.Swatch == ArchLegendSwatch.BoundaryStep);
        Assert.Contains(vm.Legend, l => l.Swatch == ArchLegendSwatch.ErrorHandlerStep);
        Assert.Null(vm.PrimaryAction); // clean flow
        Assert.Null(vm.EmptyStateTitle);

        vm.ShowFilesCommand.Execute(null);
        Assert.True(vm.IsStructuralView);
        Assert.Empty(vm.MenuActions);
        vm.GoUp();
        Assert.True(vm.IsLevel0);
        Assert.Equal(coreId, vm.SelectedNodeId);
    }

    [Fact]
    public async Task Group_view_menu_offers_rename_ungroup_rebaseline_and_reset_layout()
    {
        var harness = CreateHarness(enableArchDag: true);
        using var vm = harness.ViewModel;
        await vm.RefreshWithSymbolMapAsync(CreateGroupedSymbolMap());
        ArchEditRequest? editRequested = null;
        vm.EditRequested += r => editRequested = r;

        vm.OpenGroup("grp:core");
        // ⋯ acts on the view as drawn; the shown group's own actions are in the overview inspector.
        Assert.Equal(new[] { "Show uncommitted changes", "Copy as Markdown", "Sort" }, Labels(vm.MenuActions));
        Assert.Equal(new[] { "Rename group…", "Ungroup" }, vm.Inspector.Actions.Select(a => a.Label).TakeLast(2));
        Assert.True(vm.Inspector.Actions.Single(a => a.Label == "Ungroup").IsDestructive);
        vm.Inspector.Actions.Single(a => a.Label == "Rename group…").Command.Execute(null);
        // The opened group is no card: a popup or dialog edits it, and its save renames the group.
        Assert.Equal(("Rename group", (string?)null), (editRequested!.Heading, editRequested.InlineNodeId));
        editRequested.Commit("  Core group  ", "the core");
        Assert.Equal(("Core group", "the core"), (vm.CurrentArchitecture!.SubsystemGroups!.Single(g => g.Id == "grp:core").Title,
            vm.CurrentArchitecture.SubsystemGroups!.Single(g => g.Id == "grp:core").Summary));

        vm.Inspector.Actions.Single(a => a.Label == "Ungroup").Command.Execute(null);
        Assert.True(vm.IsLevel0);
        Assert.Equal(2, vm.CurrentArchitecture!.SubsystemGroups!.Count);
    }

    [Fact]
    public async Task A_moved_outside_card_of_an_opened_group_keeps_its_place_until_Sort()
    {
        var harness = CreateHarness(enableArchDag: true);
        using var vm = harness.ViewModel;
        await vm.RefreshWithSymbolMapAsync(CreateGroupedSymbolMap());

        vm.OpenGroup("grp:core");
        var portals = vm.ArchitectureGraph!.Vertices.OfType<ArchPortalVertex>().ToList();
        Assert.NotEmpty(portals);
        string movedId = portals[0].NodeId;
        var placedBefore = portals.ToDictionary(p => p.NodeId, p => (p.SavedX, p.SavedY));

        vm.SaveNodePosition(movedId, 1234.5, 678.9);
        var saved = vm.CurrentArchitecture!.SubsystemGroups!.Single(g => g.Id == "grp:core").OutsidePositions!;
        Assert.Equal(new ArchOutsideCardPosition(movedId, 1234.5, 678.9), Assert.Single(saved));

        // Leaving the group and opening it again (what zooming out and in does) draws it anew: the moved card stays.
        vm.GoUp();
        vm.OpenGroup("grp:core");
        var redrawn = vm.ArchitectureGraph!.Vertices.OfType<ArchPortalVertex>().ToDictionary(p => p.NodeId, p => (p.SavedX, p.SavedY));
        Assert.Equal((1234.5, 678.9), (redrawn[movedId].SavedX!.Value, redrawn[movedId].SavedY!.Value));
        // The cards not moved are still placed by the layout, as before.
        foreach (var (id, place) in placedBefore.Where(p => p.Key != movedId)) Assert.Equal(place, redrawn[id]);

        // Another group keeps nothing of it.
        Assert.All(vm.CurrentArchitecture!.SubsystemGroups!.Where(g => g.Id != "grp:core"), g => Assert.Null(g.OutsidePositions));

        // Sort in the group lays its outside cards out again and forgets where they were put.
        vm.ResetLayout();
        Assert.Null(vm.CurrentArchitecture!.SubsystemGroups!.Single(g => g.Id == "grp:core").OutsidePositions);
        var sorted = vm.ArchitectureGraph!.Vertices.OfType<ArchPortalVertex>().Single(p => p.NodeId == movedId);
        Assert.NotEqual((1234.5, 678.9), (sorted.SavedX ?? 0, sorted.SavedY ?? 0));
    }

    [Fact]
    public async Task Primary_action_on_a_crowded_Level0_is_Group_projects_and_disappears_once_grouped()
    {
        var harness = CreateHarness(enableArchDag: true);
        using var vm = harness.ViewModel;
        await vm.RefreshWithSymbolMapAsync(CreateGroupedSymbolMap());
        Assert.Null(vm.PrimaryAction); // the first load grouped them

        foreach (var g in vm.CurrentArchitecture!.SubsystemGroups!.ToList()) vm.Ungroup(g.Id);

        var action = vm.PrimaryAction!;
        Assert.Equal("Auto-group", action.Label);
        Assert.False(action.IsPaid);
        Assert.StartsWith("Next: Auto-group", vm.Inspector.Details.Last());

        action.Command.Execute(null);
        Assert.Equal(3, vm.CurrentArchitecture!.SubsystemGroups!.Count);
        Assert.Null(vm.PrimaryAction);
    }

    [Fact]
    public async Task Paid_primary_actions_name_the_estimate_and_the_prompt_bar_profile_and_send_nothing_until_clicked()
    {
        var calls = new List<string>();
        var map = CreateSampleSymbolMap();

        // An unmapped flow: Map flow, as the primary action and the empty state's action, next to the free Files view.
        var harness = CreateHarness(enableArchDag: true, extraction: ExtractionReplying(calls, ClassAnchoredCoreFlow), profile: TestProfile);
        using (var vm = harness.ViewModel)
        {
            await vm.RefreshWithSymbolMapAsync(map);
            string coreId = ArchSubsystemMembership.For(vm.CurrentArchitecture!, map).OwnerOf("src/Core/Engine.cs")!;

            vm.OpenFlow(coreId);
            Assert.True(vm.IsLevel1);
            Assert.Equal("Flow not mapped yet", vm.ViewCaptionText);
            var map1 = vm.PrimaryAction!;
            Assert.Matches(@"^Map flow \(~[\d.]+k? tok\)$", map1.Label);
            // The model is named once, in the tooltip, with the estimate in full.
            Assert.Matches(@"About [\d,]+ tokens, sent to TestProfile\.$", map1.ToolTip);
            Assert.True(map1.IsPaid);
            Assert.Equal("This project's flow isn't mapped yet", vm.EmptyStateTitle);
            Assert.Equal(map1.Label, vm.EmptyStateAction!.Label);
            Assert.Equal("Files view", vm.EmptyStateSecondaryAction!.Label);
            Assert.Contains(Labels(vm.GetNodeActions(coreId)), l => l.StartsWith("Map flow (~", StringComparison.Ordinal));

            vm.EmptyStateSecondaryAction.Command.Execute(null);
            Assert.True(vm.IsStructuralView);
            Assert.Equal(map1.Label, vm.PrimaryAction!.Label); // Files view of an unmapped subsystem: same offer
            Assert.Empty(calls);
        }

        // A drifted flow: Update N steps.
        var (repo, coreSeed) = await SeedAsync(map, (record, coreId) => WithLevel1(record, coreId, new ArchLevel1Graph(
            coreId,
            new[]
            {
                new ArchStepNode("step:sub:src/core:gone", coreId, "Gone", "Calls a method that was deleted.", ArchStepKind.Step,
                    new[] { new ArchAnchor("src/Core/Engine.cs", "Engine.Gone", "method", string.Empty, HashVersion: ArchSymbolUtilities.CurrentHashVersion) })
            },
            Array.Empty<ArchStepEdge>())));
        var drifted = CreateHarness(enableArchDag: true, repo: repo, extraction: ExtractionReplying(calls, ClassAnchoredCoreFlow), profile: TestProfile);
        using (var vm = drifted.ViewModel)
        {
            await vm.RefreshWithSymbolMapAsync(map);

            // Slim cards: one status badge.
            var coreCard = vm.ArchitectureGraph!.Vertices.OfType<ArchSubsystemVertex>().Single(v => v.NodeId == coreSeed);
            Assert.Equal(ArchStatusBadgeKind.Broken, coreCard.StatusBadgeKind);
            Assert.Equal("1 stale", coreCard.StatusBadgeText);
            Assert.Equal("1 file · 1 step", coreCard.CardMetaText);

            vm.ZoomInSubsystem(coreSeed);
            var update = vm.PrimaryAction!;
            Assert.Matches(@"^Update 1 step \(~[\d.]+k? tok\)$", update.Label);
            Assert.True(update.IsPaid);
            var drift = Assert.Single(vm.Issues, i => i.Kind == ArchIssueKind.Drift);
            Assert.Equal(update.Label, Assert.Single(drift.Actions).Label);

            var step = Assert.Single(vm.ArchitectureGraph!.Vertices.OfType<ArchStepVertex>());
            Assert.Equal(ArchStatusBadgeKind.Broken, step.StatusBadgeKind);
            // The card shows the step's weight; anchors and files are in its tooltip.
            Assert.Equal("8 lines", step.CardMetaText);
            Assert.Contains(step.CardTip.SafeFacts, f => f.Label == "Size" && f.Value == "1 anchor · 1 file · 8 lines");
            vm.SelectNode(step.NodeId);
            Assert.Contains(vm.Inspector.Actions, a => a.Label == update.Label && a.IsPaid);
            Assert.Empty(calls);
        }
    }

    [Fact]
    public async Task Issues_fold_the_old_banners_and_only_git_notices_offer_Re_sync()
    {
        var map = CreateSampleSymbolMap();
        string? orchId = null;
        var (repo, coreId) = await SeedAsync(map, (record, core) =>
        {
            orchId = ArchSubsystemMembership.For(record, map).OwnerOf("src/Orchestration/Runner.cs");
            var mapped = WithLevel1(record, core, new ArchLevel1Graph(
                core,
                new[]
                {
                    new ArchStepNode("step:sub:src/core:gone", core, "Gone", "Deleted.", ArchStepKind.Step,
                        new[] { new ArchAnchor("src/Core/Engine.cs", "Engine.Gone", "method", string.Empty, HashVersion: ArchSymbolUtilities.CurrentHashVersion) })
                },
                Array.Empty<ArchStepEdge>(),
                SyncedBranch: "feature"));
            // An avoid rule the code breaks: Orchestration → Core.
            return mapped with { ForbiddenLevel0Edges = new[] { ArchForbiddenEdges.Key(orchId!, core) } };
        });

        var harness = CreateHarness(enableArchDag: true, git: new FakeWorkspaceGit { HeadSha = "0123456789abcdef", Branch = "main" }, repo: repo);
        using var vm = harness.ViewModel;
        await vm.RefreshWithSymbolMapAsync(map);

        var git = Assert.Single(vm.Issues, i => i.Kind == ArchIssueKind.GitBaseline);
        Assert.Contains("'feature'", git.Text);
        Assert.Equal("Refresh", Assert.Single(git.Actions).Label);

        // Every other dependency is allowed, so the ruled one is the only Level 0 hint: nothing to allow, only lift the rule.
        Assert.DoesNotContain(vm.Issues, i => i.Kind == ArchIssueKind.Divergence);
        var violation = Assert.Single(vm.Issues, i => i.Kind == ArchIssueKind.ForbiddenViolation);
        Assert.Equal(orchId, violation.NodeId);
        Assert.Equal(new[] { "Remove rule", "Open in editor" }, Labels(violation.Actions));

        var drift = Assert.Single(vm.Issues, i => i.Kind == ArchIssueKind.Drift);
        Assert.Contains("1 stale", drift.Text);
        Assert.Equal("Open flow", Assert.Single(drift.Actions).Label);

        Assert.All(vm.Issues.Where(i => i.Kind != ArchIssueKind.GitBaseline),
            i => Assert.DoesNotContain(i.Actions, a => a.Label == "Refresh"));
        Assert.Equal(3, vm.IssueCount);
        Assert.Equal("3 hints", vm.IssuesChipText);
        Assert.Contains(vm.Inspector.Details, d => d.StartsWith("3 hints:", StringComparison.Ordinal));

        // A rule nothing violates is listed with Remove rule, which removes it.
        vm.ForbidEdge(coreId, orchId!);
        await vm.RefreshWithSymbolMapAsync(map);
        var rule = Assert.Single(vm.Issues, i => i.Kind == ArchIssueKind.ForbiddenRule);
        Assert.Contains("should not depend on", rule.Text);
        Assert.Equal("Remove rule", Assert.Single(rule.Actions).Label);
        rule.Actions[0].Command.Execute(null);
        await vm.PendingReevaluation.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.DoesNotContain(vm.Issues, i => i.Kind == ArchIssueKind.ForbiddenRule);

        // The old banner properties keep working.
        Assert.True(vm.HasGitBaselineNotice);
        Assert.True(vm.CanResyncBaseline);
        Assert.True(vm.HasDivergences);
    }

    [Fact]
    public async Task Selection_drives_the_inspector_for_groups_subsystems_steps_and_the_overview()
    {
        var harness = CreateHarness(enableArchDag: true);
        using var vm = harness.ViewModel;
        await vm.RefreshWithSymbolMapAsync(CreateGroupedSymbolMap());

        vm.SelectNode("grp:core");
        var inspector = vm.Inspector;
        Assert.Equal("Group", inspector.KindLabel);
        Assert.Equal("Core", inspector.Title);
        Assert.Equal("3 projects · auto-grouped", inspector.Subtitle);
        Assert.Equal(new[] { "Open group", "Pin as scope", "Rename / edit note…", "Ungroup" }, Labels(inspector.Actions));
        Assert.Equal(Labels(inspector.Actions), Labels(vm.GetNodeActions("grp:core")));
        Assert.Equal(new[] { "Acme.Core.A", "Acme.Core.B", "Acme.Core.C" }, inspector.Members.Select(m => m.Label).ToArray());
        Assert.True(vm.ArchitectureGraph!.Vertices.OfType<ArchGroupVertex>().Single(g => g.NodeId == "grp:core").IsSelected);
        Assert.Equal("3 projects", vm.ArchitectureGraph.Vertices.OfType<ArchGroupVertex>().Single(g => g.NodeId == "grp:core").CardMetaText);

        // A redraw keeps the selection on the new card.
        vm.RefreshOverlaysAndStagingChips();
        Assert.Equal("grp:core", vm.SelectedNodeId);
        Assert.True(vm.ArchitectureGraph!.Vertices.OfType<ArchGroupVertex>().Single(g => g.NodeId == "grp:core").IsSelected);

        // Pin from the inspector; the label flips.
        inspector.Actions.Single(a => a.Label == "Pin as scope").Command.Execute(null);
        Assert.Equal(3, vm.CurrentArchitecture!.SelectedNodeIds!.Count);
        Assert.Contains(vm.Inspector.Actions, a => a.Label == "Unpin scope");

        // A member link opens it; the group is not drawn there, so the inspector shows the overview.
        vm.Inspector.Members[0].Command!.Execute(null);
        Assert.True(vm.IsStructuralView);
        Assert.Null(vm.SelectedNodeId);
        Assert.Equal("Overview", vm.Inspector.KindLabel);
        Assert.Equal("Acme.Core.A", vm.Inspector.Title);
        Assert.StartsWith("Next:", vm.Inspector.Details.Last());

        // A file of the Files view.
        var file = Assert.Single(vm.ArchitectureGraph!.Vertices.OfType<ArchStructuralFileVertex>());
        vm.SelectNode(file.NodeId);
        Assert.Equal("File", vm.Inspector.KindLabel);
        Assert.Equal("Open in editor", Assert.Single(vm.Inspector.Actions).Label);
        vm.SelectNode(null);
        Assert.Equal("Overview", vm.Inspector.KindLabel);
    }

    [Fact]
    public async Task Subsystem_and_step_inspectors_list_only_the_actions_that_apply()
    {
        var (repo, coreId) = await SeedRepoWithEngineStepAsync();
        var harness = CreateHarness(enableArchDag: true, repo: repo);
        using var vm = harness.ViewModel;
        var map = CreateSampleSymbolMap();
        await vm.RefreshWithSymbolMapAsync(map);
        string orchId = ArchSubsystemMembership.For(vm.CurrentArchitecture!, map).OwnerOf("src/Orchestration/Runner.cs")!;
        string? asked = null;
        vm.QuickAskNodeRequested += id => asked = id;

        // Overview first.
        Assert.Equal("Overview", vm.Inspector.KindLabel);
        Assert.Equal("FakeRepo", vm.Inspector.Title);
        Assert.Contains("2 projects · 1 foundation · 1 test suite", vm.Inspector.Details);
        Assert.Contains("No hints", vm.Inspector.Details);

        // An unmapped project on Level 0.
        vm.SelectNode(orchId);
        var sub = vm.Inspector;
        Assert.Equal("Project", sub.KindLabel);
        Assert.StartsWith("Project · 1 file", sub.Subtitle);
        Assert.Contains("Flow: not mapped yet", sub.Details);
        Assert.Equal(
            new[] { "Open files", "Pin as scope", "Plan here…", "Task here…", "Ask about it", "Map focus…", "Edit note…", "Group with…", "Move to Foundations" },
            Labels(sub.Actions)); // no Map flow without an extraction service, no Open flow while unmapped, no Connect; Avoid… is in Rules
        // By section, in one order for every inspector; editing, Avoid… and the rarely used Map focus… fold under More.
        Assert.Equal(new[] { "Go", "Next run" }, sub.ActionGroups.Select(g => g.Title));
        Assert.Equal(new[] { "Map focus…", "Edit note…", "Group with…", "Move to Foundations", "Avoid…" }, Labels(sub.MoreActions));
        Assert.NotNull(sub.AddRuleAction);
        Assert.Empty(sub.Rules);
        Assert.False(sub.HasRules); // no "Dependencies to avoid" heading without a rule
        // The right-click menu keeps every action in its section, Avoid… included.
        Assert.Contains(vm.GetNodeActions(orchId), a => a.Label == "Edit note…" && a.EffectiveSection == ArchActionSection.Edit);

        // The mapped project offers its flow.
        vm.SelectNode(coreId);
        Assert.Equal("Open flow", vm.Inspector.Actions[0].Label);
        Assert.Contains(vm.Inspector.Details, d => d.StartsWith("Flow: 1 step", StringComparison.Ordinal));

        // A step: anchors to locate, no Update while clean, no Connect.
        vm.ZoomInSubsystem(coreId);
        vm.SelectNode("step:sub:src/core:engine");
        var step = vm.Inspector;
        Assert.Equal("Step", step.KindLabel);
        Assert.EndsWith(vm.CurrentArchitecture!.Subsystems.Single(s => s.Id == coreId).Title, step.Subtitle);
        Assert.Equal("Engine.cs : Engine.Run", Assert.Single(step.Members).Label);
        Assert.Equal(new[] { "Open in editor", "Open its files", "Pin as scope", "Plan here…", "Task here…", "Ask about it", "Edit note…" }, Labels(step.Actions));
        step.Actions.Single(a => a.Label == "Ask about it").Command.Execute(null);
        Assert.Equal("step:sub:src/core:engine", asked);
        Assert.Empty(vm.Inspector.Rules);
    }

    [Fact]
    public async Task Pick_mode_completes_on_select_cancels_on_Esc_and_picking_the_source_ends_it()
    {
        var harness = CreateHarness(enableArchDag: true);
        using var vm = harness.ViewModel;
        var map = CreateSampleSymbolMap();
        await vm.RefreshWithSymbolMapAsync(map);
        var membership = ArchSubsystemMembership.For(vm.CurrentArchitecture!, map);
        string coreId = membership.OwnerOf("src/Core/Engine.cs")!;
        string orchId = membership.OwnerOf("src/Orchestration/Runner.cs")!;
        string orchTitle = vm.CurrentArchitecture!.Subsystems.Single(s => s.Id == orchId).Title;

        // Forbid… from the inspector, completed by selecting the target.
        vm.SelectNode(orchId);
        // Avoid… shows once, in the Rules section (not also in the action list).
        Assert.DoesNotContain(vm.Inspector.Actions, a => a.Label == "Avoid…");
        Assert.Equal("Avoid…", vm.Inspector.AddRuleAction?.Label);
        Assert.Contains(vm.GetNodeActions(orchId), a => a.Label == "Avoid…");
        vm.Inspector.AddRuleAction!.Command.Execute(null);
        Assert.True(vm.IsPickMode);
        Assert.Equal($"Pick the project {orchTitle} should not depend on · Esc to cancel", vm.PickModeText);
        Assert.True(vm.CancelPickCommand.CanExecute(null));

        vm.SelectNode(coreId);
        Assert.False(vm.IsPickMode);
        Assert.Equal(string.Empty, vm.PickModeText);
        Assert.True(ArchForbiddenEdges.IsForbidden(vm.CurrentArchitecture, orchId, coreId));
        Assert.Equal(coreId, vm.SelectedNodeId);
        var rule = Assert.Single(vm.Inspector.Rules);
        Assert.Equal("Remove rule", rule.RemoveAction.Label);

        // Connect… is gone: a project's dependencies come from the code.
        Assert.DoesNotContain(vm.Inspector.Actions, a => a.Label == "Connect…");

        // Group with… then Esc: nothing changes.
        var before = vm.CurrentArchitecture;
        vm.Inspector.Actions.Single(a => a.Label == "Group with…").Command.Execute(null);
        Assert.True(vm.IsPickMode);
        vm.CancelPickCommand.Execute(null);
        Assert.False(vm.IsPickMode);
        Assert.Equal(string.Empty, vm.PickModeText);
        Assert.Same(before, vm.CurrentArchitecture);

        // Picking the source itself ends the pick and adds nothing.
        vm.BeginForbid(coreId);
        Assert.True(vm.IsPickMode);
        vm.SelectNode(coreId);
        Assert.False(vm.IsPickMode);
        Assert.Same(before, vm.CurrentArchitecture);
    }

    [Fact]
    public async Task First_load_auto_groups_once_and_never_again_for_that_record()
    {
        var repo = new SpyArchRepo();
        var harness = CreateHarness(enableArchDag: true, repo: repo);
        using (var vm = harness.ViewModel)
        {
            await vm.RefreshWithSymbolMapAsync(CreateGroupedSymbolMap());
            Assert.Equal(3, vm.CurrentArchitecture!.SubsystemGroups!.Count);
            Assert.True(vm.CurrentArchitecture.AutoGroupDone);
            Assert.Equal("Grouped 9 projects into 3 groups · Ungroup any group to undo", vm.StatusMessage);

            foreach (var g in vm.CurrentArchitecture.SubsystemGroups!.ToList()) vm.Ungroup(g.Id);
            await vm.RefreshWithSymbolMapAsync(CreateGroupedSymbolMap());
            Assert.Empty(vm.CurrentArchitecture!.SubsystemGroups!);
            Assert.True(vm.CurrentArchitecture.AutoGroupDone);
            await vm.FlushPendingSavesAsync();
        }

        // A new tab on the saved record does not group it again; it offers Group projects instead.
        var reopened = CreateHarness(enableArchDag: true, repo: repo);
        using (var vm = reopened.ViewModel)
        {
            await vm.RefreshWithSymbolMapAsync(CreateGroupedSymbolMap());
            Assert.Empty(vm.CurrentArchitecture!.SubsystemGroups!);
            Assert.Equal("Auto-group", vm.PrimaryAction!.Label);
        }

        // A small workspace is left alone.
        var small = CreateHarness(enableArchDag: true);
        using (var vm = small.ViewModel)
        {
            await vm.RefreshWithSymbolMapAsync(CreateSampleSymbolMap());
            Assert.Null(vm.CurrentArchitecture!.SubsystemGroups);
            Assert.False(vm.CurrentArchitecture.AutoGroupDone);
        }
    }

    [Fact]
    public async Task Empty_states_cover_a_tab_that_never_loaded_and_the_feature_off()
    {
        using (var vm = CreateHarness(enableArchDag: true).ViewModel)
        {
            Assert.Equal("No map yet", vm.EmptyStateTitle);
            Assert.Equal("Build map", vm.EmptyStateAction!.Label);
            Assert.Equal("Overview", vm.Inspector.KindLabel);
            Assert.Empty(vm.Issues);
            Assert.Empty(vm.MenuActions);
        }

        using (var off = CreateHarness(enableArchDag: false).ViewModel)
        {
            await off.RefreshWithSymbolMapAsync(CreateSampleSymbolMap());
            Assert.Equal("Architecture map is off", off.EmptyStateTitle);
            Assert.Null(off.EmptyStateAction);
            Assert.Empty(off.Breadcrumb);
            off.SelectNode("anything");
            Assert.Null(off.SelectedNodeId);
            Assert.Empty(off.GetNodeActions("anything"));
        }

        // A filter that hides everything offers Show all.
        using (var vm = CreateHarness(enableArchDag: true).ViewModel)
        {
            await vm.RefreshWithSymbolMapAsync(CreateSampleSymbolMap());
            vm.SetFilterTask();
            Assert.Equal("Nothing to show with this filter", vm.EmptyStateTitle);
            vm.EmptyStateAction!.Command.Execute(null);
            Assert.True(vm.IsFilterAll);
            Assert.Null(vm.EmptyStateTitle);
        }
    }

    // ------------------------------------------------------------------ The three review fixes

    [Fact]
    public async Task A_refresh_cancelled_by_a_newer_one_does_not_clear_the_busy_flag()
    {
        var firstGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var git = new FakeWorkspaceGit
        {
            Branch = "main",
            OnGetHeadShaAsync = async (call, _, _) =>
            {
                if (call == 1)
                {
                    firstEntered.TrySetResult();
                    await firstGate.Task;
                }
                else if (call == 2)
                {
                    secondEntered.TrySetResult();
                    await secondGate.Task;
                }
                return "0123456789abcdef";
            }
        };
        var harness = CreateHarness(enableArchDag: true, git: git);
        using var vm = harness.ViewModel;
        var map = CreateSampleSymbolMap();

        var first = vm.RefreshWithSymbolMapAsync(map);
        await firstEntered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var second = vm.RefreshWithSymbolMapAsync(map); // cancels the first
        await secondEntered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(vm.IsBusy);

        firstGate.SetResult();
        await first.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(vm.IsBusy); // the newer refresh still runs

        secondGate.SetResult();
        await second.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.False(vm.IsBusy);
        Assert.NotNull(vm.CurrentArchitecture);
    }

    [Fact]
    public async Task Map_flow_evicts_the_old_exact_edges_while_a_layout_edit_keeps_them()
    {
        var (repo, coreId) = await SeedRepoWithEngineStepAsync();
        var calls = new List<string>();
        var harness = CreateHarness(enableArchDag: true, repo: repo, extraction: ExtractionReplying(calls, ClassAnchoredCoreFlow), profile: TestProfile);
        using var vm = harness.ViewModel;
        await vm.RefreshWithSymbolMapAsync(CreateSampleSymbolMap());

        var edge = new ArchSymbolCallEdge("src/Core/Engine.cs", "Engine.Run", "src/Core/Engine.cs", "Engine.Run", 4);
        vm.CacheExactCallEdges(coreId, new[] { edge });
        vm.SaveNodePosition("step:sub:src/core:engine", 10, 20);
        Assert.True(vm.CollectCachedExactEdges().ContainsKey(coreId));

        await vm.MapLevel1Async(coreId);

        Assert.Single(calls);
        var anchors = vm.CurrentArchitecture!.Subsystems.Single(s => s.Id == coreId).Level1Graph!.Steps
            .SelectMany(s => s.SafeAnchors).Select(a => a.SymbolPath).ToList();
        Assert.Contains("Engine", anchors);
        Assert.False(vm.CollectCachedExactEdges().ContainsKey(coreId));
    }

    [Fact]
    public async Task A_stored_map_missing_a_code_dependency_draws_it_on_load_without_a_hint()
    {
        // A record saved under the old approved-snapshot rules, whose edges miss what the code references now.
        var map = CreateSampleSymbolMap();
        var (repo, coreId) = await SeedAsync(map, (record, _) => record with { SubsystemEdges = Array.Empty<ArchSubsystemEdge>() });
        var harness = CreateHarness(enableArchDag: true, repo: repo);
        using var vm = harness.ViewModel;
        await vm.RefreshWithSymbolMapAsync(map);
        string orchId = ArchSubsystemMembership.For(vm.CurrentArchitecture!, map).OwnerOf("src/Orchestration/Runner.cs")!;

        Assert.Contains(vm.CurrentArchitecture!.SubsystemEdges, e => e.SourceId == orchId && e.TargetId == coreId);
        Assert.Empty(vm.ActiveDivergences);
        Assert.DoesNotContain(vm.Issues, i => i.Kind is ArchIssueKind.Divergence or ArchIssueKind.NewDependency);
    }

    // ------------------------------------------------------------------ Helpers

    /// <summary>A Core flow anchored on the Engine class (not its Run method), so the anchors differ from the seeded flow.</summary>
    private const string ClassAnchoredCoreFlow = """
        {"steps":[{"id":"step:sub:src/core:engine-type","title":"Engine","behaviorSummary":"Holds the engine.","kind":"Step",
          "anchors":[{"relativeFilePath":"src/Core/Engine.cs","symbolPath":"Engine"}]}],"edges":[],"portals":[]}
        """;

    [Fact]
    public async Task Level1_unmapped_call_edges_show_only_for_the_selected_step()
    {
        var map = new WorkspaceSymbolMapPayload(new[]
        {
            new FileSymbolOutline("src/Core/Map/MapGraph.cs", new[]
            {
                new OutlineSymbol("MapGraph", "class", 1, 40, new[] { new OutlineSymbol("Weave()", "method", 3, 20) })
            }),
            new FileSymbolOutline("src/Core/Run/RunManager.cs", new[]
            {
                new OutlineSymbol("RunManager", "class", 1, 60, new[]
                {
                    new OutlineSymbol("Start()", "method", 3, 10),
                    new OutlineSymbol("Rebuild(MapGraph graph)", "method", 12, 30)
                })
            })
        });
        ArchStepNode Step(string id, string core, string file, string symbol) =>
            new(id, core, id, "b", ArchStepKind.Step, new[] { new ArchAnchor(file, symbol, "method", string.Empty) });
        var (repo, coreId) = await SeedAsync(map, (record, core) => WithLevel1(record, core, new ArchLevel1Graph(
            core,
            new[]
            {
                Step("weave", core, "src/Core/Map/MapGraph.cs", "MapGraph.Weave"),
                Step("rebuild", core, "src/Core/Run/RunManager.cs", "RunManager.Rebuild"),
                Step("start", core, "src/Core/Run/RunManager.cs", "RunManager.Start")
            },
            new[] { new ArchStepEdge("e1", "start", "rebuild") })));
        var harness = CreateHarness(enableArchDag: true, repo: repo);
        using var vm = harness.ViewModel;
        string Sid(string id) => WonderBuild.Architecture.Level1.ArchStepIds.For(coreId, id);
        await vm.RefreshWithSymbolMapAsync(map);

        // Map flow running for Core: its card is flagged (Godot draws the spell, WPF the mapping row).
        var coreCard = vm.ArchitectureGraph!.Vertices.OfType<ArchSubsystemVertex>().Single(v => v.NodeId == coreId);
        vm.MappingSubsystemId = coreId;
        Assert.True(coreCard.IsMapping);
        vm.MappingSubsystemId = null;
        Assert.False(coreCard.IsMapping);

        vm.ZoomInSubsystem(coreId);
        // The flow is laid out on first open (the canvas Sort layout) and every step has a position to keep.
        Assert.All(vm.ArchitectureGraph!.Vertices.OfType<ArchStepVertex>(), v => Assert.True(v.SavedX.HasValue && v.SavedY.HasValue));
        var divergence = vm.ArchitectureGraph!.Edges.OfType<StagingEdge>().Single(e => e.Kind == StagingEdgeKind.Divergence);
        Assert.True(divergence.IsHidden);
        Assert.Contains(vm.Issues, i => i.Kind == ArchIssueKind.Divergence && i.NodeId == Sid("rebuild"));

        vm.SelectNode(Sid("weave"));   // the target end shows it too
        Assert.False(divergence.IsHidden);
        vm.SelectNode(Sid("start"));   // a step it does not touch
        Assert.True(divergence.IsHidden);
        vm.SelectNode(null);
        Assert.True(divergence.IsHidden);

        // Level 2: the Inspector lists what the step's code uses, and double-click zooms into its files.
        vm.SelectNode(Sid("rebuild"));
        var uses = Assert.Single(vm.Inspector.Sections, s => s.Title == "Uses");
        Assert.Equal("MapGraph", Assert.Single(uses.Links).Label);

        vm.OpenNode(Sid("rebuild"));
        Assert.True(vm.IsStructuralView);
        Assert.Equal("rebuild", vm.Breadcrumb[^1].Label);
        var files = vm.ArchitectureGraph!.Vertices.OfType<ArchStructuralFileVertex>().ToDictionary(f => f.RelativeFilePath);
        Assert.Equal(ArchStatusBadgeKind.StepCode, files["src/Core/Run/RunManager.cs"].StatusBadgeKind);
        Assert.Equal(0.6, files["src/Core/Map/MapGraph.cs"].CardOpacity);   // a neighbour, dimmed

        vm.GoUp();
        Assert.True(vm.IsLevel1);
        Assert.Equal(Sid("rebuild"), vm.SelectedNodeId);
    }

    [Fact]
    public async Task An_empty_file_list_from_the_editor_keeps_the_stored_map_and_saves_nothing()
    {
        var map = new WorkspaceSymbolMapPayload(new[]
        {
            new FileSymbolOutline("src/Core/Engine.cs", new[] { new OutlineSymbol("Engine", "class", 1, 30) })
        });
        var (repo, coreId) = await SeedAsync(map, (record, core) => WithLevel1(record, core, new ArchLevel1Graph(
            core, new[] { new ArchStepNode("step:sub:src/core:run", core, "Run", "Runs.") }, Array.Empty<ArchStepEdge>())));
        int savesBefore = repo.SaveCalls;

        var harness = CreateHarness(enableArchDag: true, repo: repo);
        using var vm = harness.ViewModel;
        await vm.RefreshWithSymbolMapAsync(new WorkspaceSymbolMapPayload(Array.Empty<FileSymbolOutline>()));
        await vm.FlushPendingSavesAsync();

        var core = Assert.Single(vm.CurrentArchitecture!.Subsystems, s => s.Id == coreId);
        Assert.NotNull(core.Level1Graph);                 // the stored map is shown
        Assert.Equal(savesBefore, repo.SaveCalls);         // and nothing was saved over it
        Assert.StartsWith("Waiting for the editor", vm.StatusMessage);
    }

    [Fact]
    public async Task A_folder_the_editor_found_no_source_file_in_drops_its_projects_but_keeps_mapped_flows()
    {
        var map = new WorkspaceSymbolMapPayload(new[]
        {
            new FileSymbolOutline("src/Core/Engine.cs", new[] { new OutlineSymbol("Engine", "class", 1, 30) }),
            new FileSymbolOutline("src/Ui/Main.cs", new[] { new OutlineSymbol("Main", "class", 1, 30) })
        });
        var (repo, coreId) = await SeedAsync(map, (record, core) => WithLevel1(record, core, new ArchLevel1Graph(
            core, new[] { new ArchStepNode("step:sub:src/core:run", core, "Run", "Runs.") }, Array.Empty<ArchStepEdge>())));

        var harness = CreateHarness(enableArchDag: true, repo: repo);
        using var vm = harness.ViewModel;
        await vm.RefreshWithSymbolMapAsync(map);
        Assert.Equal(2, vm.CurrentArchitecture!.Subsystems.Count);

        // A folder is open and the editor counted no source file in it: the workspace really is empty.
        await vm.RefreshWithSymbolMapAsync(new WorkspaceSymbolMapPayload(Array.Empty<FileSymbolOutline>(),
            WorkspaceRoot: harness.Bridge.WorkspaceRootPath, MatchedFileCount: 0));
        await vm.FlushPendingSavesAsync();

        var left = Assert.Single(vm.CurrentArchitecture!.Subsystems);
        Assert.Equal(coreId, left.Id);                         // the mapped flow stays
        Assert.NotNull(left.Level1Graph);
        Assert.DoesNotContain("Waiting for the editor", vm.StatusMessage ?? string.Empty);
    }

    [Fact]
    public async Task A_flow_saved_under_older_layout_rules_is_laid_out_again_once_then_keeps_drags()
    {
        var map = CreateSampleSymbolMap();
        var (repo, coreId) = await SeedAsync(map, (record, core) => WithLevel1(record, core, new ArchLevel1Graph(
            core,
            new[]
            {
                new ArchStepNode("step:sub:src/core:a", core, "A", "a", SavedX: 0, SavedY: 0),
                new ArchStepNode("step:sub:src/core:b", core, "B", "b", SavedX: 1000, SavedY: 0)   // the old, wide spacing
            },
            new[] { new ArchStepEdge(Id: "edge:a->b", SourceStepId: "step:sub:src/core:a", TargetStepId: "step:sub:src/core:b") })));

        using (var vm = CreateHarness(enableArchDag: true, repo: repo).ViewModel)
        {
            await vm.RefreshWithSymbolMapAsync(map);
            vm.ZoomInSubsystem(coreId);
            await vm.FlushPendingSavesAsync();

            var flow = vm.CurrentArchitecture!.Subsystems.Single(s => s.Id == coreId).Level1Graph!;
            Assert.Equal(1, flow.LayoutVersion);
            double gap = flow.Steps.Single(s => s.Id == "step:sub:src/core:b").SavedX!.Value - flow.Steps.Single(s => s.Id == "step:sub:src/core:a").SavedX!.Value;
            Assert.Equal(ArchLevel1Layout.StepCardWidth + WonderBuild.Presentation.Staging.Common.StagingDagLayoutCalculator.LeftToRightLayerGap, gap, 1);

            vm.SaveNodePosition("step:sub:src/core:b", 2000, 0);   // a drag after the re-layout
            await vm.FlushPendingSavesAsync();
        }

        using var reopened = CreateHarness(enableArchDag: true, repo: repo).ViewModel;
        await reopened.RefreshWithSymbolMapAsync(map);
        reopened.ZoomInSubsystem(coreId);
        Assert.Equal(2000, reopened.CurrentArchitecture!.Subsystems.Single(s => s.Id == coreId).Level1Graph!.Steps.Single(s => s.Id == "step:sub:src/core:b").SavedX);
    }

    [Fact]
    public async Task With_no_saved_map_an_empty_file_list_waits_without_offering_a_button()
    {
        var harness = CreateHarness(enableArchDag: true);
        using var vm = harness.ViewModel;

        await vm.RefreshWithSymbolMapAsync(new WorkspaceSymbolMapPayload(Array.Empty<FileSymbolOutline>()));

        Assert.Equal("Waiting for the editor…", vm.EmptyStateTitle);
        Assert.Null(vm.EmptyStateAction);                  // nothing to click while the editor is starting

        await vm.RefreshWithSymbolMapAsync(CreateSampleSymbolMap());
        Assert.False(vm.HasEmptyState && vm.EmptyStateTitle == "Waiting for the editor…");
    }

    [Fact]
    public async Task Before_the_editor_names_the_workspace_the_saved_map_is_found_by_its_root()
    {
        const string root = "C:/Repo";
        string key = WorkspaceInfoPayload.ComputeWorkspaceKey(root)!;
        var repo = new SpyArchRepo();
        await repo.SaveArchitectureAsync(new WorkspaceArchitectureRecord(key, root, new[]
        {
            new ArchSubsystemNode("sub:core", "Core", "Domain", new[] { "src/Core/**" }, "src/Core",
                Level1Graph: new ArchLevel1Graph("sub:core", new[] { new ArchStepNode("step:sub:core:run", "sub:core", "Run", "Runs.") }, Array.Empty<ArchStepEdge>()))
        }, Array.Empty<ArchSubsystemEdge>()));
        var harness = CreateHarness(enableArchDag: true, repo: repo);
        harness.Bridge.WorkspaceKey = null;                // the host has not said which workspace is open yet
        using var vm = harness.ViewModel;

        await vm.RefreshWithSymbolMapAsync(new WorkspaceSymbolMapPayload(new[]
        {
            new FileSymbolOutline("src/Core/Engine.cs", new[] { new OutlineSymbol("Engine", "class", 1, 30) })
        }, root));
        await vm.FlushPendingSavesAsync();

        Assert.Equal(key, vm.CurrentArchitecture!.WorkspaceKey);
        Assert.NotNull(Assert.Single(vm.CurrentArchitecture.Subsystems, s => s.Id == "sub:core").Level1Graph);
    }

    [Fact]
    public async Task A_mapped_subsystem_lists_its_files_no_step_covers()
    {
        var map = new WorkspaceSymbolMapPayload(new[]
        {
            new FileSymbolOutline("src/Core/Engine.cs", new[] { new OutlineSymbol("Engine", "class", 1, 30) }),
            new FileSymbolOutline("src/Core/Extra/Helper.cs", new[] { new OutlineSymbol("Helper", "class", 1, 10) })
        });
        var (repo, coreId) = await SeedAsync(map, (record, core) => WithLevel1(record, core, new ArchLevel1Graph(
            core, new[] { new ArchStepNode("step:sub:src/core:run", core, "Run", "Runs.") }, Array.Empty<ArchStepEdge>(),
            MappedFiles: new[] { "src/Core/Engine.cs" })));
        var harness = CreateHarness(enableArchDag: true, repo: repo);
        using var vm = harness.ViewModel;
        await vm.RefreshWithSymbolMapAsync(map);

        vm.SelectNode(coreId);

        var link = Assert.Single(CoverageGroup(vm.Inspector, ArchInspectorBuilder.NewFilesGroup));
        Assert.Equal("Helper.cs", link.Label);
        Assert.Equal("Extra", link.Detail);
        Assert.NotNull(link.Command);
    }

    [Fact]
    public void Hovering_an_impact_chip_fades_the_tasks_that_do_not_touch_its_subsystem()
    {
        var tasks = Enumerable.Range(1, 3).Select(n => new PlanTaskVertex(new TaskNodeStub(n))).ToList();
        var chip = new ArchImpactChipViewModel("sub:core", "▣ Core (2)", "tip", "#4EC9B0", null, tasks, new[] { tasks[0], tasks[2] });

        chip.SetHovered(true);
        Assert.Equal(new[] { false, true, false }, tasks.Select(t => t.IsArchDimmed));

        chip.HoverCommand.Execute(false);
        Assert.All(tasks, t => Assert.False(t.IsArchDimmed));
    }

    [Fact]
    public async Task A_task_root_names_the_subsystems_its_files_touch_and_its_chips_fade_the_other_files()
    {
        var harness = CreateHarness(enableArchDag: true);
        using var vm = harness.ViewModel;
        await vm.RefreshWithSymbolMapAsync(CreateSampleSymbolMap());

        var graph = new StagingGraph();
        var root = new ChangeSetRootVertex();
        var engine = new FileGroupVertex { FilePath = "src/Core/Engine.cs" };
        var helper = new FileGroupVertex { FilePath = "src/Core/Helper.cs" };
        var runner = new FileGroupVertex { FilePath = "src/Orchestration/Runner.cs" };
        graph.AddVertex(root);
        foreach (var file in new[] { engine, helper, runner })
        {
            graph.AddVertex(file);
            graph.AddEdge(new StagingEdge(root, file, "#ffffff"));
        }

        vm.PopulateStagingArchChips(graph);

        Assert.StartsWith("Touches ▣ ", root.ArchImpactText);
        Assert.Contains("(2 files)", root.ArchImpactText);
        var core = root.ArchImpactChips[0];                           // most files first
        Assert.EndsWith("(2)", core.Label);

        core.SetHovered(true);
        Assert.Equal(new[] { false, false, true }, new[] { engine, helper, runner }.Select(f => f.IsArchDimmed));
        core.SetHovered(false);
        Assert.False(runner.IsArchDimmed);
    }

    [Fact]
    public void Opening_an_impact_chip_restores_the_faded_tasks_first()
    {
        var tasks = Enumerable.Range(1, 2).Select(n => new PlanTaskVertex(new TaskNodeStub(n))).ToList();
        bool opened = false;
        var chip = new ArchImpactChipViewModel("sub:core", "▣ Core (1)", "tip", null, new WonderBuild.Presentation.Common.RelayCommand(() => opened = true), tasks, new[] { tasks[0] });

        chip.SetHovered(true);
        chip.OpenCommand!.Execute(null);   // the tab switch may never deliver a mouse leave

        Assert.True(opened);
        Assert.All(tasks, t => Assert.False(t.IsArchDimmed));
    }

    [Fact]
    public void A_chip_with_the_same_label_but_other_touching_tasks_replaces_the_old_one()
    {
        var tasks = Enumerable.Range(1, 2).Select(n => new PlanTaskVertex(new TaskNodeStub(n))).ToList();
        var goal = new PlanGoalVertex(new PlanStub());
        var first = new ArchImpactChipViewModel("sub:core", "▣ Core (1)", "tip", null, null, tasks, new[] { tasks[0] });
        var second = new ArchImpactChipViewModel("sub:core", "▣ Core (1)", "tip", null, null, tasks, new[] { tasks[1] });

        goal.SetArchImpact("Touches Core", new[] { first });
        goal.SetArchImpact("Touches Core", new[] { second });
        Assert.Same(second, Assert.Single(goal.ArchImpactChips));

        goal.SetArchImpact("Touches Core", new[] { new ArchImpactChipViewModel("sub:core", "▣ Core (1)", "tip", null, null, tasks, new[] { tasks[1] }) });
        Assert.Same(second, Assert.Single(goal.ArchImpactChips)); // nothing changed: the chips are kept
    }

    [Fact]
    public async Task In_a_flow_with_nothing_lit_the_lens_bar_names_the_projects_files_that_are_in_no_step()
    {
        var (repo, coreId) = await SeedRepoWithEngineStepAsync();
        var git = new FakeWorkspaceGit { HeadSha = "0123456789abcdef", Branch = "main", DirtyFiles = new[] { "src/Core/Helper.cs" } };
        var harness = CreateHarness(enableArchDag: true, git: git, repo: repo);
        using var vm = harness.ViewModel;
        await vm.RefreshWithSymbolMapAsync(CreateSampleSymbolMap());
        vm.OpenNode(coreId);

        await vm.ShowUncommittedChangesAsync();

        Assert.Equal("1 uncommitted file: none in this flow's steps · 1 is in this project but in no step (Helper.cs)", vm.TaskLensText);
    }

    [Fact]
    public async Task Show_uncommitted_changes_lights_the_changed_parts_of_the_map()
    {
        var (repo, coreId) = await SeedRepoWithEngineStepAsync();
        var git = new FakeWorkspaceGit { HeadSha = "0123456789abcdef", Branch = "main", DirtyFiles = new[] { "src/Core/Engine.cs" } };
        var harness = CreateHarness(enableArchDag: true, git: git, repo: repo);
        using var vm = harness.ViewModel;
        await vm.RefreshWithSymbolMapAsync(CreateSampleSymbolMap());

        await vm.ShowUncommittedChangesAsync();

        Assert.True(vm.HasTaskLens);
        // The bar counts what is lit in the shown view: the project on the map, its step in the flow.
        Assert.Equal("1 uncommitted file: 1 project lit here", vm.TaskLensText);
        vm.OpenNode(coreId);
        Assert.Equal(ArchViewLevel.Level1, vm.ViewLevel);
        Assert.Equal("1 uncommitted file: 1 step lit here", vm.TaskLensText);
        vm.NavigateToLevel0();
        Assert.Contains(coreId, vm.TaskLens!.NodeIds);
        Assert.Contains("step:sub:src/core:engine", vm.TaskLens.NodeIds);
        Assert.Contains("file:src/Core/Engine.cs", vm.TaskLens.NodeIds);

        // After a commit the lens from before would show a state that no longer exists: it is cleared.
        git.DirtyFiles = Array.Empty<string>();
        await vm.ShowUncommittedChangesAsync();
        Assert.False(vm.HasTaskLens);
        Assert.Equal("No uncommitted changes.", vm.StatusMessage);
    }

    [Fact]
    public async Task A_mapped_subsystem_shows_its_coverage_and_the_mapped_files_no_step_covers()
    {
        var map = new WorkspaceSymbolMapPayload(new[] { "Engine", "Models", "Wiring", "Extra/Helper" }
            .Select(n => new FileSymbolOutline($"src/Core/{n}.cs", new[] { new OutlineSymbol(n.Split('/')[^1], "class", 1, 10, new[] { new OutlineSymbol("Do()", "method", 2, 5) }) }))
            .ToList());
        var (repo, coreId) = await SeedAsync(map, (record, core) => WithLevel1(record, core, new ArchLevel1Graph(
            core,
            new[] { new ArchStepNode("step:sub:src/core:run", core, "Run", "Runs.", Anchors: new[] { new ArchAnchor("src/Core/Engine.cs", string.Empty, "file", string.Empty) }) },
            Array.Empty<ArchStepEdge>(),
            MappedFiles: new[] { "src/Core/Engine.cs", "src/Core/Models.cs", "src/Core/Wiring.cs" })));
        var harness = CreateHarness(enableArchDag: true, repo: repo);
        using var vm = harness.ViewModel;
        await vm.RefreshWithSymbolMapAsync(map);

        vm.SelectNode(coreId);

        Assert.Contains(vm.Inspector.Details, d => d == "Flow: 1 step · anchor 1 of 4 files");
        var coverage = Assert.Single(vm.Inspector.Sections, s => s.Title == ArchInspectorBuilder.CoverageSectionTitle);
        Assert.True(coverage.IsCollapsible);
        Assert.Equal("1 new · 2 not covered", coverage.Note);
        Assert.StartsWith("Steps anchor 1 of 4 files.", coverage.NoteToolTip);
        Assert.Equal(new[] { "Helper.cs" }, CoverageGroup(vm.Inspector, ArchInspectorBuilder.NewFilesGroup).Select(l => l.Label));
        Assert.Equal(new[] { "Models.cs", "Wiring.cs" }, CoverageGroup(vm.Inspector, ArchInspectorBuilder.OtherFilesGroup).Select(l => l.Label));
        Assert.Null(CoverageGroup(vm.Inspector, ArchInspectorBuilder.OtherFilesGroup)[0].Detail);
        Assert.Equal("Extra", CoverageGroup(vm.Inspector, ArchInspectorBuilder.NewFilesGroup)[0].Detail);
    }

    [Theory]
    [InlineData("src/Core/Engine.cs", "src/Core", null)]
    [InlineData("src/Core/Llm/Prompt.cs", "src/Core", "Llm")]
    [InlineData("src/Other/X.cs", "src/Core", "src/Other")]
    [InlineData("src/Core/X.cs", ".", "src/Core")]
    [InlineData("Root.cs", ".", null)]
    public void A_coverage_row_names_only_the_folder_within_the_project(string file, string root, string? expected) =>
        Assert.Equal(expected, ArchInspectorBuilder.FolderWithin(file, root));

    [Fact]
    public async Task Plan_here_and_Task_here_show_on_a_project_and_a_step_and_focus_the_next_run_without_pinning()
    {
        var map = CreateSampleSymbolMap();
        var (repo, coreId) = await SeedAsync(map, (record, core) => WithLevel1(record, core, new ArchLevel1Graph(
            core,
            new[] { new ArchStepNode("step:sub:src/core:run", core, "Run engine", "Runs.", Anchors: new[] { new ArchAnchor("src/Core/Engine.cs", "Engine", "class", string.Empty) }) },
            Array.Empty<ArchStepEdge>())));
        var harness = CreateHarness(enableArchDag: true, repo: repo);
        using var vm = harness.ViewModel;
        await vm.RefreshWithSymbolMapAsync(map);
        bool jumped = false;
        vm.JumpToStagingRequested += () => jumped = true;

        vm.SelectNode(coreId);
        var labels = vm.Inspector.Actions.Select(a => a.Label).ToList();
        Assert.Contains(ArchInspectorBuilder.PlanHereLabel, labels);
        Assert.Contains(ArchInspectorBuilder.TaskHereLabel, labels);

        vm.Inspector.Actions.Single(a => a.Label == ArchInspectorBuilder.PlanHereLabel).Command.Execute(null);
        Assert.True(harness.Bridge.PlanHandoffCalled);
        Assert.False(harness.Bridge.TaskHandoffCalled);
        Assert.Equal(new[] { coreId }, harness.Bridge.LastFocusIds);
        Assert.Null(harness.Bridge.LastSuggestedPrompt);
        Assert.True(jumped);
        Assert.EndsWith("· type the request", vm.StatusMessage);
        Assert.StartsWith("Plan focused on ", vm.StatusMessage);
        Assert.Empty(vm.CurrentArchitecture!.SelectedNodeIds ?? Array.Empty<string>());

        vm.ZoomInSubsystem(coreId);
        vm.SelectNode("step:sub:src/core:run");
        vm.Inspector.Actions.Single(a => a.Label == ArchInspectorBuilder.TaskHereLabel).Command.Execute(null);
        Assert.True(harness.Bridge.TaskHandoffCalled);
        Assert.Equal(new[] { "step:sub:src/core:run" }, harness.Bridge.LastFocusIds);
        Assert.Contains("▸ Run engine", vm.StatusMessage);

        // Not offered on foundations or test suites.
        string testsId = vm.CurrentArchitecture!.Subsystems.First(s => s.Tier == ArchSubsystemTier.TestSuite).Id;
        vm.NavigateToLevel0();
        vm.SelectNode(testsId);
        Assert.DoesNotContain(vm.Inspector.Actions, a => a.Label == ArchInspectorBuilder.PlanHereLabel);

        vm.ToggleFoundationTier(coreId);
        vm.SelectNode(coreId);
        Assert.DoesNotContain(vm.Inspector.Actions, a => a.Label == ArchInspectorBuilder.PlanHereLabel || a.Label == ArchInspectorBuilder.TaskHereLabel);
    }

    [Fact]
    public async Task A_step_whose_code_uses_another_projects_step_shows_the_process_across_projects()
    {
        var map = CreateSampleSymbolMap();
        string orchId = string.Empty;
        var (repo, coreId) = await SeedAsync(map, (record, core) =>
        {
            orchId = ArchSubsystemMembership.For(record, map).OwnerOf("src/Orchestration/Runner.cs")!;
            var withCore = WithLevel1(record, core, new ArchLevel1Graph(core,
                new[] { new ArchStepNode("step:sub:src/core:run", core, "Run engine", "Runs.", Anchors: new[] { new ArchAnchor("src/Core/Engine.cs", "Engine.Run", "method", string.Empty) }) },
                Array.Empty<ArchStepEdge>()));
            return WithLevel1(withCore, orchId, new ArchLevel1Graph(orchId,
                new[] { new ArchStepNode($"step:{orchId}:exec", orchId, "Execute", "Runs the engine.", Anchors: new[] { new ArchAnchor("src/Orchestration/Runner.cs", "Runner.Execute", "method", string.Empty) }) },
                Array.Empty<ArchStepEdge>()));
        });
        var harness = CreateHarness(enableArchDag: true, repo: repo);
        using var vm = harness.ViewModel;
        await vm.RefreshWithSymbolMapAsync(map);

        vm.ZoomInSubsystem(orchId);
        vm.SelectNode($"step:{orchId}:exec");

        var section = Assert.Single(vm.Inspector.Sections, s => s.Title == ArchInspectorBuilder.TraceSectionTitle);
        Assert.Equal(2, section.Links.Count);
        Assert.EndsWith("› Execute", section.Links[0].Label);
        Assert.EndsWith("› Run engine", section.Links[1].Label);
        Assert.StartsWith("uses ", section.Links[1].Detail);

        section.Links[1].Command!.Execute(null);
        Assert.Equal(coreId, vm.ActiveSubsystemId);

        vm.SelectNode("step:sub:src/core:run");
        Assert.DoesNotContain(vm.Inspector.Sections, s => s.Title == ArchInspectorBuilder.TraceSectionTitle);
    }

#pragma warning disable CS0618
    [Fact]
    public async Task A_stored_map_with_Intent_nodes_loads_without_them_says_so_once_and_saves_the_stripped_map()
    {
        var map = CreateSampleSymbolMap();
        var (repo, coreId) = await SeedAsync(map, (record, core) => WithLevel1(record, core, new ArchLevel1Graph(
            core,
            new[]
            {
                new ArchStepNode("step:sub:src/core:run", core, "Run", "Runs.", Anchors: new[] { new ArchAnchor("src/Core/Engine.cs", "Engine", "class", string.Empty) }),
                new ArchStepNode("step:sub:src/core:planned", core, "Planned", "Not written.", Kind: ArchStepKind.Intent)
            },
            new[] { new ArchStepEdge("e:planned", "step:sub:src/core:run", "step:sub:src/core:planned", "planned") })));

        var stored = (await repo.GetArchitectureAsync(repo.LastSaved!.WorkspaceKey))!;
        var legacy = stored with
        {
            Subsystems = stored.Subsystems
                .Append(new ArchSubsystemNode("intent:billing", "Billing", "Planned", Array.Empty<string>(), string.Empty))
                .ToList(),
            SubsystemEdges = stored.SubsystemEdges
                .Append(new ArchSubsystemEdge("edge:intent", "intent:billing", coreId, 0, Array.Empty<string>()))
                .ToList(),
            SelectedNodeIds = new[] { "intent:billing", coreId }
        };
        await repo.SaveArchitectureAsync(legacy);

        var harness = CreateHarness(enableArchDag: true, repo: repo);
        using var vm = harness.ViewModel;
        await vm.RefreshWithSymbolMapAsync(map);

        var arch = vm.CurrentArchitecture!;
        Assert.DoesNotContain(arch.Subsystems, s => s.Id == "intent:billing");
        Assert.DoesNotContain(arch.SubsystemEdges, e => e.Id == "edge:intent");
        Assert.DoesNotContain(arch.Subsystems.SelectMany(s => s.Level1Graph?.Steps ?? Array.Empty<ArchStepNode>()), s => s.Kind == ArchStepKind.Intent);
        Assert.Equal(new[] { coreId }, arch.SelectedNodeIds);
        Assert.Equal(ArchLegacyIntentStrip.StatusText(2), vm.StatusMessage);

        await vm.FlushPendingSavesAsync();
        Assert.DoesNotContain(repo.LastSaved!.Subsystems, s => s.Id == "intent:billing");

        await vm.RefreshWithSymbolMapAsync(map);
        Assert.NotEqual(ArchLegacyIntentStrip.StatusText(2), vm.StatusMessage);
    }
#pragma warning restore CS0618
}
