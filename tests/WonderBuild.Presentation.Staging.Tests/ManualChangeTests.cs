using Microsoft.Extensions.DependencyInjection;
using WonderBuild.Core.Models;
using WonderBuild.Core.Orchestration.Schemas;
using WonderBuild.Presentation.Segments;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.Common;
using WonderBuild.Presentation.Staging.Abstractions;
using WonderBuild.Presentation.Staging.Coordination;
using WonderBuild.Presentation.Staging.Services;
using WonderBuild.Presentation.Staging.ViewModels.Components;
using WonderBuild.Presentation.Staging.ViewModels.Graph;
using WonderBuild.Presentation.Staging.ViewModels.Manuscript;

namespace WonderBuild.Presentation.Tests;

/// <summary>
/// A Manual change in staging: one lane of its own, steps instead of code, a Resume Step that is saved, and nothing of it
/// ever reaches the editor.
/// </summary>
public sealed class ManualChangeTests
{
    private const string Steps = "1. Open combat.tscn.\n2. Add a Panel.\n3. Check: the panel shows.";

    private static MutationTarget Code(string id, string file, params string[] needs) => PlanBuilder.Target(id, file, id, needs);

    private static MutationTarget Manual(string id, string path = "", params string[] needs) =>
        new(id, path, $"By hand {id}", $"place-{id}", MutationAction.Manual, string.Empty, DependsOn: needs.Length > 0 ? needs : null);

    private readonly FakeMutationStagingDispatcher _editor = new();

    private StagingAreaCoordinatorViewModel Coordinator(params MutationTarget[] targets)
    {
        var sp = PresentationHost.Create();
        var coordinator = new StagingAreaCoordinatorViewModel(
            sp.GetRequiredService<IUiDispatcher>(),
            new StagingSessions(new TaskStagingSessionFactory(_editor)),
            sp.GetRequiredService<IStagingGraphBuilder>(),
            sp.GetRequiredService<IStagingBranchSynthesisService>(),
            sp.GetRequiredService<IAgentProfileProvider>(),
            sp.GetRequiredService<IClipboardService>(),
            sp.GetRequiredService<ICodeHighlightingService>(),
            sp.GetRequiredService<WonderBuild.Core.Configuration.IUserSettingsSource>(),
            stagingDispatcher: _editor);
        if (targets.Length > 0) coordinator.BuildInitialGraph(new PlanBuilder().WithDirectTargets(targets).Build());
        return coordinator;
    }

    private static void Write(StagingAreaCoordinatorViewModel coordinator, string id, string text) =>
        coordinator.AcceptPayload(new MutationCodeResult(id, ReplacementCode: text, Succeeded: true));

    private static MutationVertex Change(StagingAreaCoordinatorViewModel coordinator, string id) =>
        coordinator.StagingGraph!.Vertices.OfType<MutationVertex>().Single(m => m.Id == id);

    private static List<FileGroupVertex> Lanes(StagingAreaCoordinatorViewModel coordinator) =>
        coordinator.StagingGraph!.Vertices.OfType<FileGroupVertex>().ToList();

    // --- Lanes ---

    [Fact]
    public void Manual_changes_share_one_lane_placed_where_the_first_of_them_is_applied()
    {
        var coordinator = Coordinator(
            Code("a1", "src/A.cs"),
            Manual("h1", "scenes/combat.tscn", "a1"),
            Code("b1", "src/B.cs", "h1"),
            Manual("h2", "", "b1"));

        Assert.Equal(new[] { "A.cs", "Manual", "B.cs" }, Lanes(coordinator).Select(l => l.DisplayTitle));
        var manual = Lanes(coordinator)[1];
        Assert.Equal(new[] { "h1", "h2" }, manual.Mutations.Select(m => m.Id));
        Assert.Equal(string.Empty, manual.FilePath);
        // The lane groups them; the queue keeps the order they are done in.
        Assert.Equal(new[] { "a1", "h1", "b1", "h2" }, coordinator.OrderedMutationQueue.Select(m => m.Id));
    }

