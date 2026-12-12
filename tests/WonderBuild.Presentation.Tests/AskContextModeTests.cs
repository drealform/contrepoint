using Microsoft.Extensions.DependencyInjection;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.History;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Llm.PromptCache;
using WonderBuild.Core.Orchestration.Schemas;
using WonderBuild.Presentation.Common;
using WonderBuild.Presentation.Services;
using WonderBuild.Presentation.Staging.ViewModels.Components;
using WonderBuild.Presentation.Staging.ViewModels.Graph;
using WonderBuild.Presentation.ViewModels.Components;

namespace WonderBuild.Presentation.Tests;

/// <summary>Ask context modes, step 1 (docs/ask-context-modes.md), over the real Presentation container.</summary>
[Collection("SystemHealthTelemetryTests")]
public sealed class AskContextModeTests
{
    private sealed class Harness
    {
        public EphemeralInMemorySessionRepository Repository { get; } = new();
        public IServiceProvider Services { get; }

        public Harness()
        {
            Services = PresentationHost.Create(services => services.AddSingleton<ISessionRepository>(Repository));
        }

        public SessionHistoryViewModel History => Services.GetRequiredService<SessionHistoryViewModel>();
        public PromptExecutionViewModel Prompt => Services.GetRequiredService<PromptExecutionViewModel>();
        public PromptPipelineCoordinator Pipeline => Prompt.PipelineCoordinator;
        public AgentConfigViewModel AgentConfig => Services.GetRequiredService<AgentConfigViewModel>();
        public IStagingAreaCoordinator Staging => Services.GetRequiredService<IStagingAreaCoordinator>();
        public PromptCacheLedger Ledger => Services.GetRequiredService<PromptCacheLedger>();

        /// <summary>Runs one prompt of <paramref name="type"/> to completion and waits until history saved it.</summary>
        public async Task<TaskRecord> RunAsync(PromptType type, string prompt, Action<ExecutionRunContext>? stream = null)
        {
            AgentConfig.SelectedPromptType = type;
            var context = Pipeline.BeginExecution(prompt, null, AttachmentPhases.Default);
            // The run's record and tab are created when its start reaches history: awaited, not polled.
            await Services.GetRequiredService<IRunHistorySaves>().WhenRunStartedAsync(context.TaskId).WaitAsync(TimeSpan.FromSeconds(30));
            Assert.Contains(History.TaskTabs, t => t.Id == context.TaskId);
            stream?.Invoke(context);
            Pipeline.ApplyProgress(new PromptExecutionProgress("The answer."), context);
            context.MarkCompleted();
            Pipeline.EndExecution(context);
            // The run's history write, awaited directly: it ends when the record is saved, however slow the machine.
            // The limit only stops a broken run from hanging the test run.
            await Services.GetRequiredService<IRunHistorySaves>().WhenRunSavedAsync(context.TaskId).WaitAsync(TimeSpan.FromSeconds(30));
            var saved = (await Repository.GetTaskAsync(context.TaskId))!;
            Assert.Equal(TaskRunStatus.Completed, saved.Status);
            return saved;
        }
    }

    private static TaskOutlineSchema Outline(string id, string file) =>
        new(targetChanges: new[] { new TargetChangeItem(id, file, "d", "Run", MutationAction.ReplaceSymbol, string.Empty) });

    // --- Context snapshot: Task runs only (Context rule) ---

    [Fact]
    public async Task An_ask_records_no_context_snapshot_while_a_task_does()
    {
        var h = new Harness();
        await h.History.InitializeAsync();
        h.Ledger.StoreActiveRunContext(new LedgerSnapshot("sys", string.Empty), new RunSegment("the earlier task's context"));

        // A task run stores its own context as it starts (the engine names it after the run).
        var task = await h.RunAsync(PromptType.Task, "A task", context =>
            h.Ledger.StoreActiveRunContext(new LedgerSnapshot("sys", string.Empty), new RunSegment("this task's context"), context.TaskId));
        var ask = await h.RunAsync(PromptType.Ask, "A question");
        var plan = await h.RunAsync(PromptType.Plan, "A goal");

        Assert.NotNull(task.ContextId);
        Assert.Null(ask.ContextId);
        Assert.Null(plan.ContextId);
    }

