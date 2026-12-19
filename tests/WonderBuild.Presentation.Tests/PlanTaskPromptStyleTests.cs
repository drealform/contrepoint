using Microsoft.Extensions.DependencyInjection;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.History;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Models;
using WonderBuild.Core.Orchestration.Pipelines.Phases;
using WonderBuild.Core.Orchestration.Plans;
using WonderBuild.Core.Orchestration.Schemas;
using WonderBuild.Presentation.Services;
using WonderBuild.Presentation.ViewModels.Components;

namespace WonderBuild.Presentation.Tests;

/// <summary>
/// Plan mode's "Tasks: Direction | Exact" choice (1.0.3 item 10): saved in the settings, carried by a Plan run, kept on
/// the plan it drafts, and used again by a re-plan of that plan.
/// </summary>
public sealed class PlanTaskPromptStyleTests
{
    private static readonly DateTime Now = new(2026, 12, 18, 12, 0, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData("Direction", PlanTaskPromptStyle.Direction)]
    [InlineData("exact", PlanTaskPromptStyle.Exact)]
    [InlineData("NoSuchStyle", PlanTaskPromptStyle.Direction)]
    [InlineData("1", PlanTaskPromptStyle.Direction)]
    [InlineData("", PlanTaskPromptStyle.Direction)]
    [InlineData(null, PlanTaskPromptStyle.Direction)]
    public void A_saved_style_is_restored_or_falls_back_to_Direction(string? saved, PlanTaskPromptStyle expected) =>
        Assert.Equal(expected, PlanTaskPromptStyles.ParseOrDefault(saved));

    [Fact]
    public async Task The_chosen_style_is_saved_and_restored()
    {
        var folder = Path.Combine(Path.GetTempPath(), "wb_test_" + Guid.NewGuid().ToString("N"));
        try
        {
            var settings = new UserSettingsManager(folder);
            using var vm = new AgentConfigViewModel(new AgentProfileService(new LlmServiceFactory(settings), settings), settingsManager: settings);
            Assert.Equal(PlanTaskPromptStyle.Direction, vm.SelectedPlanTaskPromptStyle);
            Assert.Equal("Direction", settings.Current.LastPlanTaskPromptStyle);

            vm.SelectedPlanTaskPromptStyle = PlanTaskPromptStyle.Exact;
            Assert.Contains("Tasks: Exact", vm.PlanTaskPromptStyleToolTip);
            await Eventually.WaitAsync(() => SavedSettings.Read(folder)?.LastPlanTaskPromptStyle == "Exact");

            var restoredSettings = new UserSettingsManager(folder);
            using var restored = new AgentConfigViewModel(new AgentProfileService(new LlmServiceFactory(restoredSettings), restoredSettings), settingsManager: restoredSettings);
            restored.RefreshFromSettings();
            Assert.Equal(PlanTaskPromptStyle.Exact, restored.SelectedPlanTaskPromptStyle);
        }
        finally
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void A_drafted_plan_keeps_the_style_it_was_planned_with_and_a_replan_takes_it()
    {
        var received = new PlanDraftReceived(Guid.NewGuid(), Guid.NewGuid(), "Add a cache", null, null,
            new PlanDraftOutcome(new PlanDraftSchema(PlanLevel.Low, "One step.", null,
                new[] { new PlanDraftTask("t1", "Cache", "Add the cache.", null, null, PlanLevel.Low, null) }), Array.Empty<PlanDraftIssue>(), null),
            TaskPromptStyle: PlanTaskPromptStyle.Exact);

        var plan = PlanDraftMapper.ToDraft(received, Guid.NewGuid(), Now);
        Assert.Equal("Exact", plan.TaskPromptStyle);

        var run = PlanRevision.Prepare(plan, "Split it.", new Dictionary<Guid, string>());
        Assert.Equal(PlanTaskPromptStyle.Exact, run.TaskPromptStyle);
    }

    [Fact]
    public void A_plan_from_before_the_choice_has_no_style_of_its_own()
    {
        var run = PlanRevision.Prepare(Plan(taskPromptStyle: null), "Split it.", new Dictionary<Guid, string>());

        Assert.Null(run.TaskPromptStyle);
    }

    [Fact]
    public void A_plan_run_takes_the_prompt_bars_style_and_a_replan_takes_its_plans()
    {
        var sp = PresentationHost.Create(s => s.AddSingleton(TestSettings.NewManager()));
        var agentConfig = sp.GetRequiredService<AgentConfigViewModel>();
        var pipeline = sp.GetRequiredService<PromptExecutionViewModel>().PipelineCoordinator;
        agentConfig.SelectedPromptType = PromptType.Plan;
        agentConfig.SelectedPlanTaskPromptStyle = PlanTaskPromptStyle.Exact;

        Assert.Equal(PlanTaskPromptStyle.Exact, pipeline.BeginExecution("Plan it", null, AttachmentPhases.Default).PlanTaskPromptStyle);

        var directionPlan = PlanRevision.Prepare(Plan("Direction"), "Split it.", new Dictionary<Guid, string>());
        Assert.Equal(PlanTaskPromptStyle.Direction,
            pipeline.BeginExecution("Re-plan", null, AttachmentPhases.Default, revision: directionPlan).PlanTaskPromptStyle);

        // A plan from before the choice re-plans with the prompt bar's current choice.
        var olderPlan = PlanRevision.Prepare(Plan(taskPromptStyle: null), "Split it.", new Dictionary<Guid, string>());
        Assert.Equal(PlanTaskPromptStyle.Exact,
            pipeline.BeginExecution("Re-plan", null, AttachmentPhases.Default, revision: olderPlan).PlanTaskPromptStyle);
    }

    private static PlanRecord Plan(string? taskPromptStyle)
    {
        var task = new PlannedTask(Guid.NewGuid(), 0, "Do it.", null, null, Array.Empty<Guid>(), false, null, null,
            PlanTaskStatus.Pending, null, Title: "Step", ChallengeLevel: "Low");
        return new PlanRecord(Guid.NewGuid(), Guid.NewGuid(), "Add a cache", Now, Now, null, null, false, new[] { task },
            "Low", "One step.", null, PlanState.Draft, TaskPromptStyle: taskPromptStyle);
    }
}
