using WonderBuild.Core.Configuration;
using WonderBuild.Core.History;
using WonderBuild.Presentation.ViewModels.Components;

namespace WonderBuild.Presentation.Tests;

/// <summary>What a task tab shows for its run status and, for a plan's tab, for where the plan stands (docs/plan-feature.md, step 1.9f).</summary>
public sealed class TaskTabViewModelTests
{
    private static TaskTabViewModel Tab(TaskRunStatus status, string promptType, Guid? planId, TaskMutationSummary summary) => new(new TaskHeaderRecord(
        Guid.NewGuid(), Guid.Empty, 1, "Task 1", null, DateTime.UtcNow, null, status, summary, PromptType: promptType, PlanId: planId,
        RanTaskPipeline: promptType is "Task" or "Bug"));

    [Theory]
    [InlineData("Task", "#E0E0E0")]
    [InlineData("Plan", "#FFFFFF")]
    [InlineData("Bug", "#BDBDBD")]
    [InlineData("Ask", "#A8A8A8")]
    public void Theme_switch_updates_each_prompt_mode_and_its_status(string mode, string expectedAccent)
    {
        var tab = Tab(TaskRunStatus.Failed, mode, null, TaskMutationSummary.Empty);
        var originalAccent = tab.ComplexityColorHex;
        var announced = new List<string?>();
        tab.PropertyChanged += (_, e) => announced.Add(e.PropertyName);

        tab.TimelineTheme = CelestialGraphTheme.AquinasNaturalLaw;

        Assert.Contains(string.Empty, announced);
        Assert.Equal(expectedAccent, tab.ComplexityColorHex);
        Assert.NotEqual(originalAccent, tab.ComplexityColorHex);
        Assert.Equal("#F5F5F5", tab.StatusColorHex);
        Assert.Matches("^#([0-9A-F]{2})\\1\\1$", tab.DecoratorColorHex);
        Assert.Matches("^#([0-9A-F]{2})\\1\\1$", tab.CoronaColorHex);
    }

    [Fact]
    public void Aquinas_uses_grayscale_for_plan_progress_beads()
    {
        var tab = Tab(TaskRunStatus.Completed, "Plan", Guid.NewGuid(), TaskMutationSummary.Empty);
        tab.PlanTaskStatuses = new[] { PlanTaskStatus.Applied, PlanTaskStatus.Failed };
        tab.TimelineTheme = CelestialGraphTheme.AquinasNaturalLaw;

        Assert.Equal(new[] { "#EAEAEA", "#F5F5F5" }, tab.PlanCornerMarks.Where(mark => mark.HasBead).Select(mark => mark.BeadColorHex));
    }

    // Two changes, one applied: a finished run reads as partly applied.
    [Theory]
    [InlineData(TaskRunStatus.Running, "⟳", "ACTIVE", true)]
    [InlineData(TaskRunStatus.Completed, "◐", "PARTIAL", false)]
    [InlineData(TaskRunStatus.Cancelled, "⏹︎", "STOPPED", false)]
    [InlineData(TaskRunStatus.Interrupted, "⏹︎", "STOPPED", false)]
    [InlineData(TaskRunStatus.Failed, "✕", "ERROR", false)]
    public void A_tab_shows_its_run_status_as_a_glyph_and_a_badge(TaskRunStatus status, string glyph, string badge, bool running)
    {
        var tab = Tab(status, "Task", null, new TaskMutationSummary(2, 1, 0, 0));

        Assert.Equal((glyph, badge), (tab.StatusGlyph, tab.StateBadgeText));
        Assert.Equal(running, tab.IsRunning);
    }

    [Fact]
    public void A_status_change_updates_the_glyph_and_announces_it()
    {
        var tab = Tab(TaskRunStatus.Running, "Task", null, new TaskMutationSummary(2, 1, 0, 0));
        var announced = new List<string?>();
        tab.PropertyChanged += (_, e) => announced.Add(e.PropertyName);

        tab.Status = TaskRunStatus.Failed;

        Assert.Equal("✕", tab.StatusGlyph);
        Assert.Contains(nameof(TaskTabViewModel.StatusGlyph), announced);
        Assert.Contains(nameof(TaskTabViewModel.IsRunning), announced);
    }