    [Fact]
    public async Task A_task_that_read_no_context_does_not_save_the_previous_runs_context_as_its_own()
    {
        var h = new Harness();
        await h.History.InitializeAsync();
        var earlier = await h.RunAsync(PromptType.Task, "An earlier task", context =>
            h.Ledger.StoreActiveRunContext(new LedgerSnapshot("sys", string.Empty), new RunSegment("the earlier task's context"), context.TaskId));
        Assert.NotNull(earlier.ContextId);

        // This run ended before it read any context (its client could not be set up, say).
        var failed = await h.RunAsync(PromptType.Task, "A task that read nothing");

        Assert.Null(failed.ContextId);
    }

    // --- Phase 2 files reach the change set ---

    [Fact]
    public async Task Files_reported_after_the_plan_arrived_are_kept_on_the_change_set_and_its_snapshot()
    {
        var h = new Harness();
        await h.History.InitializeAsync();

        var task = await h.RunAsync(PromptType.Task, "A task", context =>
        {
            h.Pipeline.ApplyProgress(new PromptExecutionProgress(string.Empty, HydrationFiles: new[] { "src/a.cs" }), context);
            h.Pipeline.ApplyProgress(new PromptExecutionProgress(string.Empty, StructuredPayload: Outline("m1", "src/a.cs")), context);
            h.Pipeline.ApplyProgress(new PromptExecutionProgress(string.Empty, HydrationFiles: new[] { "src/a.cs", "src/b.cs" }), context);
        });

        Assert.Equal(new[] { "src/a.cs", "src/b.cs" }, h.Staging.CurrentChangeSet!.HydratedFiles);
        var saved = TaskSnapshotSerializer.Deserialize(task.GraphJson!, task.GraphSchemaVersion);
        Assert.Equal(new[] { "src/a.cs", "src/b.cs" }, saved!.ChangeSet!.HydratedFiles);
    }

    // --- The saved mode (AC-5) ---

    [Theory]
    [InlineData("SelectedTaskContext", AskContextMode.SelectedTaskContext)]
    [InlineData("selectedtaskcontext", AskContextMode.SelectedTaskContext)]
    [InlineData("Outline", AskContextMode.Outline)]
    [InlineData("OwnHydration", AskContextMode.OwnHydration)]
    [InlineData("NoSuchMode", AskContextMode.Outline)]
    [InlineData("1", AskContextMode.Outline)]
    [InlineData("", AskContextMode.Outline)]
    [InlineData(null, AskContextMode.Outline)]
    public void The_last_ask_context_mode_is_restored_or_falls_back_to_the_outline(string? saved, AskContextMode expected) =>
        Assert.Equal(expected, AgentConfigViewModel.RestoreLastAskContextMode(saved));

    [Fact]
    public async Task The_chosen_mode_is_saved_and_restored()
    {
        var folder = Path.Combine(Path.GetTempPath(), "wb_test_" + Guid.NewGuid().ToString("N"));
        try
        {
            var settings = new UserSettingsManager(folder);
            using var vm = new AgentConfigViewModel(new AgentProfileService(new LlmServiceFactory(settings), settings), settingsManager: settings);
            Assert.Equal("Outline", settings.Current.LastAskContextMode);
            Assert.Equal(AskContextMode.Outline, vm.SelectedAskContextMode);

            vm.SelectedAskContextMode = AskContextMode.SelectedTaskContext;
            await Eventually.WaitAsync(() => SavedSettings.Read(folder)?.LastAskContextMode == "SelectedTaskContext");

            var restoredSettings = new UserSettingsManager(folder);
            using var restored = new AgentConfigViewModel(new AgentProfileService(new LlmServiceFactory(restoredSettings), restoredSettings), settingsManager: restoredSettings);
            restored.RefreshFromSettings();
            Assert.Equal(AskContextMode.SelectedTaskContext, restored.SelectedAskContextMode);
        }
        finally
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public async Task A_chosen_mode_that_cannot_run_falls_back_to_the_outline_without_saving_the_fallback()
    {
        var folder = Path.Combine(Path.GetTempPath(), "wb_test_" + Guid.NewGuid().ToString("N"));
        try
        {
            var settings = new UserSettingsManager(folder);
            using var vm = new AgentConfigViewModel(new AgentProfileService(new LlmServiceFactory(settings), settings), settingsManager: settings);
            vm.SelectedAskContextMode = AskContextMode.ContinueChat;
            await Eventually.WaitAsync(() => SavedSettings.Read(folder)?.LastAskContextMode == "ContinueChat");

            vm.SetContinueChatUnavailableReason("The selected task has no kept chat.");
            Assert.Equal(AskContextMode.Outline, vm.SelectedAskContextMode);
            Assert.False(vm.IsAskContextModeUnavailable);

            vm.SetContinueChatUnavailableReason(null);
            Assert.Equal(AskContextMode.ContinueChat, vm.SelectedAskContextMode);
            Assert.Equal("ContinueChat", new UserSettingsManager(folder).Current.LastAskContextMode);
        }
        finally
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        }
    }

