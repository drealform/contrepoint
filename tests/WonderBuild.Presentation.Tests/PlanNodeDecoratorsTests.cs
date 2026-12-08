using Microsoft.Extensions.DependencyInjection;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.History;
using WonderBuild.Presentation.Services;
using WonderBuild.Presentation.ViewModels.Components;
using S = WonderBuild.Core.History.PlanTaskStatus;

namespace WonderBuild.Presentation.Tests;

/// <summary>The plan's node in the timeline: its corner beads, decorators and corona (PlanNodeDecorators).</summary>
public sealed class PlanNodeDecoratorsTests
{
    private static TaskTabViewModel PlanTab(Guid planId, string? level = null) => new(new TaskHeaderRecord(
        Guid.NewGuid(), Guid.Empty, 3, "Plan", null, DateTime.UtcNow, null, TaskRunStatus.Completed,
        new TaskMutationSummary(0, 0, 0, 0), level, PromptType: "Plan", PlanId: planId));

    private static TaskTabViewModel TaskTab(Guid planId, Guid runId) => new(new TaskHeaderRecord(
        runId, Guid.Empty, 4, "Task", null, DateTime.UtcNow, null, TaskRunStatus.Completed,
        new TaskMutationSummary(1, 0, 0, 0), null, PromptType: "Task", PlanId: planId));

    [Fact]
    public void Each_task_takes_a_corner_from_the_top_and_free_corners_keep_their_star()
    {
        var marks = PlanNodeDecorators.CornerMarks(new[] { S.Applied, S.Generating, S.Pending });

        Assert.Equal(6, marks.Count);
        Assert.Equal(new S?[] { S.Applied, S.Generating, S.Pending, null, null, null }, marks.Select(m => m.Bead));
        Assert.All(marks.Skip(3), m => Assert.True(m.HasStar));
        Assert.True(marks[2].IsHollow);
        Assert.False(marks[2].HasCore); // a pending bead is open, with no core
        Assert.True(marks[0].HasCore);
        Assert.Equal((PlanNodeDecorators.Center, PlanNodeDecorators.Center - PlanNodeDecorators.Radius), (marks[0].X, marks[0].Y)); // the top corner
        Assert.All(marks, m => Assert.False(m.IsMerged));
    }

    [Theory]
    [InlineData(new[] { S.Applied, S.Applied, S.Applied, S.Applied, S.Applied, S.Applied, S.Pending }, S.Pending)]
    [InlineData(new[] { S.Applied, S.Applied, S.Applied, S.Applied, S.Applied, S.Applied, S.Applied, S.Generating }, S.Generating)]
    [InlineData(new[] { S.Applied, S.Applied, S.Applied, S.Applied, S.Applied, S.Staged, S.Failed, S.Pending }, S.Failed)]
    [InlineData(new[] { S.Applied, S.Applied, S.Applied, S.Applied, S.Applied, S.Applied, S.Applied, S.Applied }, S.Applied)]
    [InlineData(new[] { S.Applied, S.Applied, S.Applied, S.Applied, S.Applied, S.Failed, S.Dropped, S.Paused }, S.Failed)]
    [InlineData(new[] { S.Applied, S.Applied, S.Applied, S.Applied, S.Applied, S.Paused, S.Dropped, S.Pending }, S.Dropped)]
    [InlineData(new[] { S.Applied, S.Applied, S.Applied, S.Applied, S.Applied, S.Completed, S.Staged, S.Applied }, S.Staged)]
    public void Seven_or_eight_tasks_share_a_bigger_sixth_bead_showing_the_least_advanced(S[] statuses, S expected)
    {
        var marks = PlanNodeDecorators.CornerMarks(statuses);

        Assert.Equal(6, marks.Count);
        var last = marks[5];
        Assert.True(last.IsMerged);
        Assert.Equal(expected, last.Bead);
        Assert.Equal(PlanNodeDecorators.MergedRingRadius, last.RingRadius);
        Assert.True(last.BeadSize > marks[0].BeadSize);
        Assert.Equal(statuses.Take(5).Cast<S?>(), marks.Take(5).Select(m => m.Bead));
    }

    [Fact]
    public void A_plan_with_no_known_tasks_shows_six_stars()
    {
        Assert.All(PlanNodeDecorators.CornerMarks(null), m => Assert.True(m.HasStar));
    }