    [Fact]
    public void A_file_named_Manual_and_the_file_a_Manual_change_concerns_have_lanes_of_their_own()
    {
        var coordinator = Coordinator(Code("a1", "Manual"), Code("b1", "src/B.cs"), Manual("h1", "src/B.cs"));

        Assert.Equal(3, Lanes(coordinator).Count);
        Assert.Equal(new[] { "h1" }, Assert.Single(Lanes(coordinator), l => l.Lane.IsManual).Mutations.Select(m => m.Id));
    }

    [Fact]
    public void A_line_joins_a_Manual_change_and_the_change_of_the_same_file_that_needs_it()
    {
        var coordinator = Coordinator(Manual("h1", "src/B.cs"), Code("b1", "src/B.cs", "h1"));

        var line = Assert.Single(coordinator.StagingGraph!.Edges.OfType<StagingEdge>(), e => e.Kind == StagingEdgeKind.Dependency);
        Assert.Same(Change(coordinator, "h1"), line.Source);
        Assert.Same(Change(coordinator, "b1"), line.Target);
    }

    [Fact]
    public void The_Codex_groups_them_under_Manual_and_counts_them_as_done()
    {
        var group = Assert.Single(ManuscriptFileGroup.ByLane(new[]
        {
            new MutationVertex { Id = "h1", Action = MutationAction.Manual, FilePath = "a.tscn", State = MutationState.Applied },
            new MutationVertex { Id = "h2", Action = MutationAction.Manual }
        }));

        Assert.Equal("Manual", group.FileName);
        Assert.Equal(string.Empty, group.FilePath);
        Assert.Equal("1/2 Done", group.ProgressSummaryText);
    }

    // --- Never armed or applied ---

    [Fact]
    public async Task Arm_and_direct_apply_are_refused_on_the_change_and_nothing_reaches_the_editor()
    {
        var coordinator = Coordinator(Manual("h1"));
        Write(coordinator, "h1", Steps);
        var change = Change(coordinator, "h1");

        Assert.False(change.CanArm);
        Assert.False(change.CanDirectApply);
        Assert.False(await coordinator.ArmMutationAsync(change.ScopedId));
        Assert.Equal(MutationHints.DoneByHand, change.RefusalText);
        Assert.False(await coordinator.DirectApplyMutationAsync(change.ScopedId));

        Assert.Equal(0, _editor.StageAndLocateCallCount);
        Assert.Equal(0, _editor.DirectApplyCallCount);
    }

    [Fact]
    public async Task Mark_done_settles_it_and_neither_offers_it_to_the_editor_again()
    {
        var coordinator = Coordinator(Manual("h1"));
        Write(coordinator, "h1", Steps);
        var change = Change(coordinator, "h1");
        Assert.True(change.CanMarkDone);

        await coordinator.MarkDoneMutationAsync(change.ScopedId);

        Assert.True(change.IsApplied);
        Assert.False(change.CanReArm);
        Assert.False(change.CanReDirectApply);
        Assert.False(await coordinator.ShowAppliedInEditorAsync(change));
        Assert.True(coordinator.StagingGraph!.Vertices.OfType<ChangeSetRootVertex>().Single().IsDone);
    }

    /// <summary>The next new action must get an answer to "can it be armed" and a badge of its own.</summary>
    [Fact]
    public void Every_action_but_Manual_can_be_armed_and_each_has_its_own_badge()
    {
        var actions = Enum.GetValues<MutationAction>();

        foreach (var action in actions)
        {
            var change = new MutationVertex { Id = "m", FilePath = "src/A.cs", TargetSymbol = "Run", Action = action, ReplacementCode = "x" };
            Assert.Equal(action != MutationAction.Manual, change.CanArm);
        }
        Assert.Equal(actions.Length, actions.Select(a => MutationBadgeFormatter.FormatScopeBadge(a)).Distinct().Count());
    }