    // --- Which files (AC-1) ---

    private static ChangeSet ChangeSetReading(params string[] files) =>
        new ChangeSet("Moderate", "notes", false, string.Empty, Array.Empty<PlanChallenge>(), Array.Empty<PlanAlternative>(),
            new[] { new MutationTarget("m1", "src/a.cs", "d", "Run", MutationAction.ReplaceBlock, "void Run()") })
        { HydratedFiles = files };

    private static StagingAreaCoordinatorViewModel StagingArea(Harness h) => h.Services.GetRequiredService<StagingAreaCoordinatorViewModel>();

    [Fact]
    public void The_selected_task_files_are_the_reported_ones_else_the_change_sets_else_none()
    {
        var reported = new RunDisplayState { HydrationFiles = new[] { "src/reported.cs" }, HasHydrationFiles = true };
        var reportedNone = new RunDisplayState { HydrationFiles = Array.Empty<string>(), HasHydrationFiles = true };
        var notReported = new RunDisplayState();
        var changeSet = ChangeSetReading("src/restored.cs");

        Assert.Equal(new[] { "src/reported.cs" }, AskContextSelection.SelectedTaskFiles(reported, changeSet));
        Assert.Equal(new[] { "src/restored.cs" }, AskContextSelection.SelectedTaskFiles(reportedNone, changeSet));
        Assert.Equal(new[] { "src/restored.cs" }, AskContextSelection.SelectedTaskFiles(notReported, changeSet));
        Assert.Empty(AskContextSelection.SelectedTaskFiles(notReported, ChangeSetReading()));
        Assert.Empty(AskContextSelection.SelectedTaskFiles(notReported, null));
    }

    [Fact]
    public void A_task_put_in_the_selected_session_drops_the_previous_runs_reported_files()
    {
        var h = new Harness();
        h.Staging.SelectedDisplay.HydrationFiles = new[] { "src/previous-run.cs" };
        h.Staging.SelectedDisplay.HasHydrationFiles = true;

        h.Staging.BeginRun(Guid.NewGuid(), null, inOwnSession: false);
        StagingArea(h).BuildInitialGraph(ChangeSetReading("src/restored.cs"));

        Assert.Equal(new[] { "src/restored.cs" }, AskContextSelection.SelectedTaskFiles(h.Staging.SelectedDisplay, h.Staging.CurrentChangeSet));
    }

    [Fact]
    public async Task An_ask_restored_from_history_does_not_offer_the_previously_shown_tasks_files_or_chat()
    {
        var h = new Harness();
        await h.History.InitializeAsync();
        var ask = await h.RunAsync(PromptType.Ask, "A question");
        await h.RunAsync(PromptType.Task, "A task", context =>
        {
            h.Pipeline.ApplyProgress(new PromptExecutionProgress(string.Empty, HydrationFiles: new[] { "src/task.cs" }), context);
            h.Pipeline.ApplyProgress(new PromptExecutionProgress(string.Empty, StructuredPayload: Outline("m1", "src/task.cs")), context);
        });
        Assert.NotNull(h.Staging.CurrentChangeSet);

        h.History.SelectTaskTabCommand.Execute(h.History.TaskTabs.Single(t => t.Id == ask.Id));
        // Restored once its answer is shown (the run is bound to the session before that).
        await Eventually.WaitAsync(() => h.Staging.SelectedRunId == ask.Id
            && (h.Staging.ChangeSetGraph as StagingGraph)?.Vertices.OfType<AskResponseVertex>().Any() == true);

        Assert.Null(h.Staging.CurrentChangeSet);
        Assert.Empty(AskContextSelection.SelectedTaskFiles(h.Staging.SelectedDisplay, h.Staging.CurrentChangeSet));
        Assert.Null(AskContextSelection.SelectedTaskChat(h.Staging.SelectedDisplay, h.Staging.CurrentChangeSet));
        Assert.Equal(AskContextSelection.NoFiles, h.AgentConfig.SelectedTaskContextUnavailableReason);
    }