    [Fact]
    public void A_task_tab_with_changes_shows_how_many_are_applied()
    {
        var tab = Tab(TaskRunStatus.Running, "Task", null, new TaskMutationSummary(2, 1, 0, 0));

        Assert.True(tab.HasMutations);
        Assert.Equal("1/2", tab.MutationProgressText);
    }

    [Fact]
    public void A_plans_tab_shows_where_the_plan_stands_not_only_that_it_was_drafted()
    {
        var tab = Tab(TaskRunStatus.Completed, "Plan", Guid.NewGuid(), TaskMutationSummary.Empty);
        Assert.Equal(("✓", "DONE"), (tab.StatusGlyph, tab.StateBadgeText)); // nothing known about the plan yet
        var announced = new List<string?>();
        tab.PropertyChanged += (_, e) => announced.Add(e.PropertyName);

        tab.PlanTaskStatuses = new[] { PlanTaskStatus.Pending, PlanTaskStatus.Pending };
        tab.PlanState = PlanState.Draft;
        Assert.Equal(("⚗", "DRAFT"), (tab.StatusGlyph, tab.StateBadgeText));
        Assert.Contains(nameof(TaskTabViewModel.StateBadgeText), announced);

        tab.PlanState = PlanState.Approved;
        tab.PlanTaskStatuses = new[] { PlanTaskStatus.Applied, PlanTaskStatus.Staged };
        Assert.Equal(("◐", "PARTIAL"), (tab.StatusGlyph, tab.StateBadgeText));

        tab.PlanTaskStatuses = new[] { PlanTaskStatus.Applied, PlanTaskStatus.Rejected };
        Assert.Equal(("✓", "DONE"), (tab.StatusGlyph, tab.StateBadgeText));

        tab.PlanState = PlanState.Corrected; // a revision replaced it: no tick, whatever its tasks say
        Assert.Equal(("⊘", "REPLACED"), (tab.StatusGlyph, tab.StateBadgeText));
    }

    [Fact]
    public void A_task_tab_of_a_plan_is_not_changed_by_the_plans_state()
    {
        var tab = Tab(TaskRunStatus.Completed, "Task", Guid.NewGuid(), new TaskMutationSummary(1, 1, 0, 0));

        tab.PlanState = PlanState.Corrected;

        Assert.Equal(("✓", "DONE"), (tab.StatusGlyph, tab.StateBadgeText));
    }

    [Theory]
    [InlineData("Task")]
    [InlineData("Bug")]
    public void A_finished_task_without_changes_says_so_instead_of_a_plain_tick(string mode)
    {
        var tab = Tab(TaskRunStatus.Completed, mode, null, TaskMutationSummary.Empty);

        Assert.True(tab.HasNoChanges);
        Assert.Equal(("∅", "NO CHANGES"), (tab.StatusGlyph, tab.StateBadgeText));
        Assert.StartsWith(TaskTabViewModel.NoChangesHint, tab.HoverText);
        Assert.NotEqual(Tab(TaskRunStatus.Completed, mode, null, new TaskMutationSummary(1, 1, 0, 0)).StatusColorHex, tab.StatusColorHex);
    }

    [Theory]
    [InlineData(TaskRunStatus.Running, "Task")]
    [InlineData(TaskRunStatus.Failed, "Task")]
    [InlineData(TaskRunStatus.Cancelled, "Task")]
    [InlineData(TaskRunStatus.Completed, "Ask")]
    [InlineData(TaskRunStatus.Completed, "Plan")]
    public void Only_a_finished_task_run_can_have_no_changes(TaskRunStatus status, string mode)
    {
        var tab = Tab(status, mode, null, TaskMutationSummary.Empty);

        Assert.False(tab.HasNoChanges);
        Assert.NotEqual("NO CHANGES", tab.StateBadgeText);
    }

    [Fact]
    public void A_run_that_ends_without_changes_announces_the_indicator()
    {
        var tab = Tab(TaskRunStatus.Running, "Task", null, TaskMutationSummary.Empty);
        var announced = new List<string?>();
        tab.PropertyChanged += (_, e) => announced.Add(e.PropertyName);

        tab.Status = TaskRunStatus.Completed;

        Assert.Contains(nameof(TaskTabViewModel.HasNoChanges), announced);
        Assert.Contains(nameof(TaskTabViewModel.HoverText), announced);
        Assert.Equal("NO CHANGES", tab.StateBadgeText);
    }
}