    // --- Steps and the Resume Step ---

    [Fact]
    public async Task The_lane_card_names_the_places_and_counts_what_is_done()
    {
        var coordinator = Coordinator(Code("a1", "src/A.cs"), Manual("h1"), Manual("h2"));
        Write(coordinator, "h1", Steps);
        Write(coordinator, "h2", Steps);
        var lane = Lanes(coordinator).Single(l => l.Lane.IsManual);
        Assert.Equal(("place-h1, place-h2", "0 of 2 done"), (lane.ManualPlaces, lane.ManualProgress));

        await coordinator.MarkDoneMutationAsync(Change(coordinator, "h1").ScopedId);
        Assert.Equal("1 of 2 done", lane.ManualProgress);

        var file = Lanes(coordinator).Single(l => !l.Lane.IsManual);
        Assert.Equal((string.Empty, string.Empty), (file.ManualPlaces, file.ManualProgress));
    }

    [Fact]
    public void A_lane_with_many_places_names_three_and_the_rest_in_the_tooltip()
    {
        var lane = Lanes(Coordinator(Enumerable.Range(1, 10).Select(i => Manual($"h{i}")).ToArray())).Single();

        Assert.Equal("place-h1, place-h2, place-h3 + 7 more", lane.ManualPlaces);
        Assert.Equal(10, lane.ManualPlacesToolTip.Split('\n').Length);
    }

    [Fact]
    public void The_lane_has_its_own_colour_and_a_thread_of_its_own_kind()
    {
        var coordinator = Coordinator(Manual("h1"), Code("a1", "src/A.cs"));
        var lane = Lanes(coordinator).Single(l => l.Lane.IsManual);

        Assert.Equal(FileThreadPalette.Manual, lane.ThreadColorHex);
        Assert.DoesNotContain(FileThreadPalette.Manual, Enumerable.Range(0, 8).Select(FileThreadPalette.ColorFor));
        var threads = coordinator.StagingGraph!.Edges.OfType<StagingEdge>().Where(e => e.Kind == StagingEdgeKind.FileThread).ToList();
        Assert.Equal(2, threads.Count);
        Assert.All(threads, e => Assert.Equal(ReferenceEquals(e.Source, lane), e.IsManualThread));
        Assert.Equal("place-h1", Change(coordinator, "h1").DisplayTitle); // the badge says Manual already
    }

    [Fact]
    public void Picking_a_step_marks_it_moves_the_mark_and_removes_it()
    {
        var coordinator = Coordinator(Manual("h1"));
        Write(coordinator, "h1", Steps);
        var steps = Change(coordinator, "h1").Steps!;
        Assert.Equal(new[] { "Open combat.tscn.", "Add a Panel.", "Check: the panel shows." }, steps.Lines.Select(l => l.Text));
        Assert.False(steps.HasProgress);

        steps.Lines[2].ToggleResumeStepCommand.Execute(null);
        Assert.Equal("step 3 of 3", steps.ProgressText);

        steps.Lines[1].ToggleResumeStepCommand.Execute(null);
        Assert.Equal("step 2 of 3", steps.ProgressText);
        Assert.Equal(new[] { true, false, false }, steps.Lines.Select(l => l.IsPassed));
        Assert.Equal(new[] { false, true, false }, steps.Lines.Select(l => l.IsResumeStep));

        steps.Lines[1].ToggleResumeStepCommand.Execute(null);
        Assert.False(steps.HasProgress);
    }