    // --- The Ask request ---

    [Fact]
    public async Task An_ask_in_selected_task_context_carries_the_files_read_before_the_run_cleared_them()
    {
        var h = new Harness();
        await h.History.InitializeAsync();
        await h.RunAsync(PromptType.Task, "A task", context =>
            h.Pipeline.ApplyProgress(new PromptExecutionProgress(string.Empty, HydrationFiles: new[] { "src/a.cs", "src/b.cs" }), context));

        h.AgentConfig.SelectedPromptType = PromptType.Ask;
        h.AgentConfig.SetSelectedTaskContextUnavailableReason(null); // as with the editor connected
        h.AgentConfig.SelectedAskContextMode = AskContextMode.SelectedTaskContext;
        var ask = h.Pipeline.BeginExecution("What does it do?", null, AttachmentPhases.Default);

        Assert.Equal(AskContextMode.SelectedTaskContext, ask.AskContext!.Mode);
        Assert.Equal(new[] { "src/a.cs", "src/b.cs" }, ask.AskContext.Files);
        Assert.False(h.Prompt.HasHydrationFiles);
    }

    [Fact]
    public void An_ask_whose_chosen_task_context_cannot_run_is_sent_with_the_outline()
    {
        var h = new Harness();
        _ = h.Pipeline; // the pipeline keeps the reason current from its construction on: the task read no files
        h.AgentConfig.SelectedPromptType = PromptType.Ask;
        h.AgentConfig.SelectedAskContextMode = AskContextMode.SelectedTaskContext;

        var ask = h.Pipeline.BeginExecution("What does it do?", null, AttachmentPhases.Default);

        Assert.Equal(AskContextMode.Outline, h.AgentConfig.SelectedAskContextMode);
        Assert.Null(ask.AskContext);
    }

    [Theory]
    [InlineData(PromptType.Ask, AskContextMode.Outline)]
    [InlineData(PromptType.Task, AskContextMode.SelectedTaskContext)]
    [InlineData(PromptType.Plan, AskContextMode.SelectedTaskContext)]
    public void The_outline_and_every_other_prompt_type_carry_no_ask_context(PromptType type, AskContextMode mode)
    {
        var h = new Harness();
        h.Staging.SelectedDisplay.HydrationFiles = new[] { "src/a.cs" };
        h.Staging.SelectedDisplay.HasHydrationFiles = true;
        h.AgentConfig.SelectedPromptType = type;
        h.AgentConfig.SelectedAskContextMode = mode;

        var run = h.Pipeline.BeginExecution("Prompt", null, AttachmentPhases.Default);

        Assert.Null(run.AskContext);
    }

    // --- Availability (AC-7): a mode that cannot run shows why; the outline is selected until it can ---

    [Theory]
    [InlineData(0, true, AskContextSelection.NoFiles)]
    [InlineData(0, false, AskContextSelection.NoFiles)]
    [InlineData(1, false, AskContextSelection.NoEditor)]
    [InlineData(1, true, null)]
    public void The_selected_task_context_says_why_it_cannot_run(int fileCount, bool editorConnected, string? expected) =>
        Assert.Equal(expected, AskContextSelection.UnavailableReason(Enumerable.Repeat("src/a.cs", fileCount).ToArray(), editorConnected));