    [Theory]
    [InlineData(TaskCircleDecoratorStyle.Plain, null, 0)]
    [InlineData(TaskCircleDecoratorStyle.AstrolabeRings, null, 9)]
    [InlineData(TaskCircleDecoratorStyle.SacredGeometry, "Moderate", 2)]
    [InlineData(TaskCircleDecoratorStyle.SacredGeometry, "Low", 2)]
    [InlineData(TaskCircleDecoratorStyle.SacredGeometry, "Complex", 2)]
    [InlineData(TaskCircleDecoratorStyle.LissajousCurve, null, 1)]
    public void The_decorator_style_is_fitted_inside_the_hexagon(TaskCircleDecoratorStyle style, string? level, int count)
    {
        var model = PlanNodeDecorators.Decorator(style, level, seed: 7);

        Assert.Equal(count, model.Primitives.Count);
        Assert.All(Points(model), p => Assert.InRange(Distance(p), 0, PlanNodeDecorators.Radius + 0.01));
    }

    [Fact]
    public void The_sacred_figure_follows_the_plans_difficulty()
    {
        var low = PlanNodeDecorators.Decorator(TaskCircleDecoratorStyle.SacredGeometry, "Low", 1).Primitives;
        var moderate = PlanNodeDecorators.Decorator(TaskCircleDecoratorStyle.SacredGeometry, "Moderate", 1).Primitives;

        Assert.Contains(low, p => p is CirclePrimitive);       // triangle and circle
        Assert.All(moderate, p => Assert.IsType<PolygonPrimitive>(p)); // hexagram
    }

    [Fact]
    public void The_corona_stands_out_of_the_edges_and_is_the_same_every_time()
    {
        var corona = PlanNodeDecorators.Corona(enabled: true, seed: 42);

        Assert.Equal(24, corona.Primitives.Count);
        Assert.All(corona.Primitives.Cast<LinePrimitive>(), l => Assert.True(Distance((l.X2, l.Y2)) > Distance((l.X1, l.Y1))));
        Assert.Equal(corona.Primitives, PlanNodeDecorators.Corona(enabled: true, seed: 42).Primitives);
        Assert.Empty(PlanNodeDecorators.Corona(enabled: false, seed: 42).Primitives);
    }

    [Fact]
    public void The_seed_is_stable_and_varies_by_its_parts()
    {
        var id = Guid.Parse("8f14e45f-ceea-467a-9a3c-3c7b1a0e6a11");

        Assert.Equal(DecoratorSeed.For(id, 3, 7), DecoratorSeed.For(id, 3, 7));
        Assert.NotEqual(DecoratorSeed.For(id, 3, 7), DecoratorSeed.For(id, 3, 8));
        Assert.Equal(1956492273, DecoratorSeed.For(id, 3, 7)); // the same on every run and machine
    }

    [Fact]
    public void A_plan_tab_is_decorated_on_the_hexagon_and_shows_its_progress()
    {
        var tab = PlanTab(Guid.NewGuid(), "Moderate");

        var decorator = TaskCircleDecoratorEngine.CalculateDecorator(tab, TaskCircleDecoratorStyle.SacredGeometry);
        Assert.Equal(Points(PlanNodeDecorators.Decorator(TaskCircleDecoratorStyle.SacredGeometry, "Moderate", 0)), Points(decorator)); // the hexagram

        Assert.All(tab.PlanCornerMarks, m => Assert.True(m.HasStar));
        Assert.Equal("—", tab.ProgressText);
        tab.PlanTaskStatuses = new[] { S.Applied, S.Staged };
        Assert.Equal(new S?[] { S.Applied, S.Staged, null, null, null, null }, tab.PlanCornerMarks.Select(m => m.Bead));
        // Applied of applied + open: Completed is final but not applied yet; rejected and dropped tasks are not counted.
        tab.PlanTaskStatuses = new[] { S.Applied, S.Completed, S.Staged, S.Rejected, S.Dropped };
        Assert.Equal("1 / 3", tab.ProgressText);
        tab.PlanTaskStatuses = new[] { S.Applied, S.Rejected };
        Assert.Equal("1 / 1", tab.ProgressText); // n / n exactly when the plan shows done
    }

