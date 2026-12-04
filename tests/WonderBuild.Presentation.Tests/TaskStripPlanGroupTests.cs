using WonderBuild.Core.History;
using WonderBuild.Presentation.ViewModels.Components;

namespace WonderBuild.Presentation.Tests;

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