    [Fact]
    public void The_reason_follows_the_selected_task_and_the_chosen_mode_returns_once_it_can_run()
    {
        var h = new Harness();
        _ = h.Pipeline; // the pipeline keeps the reason current from its construction on
        var agent = h.AgentConfig;
        var option = agent.AskContextModeOptions.Single(o => o.Mode == AskContextMode.SelectedTaskContext);
        agent.SelectedAskContextMode = AskContextMode.SelectedTaskContext;

        // It cannot run: the option says why and the outline (which always runs) is selected instead.
        Assert.Equal(AskContextSelection.NoFiles, agent.SelectedTaskContextUnavailableReason);
        Assert.False(option.IsAvailable);
        Assert.Equal(AskContextSelection.NoFiles, option.ToolTip);
        Assert.Equal(AskContextMode.Outline, agent.SelectedAskContextMode);
        Assert.False(agent.IsAskContextModeUnavailable);
        Assert.Equal(agent.AskContextModeOptions[0].Description, agent.AskContextChipToolTip);

        // A run reports its files: only the editor (not connected in the test container) is missing now.
        var run = h.Pipeline.BeginExecution("A task", null, AttachmentPhases.Default, promptType: PromptType.Task);
        h.Pipeline.ApplyProgress(new PromptExecutionProgress(string.Empty, HydrationFiles: new[] { "src/a.cs" }), run);

        Assert.Equal(AskContextSelection.NoEditor, agent.SelectedTaskContextUnavailableReason);
        Assert.Equal(AskContextMode.Outline, agent.SelectedAskContextMode);

        // Once it can run, the chosen mode is selected again.
        agent.SetSelectedTaskContextUnavailableReason(null);
        Assert.Equal(AskContextMode.SelectedTaskContext, agent.SelectedAskContextMode);
        Assert.Equal(option.Description, agent.AskContextChipToolTip);
    }

    [Fact]
    public void Own_hydration_is_offered_and_unavailable_while_the_editor_is_disconnected()
    {
        var h = new Harness();
        _ = h.Pipeline; // the pipeline keeps the reason current from its construction on
        var agent = h.AgentConfig;
        var option = agent.AskContextModeOptions.Single(o => o.Mode == AskContextMode.OwnHydration);

        Assert.Equal("Find files", option.Title);
        Assert.Equal("Finds the files for this question first (one extra model call), then answers.", option.Description);
        Assert.Equal(AskContextMode.OwnHydration, agent.AskContextModeOptions[2].Mode); // Continue chat follows it

        // The editor is not connected in the test container.
        Assert.Equal(AskContextSelection.NoEditor, agent.OwnHydrationUnavailableReason);
        Assert.False(option.IsAvailable);
        Assert.Equal(AskContextSelection.NoEditor, option.ToolTip);

        agent.SelectedAskContextMode = AskContextMode.OwnHydration;
        Assert.Equal(AskContextMode.Outline, agent.SelectedAskContextMode);
        Assert.False(agent.IsAskContextModeUnavailable);

        agent.SetOwnHydrationUnavailableReason(null);
        Assert.True(option.IsAvailable);
        Assert.Equal(AskContextMode.OwnHydration, agent.SelectedAskContextMode);
        Assert.Equal(option.Description, agent.AskContextChipToolTip);
    }

    [Theory]
    [InlineData(true, null)]
    [InlineData(false, AskContextSelection.NoEditor)]
    public void Own_hydration_needs_only_the_editor(bool editorConnected, string? expected) =>
        Assert.Equal(expected, AskContextSelection.OwnHydrationUnavailableReason(editorConnected));

    [Fact]
    public void An_ask_with_own_hydration_carries_the_mode_and_no_files()
    {
        var h = new Harness();
        h.Staging.SelectedDisplay.HydrationFiles = new[] { "src/a.cs" };
        h.Staging.SelectedDisplay.HasHydrationFiles = true;
        h.AgentConfig.SelectedPromptType = PromptType.Ask;
        _ = h.Pipeline;
        h.AgentConfig.SetOwnHydrationUnavailableReason(null); // as with the editor connected
        h.AgentConfig.SelectedAskContextMode = AskContextMode.OwnHydration;

        var ask = h.Pipeline.BeginExecution("What does it do?", null, AttachmentPhases.Default);

        Assert.Equal(AskContextMode.OwnHydration, ask.AskContext!.Mode);
        Assert.Empty(ask.AskContext.Files);
        Assert.Equal(PromptPhaseLabels.Hydration, ask.Display.PhaseLabel);
    }

    [Fact]
    public void Clearing_the_staging_area_makes_the_selected_task_context_unavailable_again()
    {
        var h = new Harness();
        _ = h.Pipeline; // the pipeline keeps the reason current from its construction on
        StagingArea(h).BuildInitialGraph(ChangeSetReading("src/restored.cs"));
        Assert.Equal(AskContextSelection.NoEditor, h.AgentConfig.SelectedTaskContextUnavailableReason);

        h.Staging.Clear();

        Assert.Equal(AskContextSelection.NoFiles, h.AgentConfig.SelectedTaskContextUnavailableReason);
    }
}