    [Fact]
    public void The_marked_step_is_saved_at_once_and_comes_back_with_the_task()
    {
        var coordinator = Coordinator(Manual("h1"));
        Write(coordinator, "h1", Steps);
        int saves = 0;
        coordinator.SessionStateChanged += _ => saves++;

        Change(coordinator, "h1").Steps!.Lines[1].ToggleResumeStepCommand.Execute(null);

        Assert.True(saves > 0);
        var snapshot = coordinator.CaptureGraphSnapshot()!;
        var restored = Coordinator();
        restored.RestoreGraphSnapshot(snapshot);
        Assert.Equal(MutationAction.Manual, Change(restored, "h1").Action);
        Assert.Equal("step 2 of 3", Change(restored, "h1").Steps!.ProgressText);
    }

    [Fact]
    public void New_steps_drop_the_mark_and_a_step_that_does_not_exist_is_not_marked()
    {
        var coordinator = Coordinator(Manual("h1"));
        Write(coordinator, "h1", Steps);
        var change = Change(coordinator, "h1");
        Assert.False(change.ToggleResumeStep(0));
        Assert.False(change.ToggleResumeStep(4));
        Assert.True(change.ToggleResumeStep(3));

        Write(coordinator, "h1", "1. Something else.");

        Assert.Null(change.ResumeStep);
        Assert.Equal("Something else.", Assert.Single(change.Steps!.Lines).Text);

        change.ReplacementCode = "1. Run `docker ps` under `Root/HUD`, then type a lone ` mark.";
        Assert.Equal("Run docker ps under Root/HUD, then type a lone ` mark.", Assert.Single(change.Steps.Lines).Text);
    }

    [Fact]
    public void Names_between_backticks_are_drawn_as_code_and_only_the_last_step_is_set_apart()
    {
        var change = new MutationVertex { Action = MutationAction.Manual, ReplacementCode = "1. Under `Row`, add _count.\n2. Save.\n3. Check it." };

        var lines = change.Steps!.Lines;

        Assert.Equal(new[] { ("Under ", MarkdownStyle.None), ("Row", MarkdownStyle.Code), (", add _count.", MarkdownStyle.None) }, lines[0].Runs.Select(r => (r.Text, r.Style)));
        Assert.Equal(new[] { false, false, true }, lines.Select(l => l.IsLast));
        change.ReplacementCode = "1. The only one.";
        Assert.False(Assert.Single(change.Steps.Lines).IsLast); // work, not a check after it
    }

    [Theory]
    [InlineData("Open **API Keys** and click **Create**.", "Open API Keys and click Create.", "API Keys|Create")]
    [InlineData("Paste it into **`Secret`**.", "Paste it into Secret.", "Secret")]
    [InlineData("Set the glob to `src/**/*.cs` and **save**.", "Set the glob to src/**/*.cs and save.", "save")]
    [InlineData("Import *.tscn and *.tres, then set _score.", "Import *.tscn and *.tres, then set _score.", "")]
    [InlineData("Copy src/**/a and lib/**/b, or type a lone ** here.", "Copy src/**/a and lib/**/b, or type a lone ** here.", "")]
    public void Paired_stars_in_a_step_are_bold_and_the_ones_in_names_and_paths_stay(string step, string shown, string bold)
    {
        var line = Assert.Single(new MutationVertex { Action = MutationAction.Manual, ReplacementCode = "1. " + step }.Steps!.Lines);

        Assert.Equal(shown, line.Text);
        Assert.Equal(bold, string.Join("|", line.Runs.Where(r => r.Style.HasFlag(MarkdownStyle.Bold)).Select(r => r.Text)));
    }