    [Fact]
    public async Task A_plan_tab_reads_its_tasks_from_history_and_its_task_tabs_show_stale_or_replaced_runs()
    {
        var services = PresentationHost.Create();
        var plans = services.GetRequiredService<IPlanRepository>();
        var history = services.GetRequiredService<SessionHistoryViewModel>();
        using var progress = services.GetRequiredService<PlanTabProgress>();

        var staleRun = Guid.NewGuid();
        var plan = PlanTestData.Plan(new[]
        {
            PlanTestData.Task(0, "first", S.Applied),
            PlanTestData.Task(1, "second", S.Staged) with { TaskRecordId = staleRun, StaleReason = "Task 1's change c1 changed" }
        }, state: PlanState.Approved);
        await plans.SavePlanAsync(plan);

        var tab = PlanTab(plan.Id);
        history.TaskTabs.Add(tab);
        await Eventually.WaitAsync(() => tab.PlanTaskStatuses != null);

        Assert.Equal(new[] { S.Applied, S.Staged }, tab.PlanTaskStatuses);

        // Tabs rebuilt by a history refresh show what is known at once; the stale task's own tab carries its mark.
        var rebuilt = PlanTab(plan.Id);
        var staleTab = TaskTab(plan.Id, staleRun);
        var otherTab = TaskTab(plan.Id, Guid.NewGuid());
        history.TaskTabs.Add(rebuilt);
        history.TaskTabs.Add(staleTab);
        history.TaskTabs.Add(otherTab);
        Assert.Equal(new[] { S.Applied, S.Staged }, rebuilt.PlanTaskStatuses);
        Assert.Equal(("STALE", "Task 1's change c1 changed"), (staleTab.StateBadgeText, staleTab.StaleReason));
        Assert.Contains("Task 1's change c1 changed", staleTab.HoverText);
        Assert.False(otherTab.IsStale);

        // A run that is no longer any planned task's current run (its task ran again) is shown as replaced.
        Assert.False(staleTab.IsReplacedRun);
        Assert.Equal(("REPLACED", "⊘"), (otherTab.StateBadgeText, otherTab.StatusGlyph));
    }

    private static (double X, double Y)[] Points(DecoratorCanvasModel model) => model.Primitives.SelectMany(p => p switch
    {
        PolygonPrimitive polygon => polygon.Points,
        LinePrimitive line => new[] { (line.X1, line.Y1), (line.X2, line.Y2) },
        CirclePrimitive circle => new[] { (circle.CenterX + circle.Radius, circle.CenterY) },
        _ => Array.Empty<(double, double)>()
    }).ToArray();

    private static double Distance((double X, double Y) p) =>
        Math.Sqrt(Math.Pow(p.X - PlanNodeDecorators.Center, 2) + Math.Pow(p.Y - PlanNodeDecorators.Center, 2));
}

public sealed class PlanColorsTests
{
    [Theory]
    [InlineData(PlanTaskStatus.Applied, false, "#4EC9B0")]  // green: done
    [InlineData(PlanTaskStatus.Failed, false, "#F14C4C")]
    [InlineData(PlanTaskStatus.Rejected, false, "#F14C4C")]
    [InlineData(PlanTaskStatus.Staged, false, "#E5C07B")]   // amber: waits on the user
    [InlineData(PlanTaskStatus.Completed, false, "#E5C07B")] // as staged: its changes still wait to be applied
    [InlineData(PlanTaskStatus.Applied, true, "#E5C07B")]   // applied with new errors: the plan waits
    [InlineData(PlanTaskStatus.Pending, false, "#858585")]
    [InlineData(PlanTaskStatus.Cancelled, false, "#858585")]
    [InlineData(PlanTaskStatus.Dropped, false, "#858585")]  // muted, as cancelled
    public void A_task_status_has_the_colour_of_what_it_means(PlanTaskStatus status, bool holdsPlan, string hex)
    {
        Assert.Equal(hex, PlanColors.StatusText(status, holdsPlan));
    }
}

/// <summary>A plan's tab and its tasks are grouped in the task strip (docs/plan-feature.md, step 1.9f).</summary>
public sealed class TaskStripPlanGroupTests
{
    private static TaskTabViewModel Tab(int sequence, string promptType, Guid? planId) => new(new TaskHeaderRecord(
        Guid.NewGuid(), Guid.Empty, sequence, $"Task {sequence}", null, DateTime.UtcNow, null, TaskRunStatus.Completed,
        new TaskMutationSummary(0, 0, 0, 0), PromptType: promptType, PlanId: planId));

    [Fact]
    public void A_plan_and_its_tasks_form_one_group_and_its_tasks_link_back()
    {
        var plan = Guid.NewGuid();
        var tabs = new[]
        {
            Tab(1, "Task", null),
            Tab(2, "Plan", plan),
            Tab(3, "Task", plan),
            Tab(4, "Task", plan),
            Tab(5, "Ask", null),
            Tab(6, "Task", plan)
        };

        SessionHistoryViewModel.GroupPlans(tabs);

        Assert.Equal(new[] { false, false, true, true, false, false }, tabs.Select(t => t.ContinuesPlanGroup));
        Assert.Equal(new[] { false, false, false, true, false, true }, tabs.Select(t => t.EndsPlanGroup)); // the end ticks
        Assert.True(tabs[1].IsPlanHead);
        Assert.False(tabs[1].IsPlanMember);
        Assert.True(tabs[5].IsPlanMember);
        Assert.False(tabs[0].IsInPlan);
    }
}