    [Theory]
    [InlineData(8, null, 1, 8, "")]
    [InlineData(9, null, 1, 8, "+ 1 more step in Inspection Focus")]
    [InlineData(12, 3, 1, 8, "+ 4 more steps in Inspection Focus")]
    [InlineData(12, 10, 4, 11, "+ 4 more steps in Inspection Focus")] // the marked step and the one after it are always on the card
    [InlineData(12, 12, 5, 12, "+ 4 more steps in Inspection Focus")]
    public void A_card_cuts_a_long_list_and_keeps_the_marked_step(int count, int? marked, int first, int last, string hidden)
    {
        var change = new MutationVertex
        {
            Action = MutationAction.Manual,
            ReplacementCode = string.Join("\n", Enumerable.Range(1, count).Select(i => $"{i}. Step {i}."))
        };
        var raised = new List<string?>();
        change.Steps!.PropertyChanged += (_, e) => raised.Add(e.PropertyName);
        if (marked is { } step) Assert.True(change.ToggleResumeStep(step));

        Assert.Equal(Enumerable.Range(first, last - first + 1), change.Steps.CardLines.Select(l => l.Number));
        Assert.Equal(hidden, change.Steps.HiddenOnCardText);
        Assert.Equal(count, change.Steps.Lines.Count); // Inspection Focus shows them all
        if (marked != null) Assert.Contains(nameof(ManualStepsViewModel.CardLines), raised);
    }

    [Fact]
    public void Inspect_on_a_card_of_a_live_task_opens_it_in_Inspection_Focus() // "+ 4 more steps" and the card's menu
    {
        var coordinator = Coordinator(Manual("h1"));
        Write(coordinator, "h1", Steps);
        var opened = new List<object>();
        coordinator.MutationFocusRequested += opened.Add;

        Change(coordinator, "h1").InspectCommand!.Execute(null);

        Assert.Same(Change(coordinator, "h1"), Assert.Single(opened));
    }

    [Fact]
    public void Another_change_has_no_steps() =>
        Assert.Null(new MutationVertex { Action = MutationAction.ReplaceBlock, ReplacementCode = Steps }.Steps);

    // --- The hint on what needs it ---

    [Fact]
    public async Task A_change_that_needs_it_says_so_without_being_locked_until_it_is_done()
    {
        var coordinator = Coordinator(Manual("h1"), Code("b1", "src/B.cs", "h1"));
        Write(coordinator, "h1", Steps);
        Write(coordinator, "b1", "code");
        var needing = Change(coordinator, "b1");
        Assert.Contains("place-h1", needing.ApplyHint);
        Assert.False(needing.IsLockedByPrerequisite);
        Assert.True(needing.CanArm);

        await coordinator.MarkDoneMutationAsync(Change(coordinator, "h1").ScopedId);

        Assert.False(needing.HasApplyHint);
    }

    // --- Inspection Focus ---

    [Fact]
    public async Task Inspection_Focus_shows_its_steps_and_leaves_the_editor_alone()
    {
        var coordinator = Coordinator(Manual("h1", "scenes/combat.tscn"), Code("b1", "src/B.cs", "h1"));
        Write(coordinator, "h1", Steps);
        Write(coordinator, "b1", "code");
        using var modal = new InspectionFocusModalViewModel(coordinator, new ImmediateUiDispatcher());

        modal.EnterFocusModeFor(Change(coordinator, "h1"));

        var shown = modal.InspectionFocusMutation!;
        Assert.Equal(3, shown.Steps!.Lines.Count);
        Assert.Contains("Mark Done", shown.HotkeyHintText);
        Assert.DoesNotContain("Arm", shown.HotkeyHintText);
        Assert.False(modal.LocateAndCopyCommand.CanExecute(null)); // Space
        Assert.False(modal.PeekInEditorCommand.CanExecute(null));
        Assert.True(modal.MarkDoneCommand.CanExecute(null));
        Assert.Empty(_editor.ReadReplacedTextItems);

        modal.EnterFocusModeFor(Change(coordinator, "b1"));
        Assert.Equal("Next: place-h1 · Manual", modal.InspectionFocusMutation!.NextUpText);

        await coordinator.MarkDoneMutationAsync(Change(coordinator, "h1").ScopedId);
        await coordinator.MarkDoneMutationAsync(Change(coordinator, "b1").ScopedId);
        Assert.Equal("1 applied · 1 done by hand · 1 file", modal.AllDoneSummary);
    }
}
