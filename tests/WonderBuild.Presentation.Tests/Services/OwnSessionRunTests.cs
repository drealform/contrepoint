using Microsoft.Extensions.DependencyInjection;
using WonderBuild.Core.History;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Llm.PromptCache;
using WonderBuild.Core.Orchestration.Pipelines;
using WonderBuild.Core.Orchestration.Schemas;
using WonderBuild.Presentation.Common.Abstractions;
using WonderBuild.Presentation.Services;
using WonderBuild.Presentation.Staging.Coordination;
using WonderBuild.Presentation.Staging.Services;
using WonderBuild.Presentation.Staging.ViewModels.Components;
using WonderBuild.Presentation.ViewModels.Components;

namespace WonderBuild.Presentation.Tests.Services;

/// <summary>
/// Step 2.4 (b): a run writes to its own staging session and its own history record (docs/plan-feature.md), over the
/// real Presentation container and an in-memory history.
/// </summary>
[Collection("SystemHealthTelemetryTests")]
public sealed class OwnSessionRunTests
{
    private sealed class Harness
    {
        public EphemeralInMemorySessionRepository Repository { get; } = new();
        public IServiceProvider Services { get; }
        public TaskRecord Earlier { get; private set; } = null!;
        public TaskRecord Shown { get; private set; } = null!;
        public RecordingCueSounds Cues { get; } = new();
        public RecordingDesktopNotifications Notifications { get; } = new();
        public WonderBuild.Core.Configuration.UserSettingsManager Settings { get; } = TestSettings.NewManager();

        private Harness(Func<ISessionRepository, ISessionRepository>? wrapRepository = null,
            Action<WonderBuild.Core.Configuration.UserSettings>? settings = null, IMutationStagingDispatcher? editor = null)
        {
            settings?.Invoke(Settings.Current);
            Services = PresentationHost.Create(services =>
            {
                services.AddSingleton(Settings);
                services.AddSingleton<ISessionRepository>(wrapRepository?.Invoke(Repository) ?? Repository);
                services.AddSingleton<ICueSoundPlayer>(Cues);
                services.AddSingleton<IDesktopNotificationService>(Notifications);
            }, editor == null ? null : services => services.AddSingleton(editor));
        }

        public SessionHistoryViewModel History => Services.GetRequiredService<SessionHistoryViewModel>();
        public SessionHistoryService HistoryService => Services.GetRequiredService<SessionHistoryService>();
        public StagingAreaCoordinatorViewModel Staging => Services.GetRequiredService<StagingAreaCoordinatorViewModel>();
        public IStagingSessions Sessions => Services.GetRequiredService<IStagingSessions>();
        public IStagedRunSource StagedRun => Services.GetRequiredService<IStagedRunSource>();
        public PromptExecutionViewModel Prompt => Services.GetRequiredService<PromptExecutionViewModel>();
        public ISessionInteractionGate Gate => Services.GetRequiredService<ISessionInteractionGate>();
        public PromptPipelineCoordinator Pipeline => Prompt.PipelineCoordinator;
        public TokenBudgetViewModel TokenBudget => Services.GetRequiredService<TokenBudgetViewModel>();
        public DiagnosticConsoleViewModel Diagnostics => Services.GetRequiredService<DiagnosticConsoleViewModel>();

        /// <summary>A session with two staged task runs, the later one (one change, s1) shown.</summary>
        /// <param name="wrapRepository">Wraps the store the app writes through (the test still reads <see cref="Repository"/> directly).</param>
        /// <param name="seed">Adds to the saved session before the app starts; it may name another latest tab (the shown task is then not checked).</param>
        public static async Task<Harness> StartAsync(Func<ISessionRepository, ISessionRepository>? wrapRepository = null,
            Func<Harness, Task<Guid?>>? seed = null, Action<WonderBuild.Core.Configuration.UserSettings>? settings = null,
            IMutationStagingDispatcher? editor = null)
        {
            var h = new Harness(wrapRepository, settings, editor);
            var sessionId = Guid.NewGuid();
            h.Earlier = Task(sessionId, 1, "Earlier task", "e1");
            h.Shown = Task(sessionId, 2, "Shown task", "s1");
            await h.Repository.SaveTaskAsync(h.Earlier);
            await h.Repository.SaveTaskAsync(h.Shown);
            var latest = (seed != null ? await seed(h) : null) ?? h.Shown.Id;
            await h.Repository.SaveSessionAsync(new SessionRecord(sessionId, "Own sessions", null, null, DateTime.UtcNow, DateTime.UtcNow,
                2, latest, 3, SessionTokenTotals.Empty, SessionContextState.Empty));
            await h.Repository.SetCurrentSessionIdAsync(sessionId);

            await h.History.InitializeAsync();
            if (latest == h.Shown.Id)
            {
                Assert.Equal(h.Shown.Id, h.StagedRun.StagedRunId);
                Assert.Equal("s1", Assert.Single(h.Staging.OrderedMutationQueue).Id);
            }
            return h;
        }

        /// <summary>A plan task run, filling its own session or the selected one, left generating.</summary>
        public ExecutionRunContext BeginPlanTask(bool inOwnSession, string? profileName = null) =>
            Pipeline.BeginExecution("2. Use the cache", null, AttachmentPhases.Default, new PlanTaskRun(
                Guid.NewGuid(), Guid.NewGuid(), "2. Use the cache", profileName, null, (_, _, _) => System.Threading.Tasks.Task.FromResult(true),
                inOwnSession, TaskNumber: 2));

        /// <summary>The shown task's change (s1) gets its code, so it can be armed or applied.</summary>
        public void GiveShownChangeCode()
        {
            Sessions.Selected.Queue.Find(ScopedMutationId.Direct("s1"))!.ReplacementCode = "void Run() { }";
            Sessions.Selected.SyncEngine();
        }

        /// <summary>The run streams: its Design phase composed, part of its answer, its hydrated file and its token usage.</summary>
        public void Stream(ExecutionRunContext context, string answer, int inputTokens)
        {
            Pipeline.ApplyProgress(new PromptExecutionProgress(string.Empty, HydrationFiles: new[] { "src/hydrated.cs" }), context);
            Pipeline.ApplyProgress(new PromptExecutionProgress(string.Empty,
                StructuredPayload: new PromptCompositionRecord(PhaseId: PipelinePhases.Design, PhaseName: "Design")), context);
            Pipeline.ApplyProgress(new PromptExecutionProgress(answer, Usage: new TokenUsageInfo(inputTokens, 10)), context);
        }

        /// <summary>What the panels show: answer, phase, hydration files, token budget and diagnostics compositions.</summary>
        public (string Answer, string Phase, bool HasHydration, string Context, string[] Phases) Panels() =>
            (Prompt.AgentResponse, Prompt.ActivePhaseLabel, Prompt.HasHydrationFiles, TokenBudget.ContextUsageDisplay,
             Diagnostics.Composition.PhaseCompositions.Select(c => c.PhaseId).ToArray());

        /// <summary>The run's plan arrives (change n1) with a log line, and the run completes.</summary>
        public async Task CompleteWithChangeAsync(ExecutionRunContext context, string changeId)
        {
            Pipeline.ApplyProgress(new PromptExecutionProgress(string.Empty, LogMessage: "own run log line",
                StructuredPayload: Outline(changeId, $"src/{changeId}.cs")), context);
            context.MarkCompleted();
            Pipeline.EndExecution(context);
            await Services.GetRequiredService<IRunHistorySaves>().WhenRunSavedAsync(context.TaskId).WaitAsync(TimeSpan.FromSeconds(30));
            Assert.Equal(TaskRunStatus.Completed, (await Repository.GetTaskAsync(context.TaskId))?.Status);
        }

        public async Task<TaskGraphSnapshot?> SavedSnapshotAsync(Guid taskId)
        {
            var task = await Repository.GetTaskAsync(taskId);
            return string.IsNullOrWhiteSpace(task?.GraphJson) ? null : TaskSnapshotSerializer.Deserialize(task.GraphJson, task.GraphSchemaVersion);
        }
    }

    private static TaskRecord Task(Guid sessionId, int sequence, string prompt, string changeId) => new()
    {
        Id = Guid.NewGuid(),
        SessionId = sessionId,
        Sequence = sequence,
        UserPrompt = prompt,
        PromptType = "Task",
        Status = TaskRunStatus.Completed,
        StartedAtUtc = DateTime.UtcNow,
        GraphJson = ChangeSetJson(changeId)
    };

    private static string ChangeSetJson(string changeId)
    {
        var plan = new ChangeSet("Moderate", "notes", false, string.Empty, Array.Empty<PlanChallenge>(), Array.Empty<PlanAlternative>(),
            new[] { new MutationTarget(changeId, $"src/{changeId}.cs", "d", "Run", MutationAction.ReplaceBlock, "void Run()") });
        return TaskSnapshotSerializer.Serialize(new TaskGraphSnapshot(
            plan, $"Answer {changeId}", null, Array.Empty<string>(), false, Array.Empty<MutationOverlay>(), new[] { ScopedMutationId.Direct(changeId) }));
    }

    private static TaskOutlineSchema Outline(string id, string file) =>
        new(targetChanges: new[] { new TargetChangeItem(id, file, "d", "Run", MutationAction.ReplaceSymbol, string.Empty) });

    private static MutationState? StateOf(TaskGraphSnapshot? snapshot, string changeId) =>
        snapshot?.Mutations.FirstOrDefault(m => m.MutationId == changeId)?.State;

    /// <summary>
    /// The empty session clears the staging area; while it kept the run's tag, the way back took the cleared session for
    /// the live run and showed no changes until a restart.
    /// </summary>
    [Fact]
    public async Task Going_to_an_empty_session_and_back_shows_the_runs_changes_again()
    {
        var h = await Harness.StartAsync();
        var coordinator = h.Services.GetRequiredService<TaskSnapshotCoordinator>();

        await coordinator.CreateSessionAsync();
        Assert.Empty(h.Staging.OrderedMutationQueue);

        await coordinator.SwitchSessionAsync(h.Shown.SessionId);
        Assert.Equal("s1", Assert.Single(h.Staging.OrderedMutationQueue).Id);
        Assert.Equal(h.Shown.Id, h.Staging.SelectedRunId);
    }

    [Fact]
    public async Task A_plan_task_in_its_own_session_leaves_the_shown_task_and_keeps_its_own_history()
    {
        var h = await Harness.StartAsync();
        var shownSession = h.Sessions.Selected;
        var shownGraph = h.Staging.StagingGraph;
        var shownSaved = (await h.Repository.GetTaskAsync(h.Shown.Id))!.GraphJson;

        var context = h.BeginPlanTask(inOwnSession: true);
        await h.CompleteWithChangeAsync(context, "n1");

        // The shown session, its graph and queue, the staged run and the history's active task are as they were.
        Assert.Same(shownSession, h.Sessions.Selected);
        Assert.Same(shownGraph, h.Staging.StagingGraph);
        Assert.Equal("s1", Assert.Single(h.Staging.OrderedMutationQueue).Id);
        Assert.Equal(h.Shown.Id, h.StagedRun.StagedRunId);
        Assert.Equal(h.Shown.Id, h.HistoryService.ActiveTask?.Id);
        Assert.Equal(h.Shown.Id, h.History.SelectedTaskTab?.Id);
        Assert.Equal(shownSaved, (await h.Repository.GetTaskAsync(h.Shown.Id))!.GraphJson);

        // The run filled a new session bound to it, and its own record: listed, with its graph, log and answer.
        var own = h.Sessions.Find(context.TaskId);
        Assert.NotNull(own);
        Assert.NotSame(shownSession, own);
        Assert.Equal("n1", Assert.Single(own!.ActiveQueue).Id);
        Assert.Contains(h.History.TaskTabs, t => t.Id == context.TaskId);

        var record = (await h.Repository.GetTaskAsync(context.TaskId))!;
        Assert.Equal(TaskRunStatus.Completed, record.Status);
        var snapshot = await h.SavedSnapshotAsync(context.TaskId);
        Assert.Equal("n1", Assert.Single(snapshot!.Mutations).MutationId);
        Assert.False(string.IsNullOrWhiteSpace(snapshot.RawAgentResponse));
        Assert.Equal(1, record.MutationSummary.TotalMutations);
        var log = await h.Repository.GetTaskLogAsync(record.LogId!.Value);
        Assert.Contains(log!.Lines, l => l.Contains("own run log line", StringComparison.Ordinal));

        // The plan reads what the run's own session holds, not the shown one.
        Assert.Equal(1, h.Pipeline.StagedItemCount(context.TaskId));
    }

    [Fact]
    public async Task A_run_that_ends_after_another_task_became_active_completes_its_own_record_and_leaves_that_task()
    {
        var h = await Harness.StartAsync();
        var context = h.Pipeline.BeginExecution("A typed prompt", null, AttachmentPhases.Default, promptType: PromptType.Task);
        await h.Services.GetRequiredService<IRunHistorySaves>().WhenRunStartedAsync(context.TaskId).WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(context.TaskId, h.HistoryService.ActiveTask?.Id);
        h.Pipeline.ApplyProgress(new PromptExecutionProgress(string.Empty, LogMessage: "own run log line",
            StructuredPayload: Outline("n1", "src/n1.cs")), context);

        // The history's active task moves on while the run's session is still the shown one.
        await h.HistoryService.SwitchTaskAsync(h.Earlier.Id);
        var earlierGraph = h.HistoryService.ActiveGraphSnapshot;
        var earlierLog = h.HistoryService.ActiveLogDoc;

        context.MarkCompleted();
        h.Pipeline.EndExecution(context);
        await h.Services.GetRequiredService<IRunHistorySaves>().WhenRunSavedAsync(context.TaskId).WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(TaskRunStatus.Completed, (await h.Repository.GetTaskAsync(context.TaskId))?.Status);

        var record = (await h.Repository.GetTaskAsync(context.TaskId))!;
        Assert.Equal("n1", Assert.Single((await h.SavedSnapshotAsync(context.TaskId))!.Mutations).MutationId);
        var log = await h.Repository.GetTaskLogAsync(record.LogId!.Value);
        Assert.Contains(log!.Lines, l => l.Contains("own run log line", StringComparison.Ordinal));

        Assert.Equal(h.Earlier.Id, h.HistoryService.ActiveTask?.Id);
        Assert.Same(earlierGraph, h.HistoryService.ActiveGraphSnapshot);
        Assert.Same(earlierLog, h.HistoryService.ActiveLogDoc);
        Assert.Equal(h.Earlier.GraphJson, (await h.Repository.GetTaskAsync(h.Earlier.Id))!.GraphJson);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_change_in_a_live_session_is_written_once_to_its_own_run(bool shown)
    {
        var h = await Harness.StartAsync();
        // Each write with the state it saved for e1: the setup's own writes (outline, selection) may still land after
        // the clear below, but only the change's write saves e1 as applied.
        var writes = new List<(Guid Id, MutationState? E1)>();
        h.HistoryService.TaskRecordUpdated += t =>
        {
            var saved = string.IsNullOrWhiteSpace(t.GraphJson) ? null : TaskSnapshotSerializer.Deserialize(t.GraphJson, t.GraphSchemaVersion);
            lock (writes) writes.Add((t.Id, StateOf(saved, "e1")));
        };

        // The earlier task is still live in a session of its own: shown (the history's active task unmoved), or not
        // shown while a typed prompt generates.
        h.Staging.BeginRun(h.Earlier.Id, null, inOwnSession: true).AcceptPayload(Outline("e1", "src/e1.cs"));
        var earlierSession = h.Sessions.Find(h.Earlier.Id)!;
        if (shown) Assert.True(h.Staging.SelectRun(h.Earlier.Id));
        var generating = shown ? null : h.Pipeline.BeginExecution("A typed prompt", null, AttachmentPhases.Default);
        var activeBefore = h.HistoryService.ActiveGraphSnapshot;
        lock (writes) writes.Clear();

        await earlierSession.Engine.MarkDoneAsync(ScopedMutationId.Direct("e1"));
        await Eventually.WaitAsync(async () => StateOf(await h.SavedSnapshotAsync(h.Earlier.Id), "e1") == MutationState.Applied);
        await System.Threading.Tasks.Task.Delay(50);

        lock (writes)
        {
            Assert.All(writes, w => Assert.Equal(h.Earlier.Id, w.Id)); // only its own run is written
            Assert.Single(writes, w => w.E1 == MutationState.Applied); // and the change once
        }
        Assert.Same(activeBefore, h.HistoryService.ActiveGraphSnapshot); // the active task's snapshot is untouched

        if (generating != null)
        {
            generating.MarkCompleted();
            h.Pipeline.EndExecution(generating);
        }
    }

    [Fact]
    public async Task Staging_or_opening_a_plan_run_with_a_live_session_selects_it_instead_of_restoring()
    {
        var h = await Harness.StartAsync();
        var context = h.BeginPlanTask(inOwnSession: true);
        await h.CompleteWithChangeAsync(context, "n1");
        var own = h.Sessions.Find(context.TaskId)!;
        var ownGraph = own.Graph;
        var seen = new List<(Guid? Run, string[] Changes)>();
        h.StagedRun.StagedRunChanged += () => seen.Add((h.StagedRun.StagedRunId, h.Staging.WorkflowEngine.Items.Select(i => i.Id.MutationId).ToArray()));

        await h.StagedRun.StagePlanRunAsync(Guid.NewGuid(), context.TaskId);

        Assert.Same(own, h.Sessions.Selected);
        Assert.Same(ownGraph, own.Graph); // shown as it is, not rebuilt from history
        Assert.Equal(context.TaskId, h.StagedRun.StagedRunId);
        Assert.Equal(context.TaskId, h.HistoryService.ActiveTask?.Id);
        var announced = Assert.Single(seen);
        Assert.Equal(context.TaskId, announced.Run);
        Assert.Equal(new[] { "n1" }, announced.Changes); // announced once the engine holds the run's changes

        // Opening its history tab while its live session is shown does not restore over it either.
        await h.Services.GetRequiredService<TaskSnapshotCoordinator>().LoadTaskAsync(context.TaskId);
        Assert.Same(own, h.Sessions.Selected);
        Assert.Same(ownGraph, own.Graph);
    }

    [Fact]
    public async Task Restoring_a_plan_tasks_run_binds_its_plan_task_so_its_session_is_found_by_it()
    {
        var h = await Harness.StartAsync();
        var planned = new PlannedTask { Id = Guid.NewGuid(), Order = 1, Prompt = "Cache store", Status = PlanTaskStatus.Staged, TaskRecordId = h.Earlier.Id };
        var plan = new PlanRecord { Id = Guid.NewGuid(), SessionId = h.Earlier.SessionId, Goal = "Cache", Tasks = new[] { planned }, State = PlanState.Approved };
        await h.Repository.SavePlanAsync(plan);
        await h.Repository.SaveTaskAsync(h.Earlier with { PlanId = plan.Id });

        await h.Services.GetRequiredService<TaskSnapshotCoordinator>().LoadTaskAsync(h.Earlier.Id);

        Assert.Equal(h.Earlier.Id, h.Sessions.Selected.RunId);
        Assert.Equal(planned.Id, h.Sessions.Selected.PlanTaskId);
        Assert.Same(h.Sessions.Selected, h.Sessions.FindByPlanTask(planned.Id));
    }

    /// <summary>The session's plan: its own tab (the planning call), a staged task run by the earlier task, and one task left.</summary>
    private static async Task<(PlanRecord Plan, TaskRecord Tab)> SeedResumablePlanAsync(Harness h, int tabSequence)
    {
        _ = h.Services.GetRequiredService<PlanGraphLink>(); // the app creates it with the window
        var plan = new PlanRecord
        {
            Id = Guid.NewGuid(), SessionId = h.Earlier.SessionId, Goal = "Cache", State = PlanState.Approved,
            Tasks = new[]
            {
                new PlannedTask { Id = Guid.NewGuid(), Order = 0, Prompt = "Cache store", Status = PlanTaskStatus.Staged, TaskRecordId = h.Earlier.Id },
                new PlannedTask { Id = Guid.NewGuid(), Order = 1, Prompt = "Use the cache", Status = PlanTaskStatus.Pending }
            }
        };
        await h.Repository.SavePlanAsync(plan);
        await h.Repository.SaveTaskAsync(h.Earlier with { PlanId = plan.Id });
        var tab = new TaskRecord
        {
            Id = Guid.NewGuid(), SessionId = h.Earlier.SessionId, Sequence = tabSequence, UserPrompt = "Cache", PromptType = "Plan",
            PlanId = plan.Id, Status = TaskRunStatus.Completed, StartedAtUtc = DateTime.UtcNow
        };
        await h.Repository.SaveTaskAsync(tab);
        return (plan, tab);
    }

    [Fact]
    public async Task On_start_a_plain_latest_task_is_shown_with_the_sessions_unfinished_plan_loaded_but_not_in_front()
    {
        PlanRecord plan = null!;
        var h = await Harness.StartAsync(seed: async h =>
        {
            plan = (await SeedResumablePlanAsync(h, tabSequence: 0)).Plan;
            return null;
        });
        var planView = h.Services.GetRequiredService<PlanViewModel>();

        await planView.WhenSettledAsync().WaitAsync(TimeSpan.FromSeconds(30)); // the session's plan, looked up on start
        Assert.Equal(plan.Id, planView.PlanId); // ready to resume from the Plan panel
        Assert.True(planView.CanResume);
        Assert.Null(h.Staging.ShownPlan);
        Assert.Equal(h.Shown.Id, h.StagedRun.StagedRunId);
        Assert.Equal(h.Shown.Id, h.History.SelectedTaskTab?.Id);
    }

    [Fact]
    public async Task On_start_a_plans_own_latest_tab_shows_the_plan_over_its_staged_tasks_run()
    {
        PlanRecord plan = null!;
        TaskRecord tab = null!;
        var h = await Harness.StartAsync(seed: async h =>
        {
            (plan, tab) = await SeedResumablePlanAsync(h, tabSequence: 3);
            return tab.Id;
        });

        // The plan opens through the Plan panel (its open request on start): awaited, not polled.
        await h.Services.GetRequiredService<PlanViewModel>().WhenSettledAsync().WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(plan.Id, h.Staging.ShownPlan?.PlanId);
        Assert.Equal(h.Earlier.Id, h.StagedRun.StagedRunId);
        Assert.Equal("e1", Assert.Single(h.Staging.OrderedMutationQueue).Id);
        Assert.Equal(tab.Id, h.History.SelectedTaskTab?.Id);
    }

    public enum EditorAnswer { AppliedByEventFirst, Applied, Refused, NoAnswerInTime }

    [Theory]
    [InlineData(EditorAnswer.AppliedByEventFirst)] // the editor's status event before its answer, as in the app
    [InlineData(EditorAnswer.Applied)]
    [InlineData(EditorAnswer.Refused)]
    [InlineData(EditorAnswer.NoAnswerInTime)]
    public async Task While_a_direct_apply_is_in_the_editor_a_live_session_may_be_shown_but_history_is_not_restored(EditorAnswer answer)
    {
        var editor = new FakeMutationStagingDispatcher
        {
            DirectApplyResult = answer is EditorAnswer.Applied or EditorAnswer.AppliedByEventFirst,
            DirectApplyFailureStage = answer == EditorAnswer.NoAnswerInTime ? WonderBuild.Core.Ipc.ApplyFailureStages.Unconfirmed : "AstIntegrity",
            DirectApplyFailureReason = answer is EditorAnswer.Refused or EditorAnswer.NoAnswerInTime ? "no" : null
        };
        // The limit counts the applied tasks of the whole test process.
        var h = await Harness.StartAsync(settings: s => s.LimitDirectApply = false, editor: editor);
        var coordinator = h.Services.GetRequiredService<TaskSnapshotCoordinator>();
        Exception? refused = null;
        bool live = false;
        editor.DuringDirectApply = (item, token) =>
        {
            live = h.Gate.CanSelectLiveSession;
            refused = Record.Exception(() => coordinator.LoadTaskAsync(h.Earlier.Id).GetAwaiter().GetResult());
            if (answer == EditorAnswer.AppliedByEventFirst)
            {
                h.Staging.WorkflowEngine.HandleStatusEvent(new WonderBuild.Core.Ipc.MutationStatusEventPayload(
                    item.Id.MutationId, MutationState.Applied, item.FilePath, ArmSessionToken: token));
            }
        };
        // Follow-ups start on this event (the next plan task, the history buttons): the gate must already be open again.
        var openWhenAnnounced = new List<bool>();
        h.Gate.GateStateChanged += () => openWhenAnnounced.Add(h.Gate.CanSwitchTask);

        h.GiveShownChangeCode();
        await h.Staging.DirectApplyMutationAsync(ScopedMutationId.Direct("s1"));

        Assert.Equal(1, editor.DirectApplyCallCount);
        Assert.IsType<InvalidOperationException>(refused);
        Assert.Contains("being applied", refused.Message);
        Assert.True(live);
        Assert.Equal(h.Shown.Id, h.Sessions.Selected.RunId);
        Assert.NotEmpty(openWhenAnnounced);
        Assert.True(openWhenAnnounced[^1]);
        Assert.True(h.Gate.CanSwitchTask);

        await coordinator.LoadTaskAsync(h.Earlier.Id);
        Assert.Equal(h.Earlier.Id, h.Sessions.Selected.RunId);
    }

    [Fact]
    public async Task While_a_change_is_being_armed_history_is_not_restored()
    {
        var editor = new FakeMutationStagingDispatcher { StageAndLocateResult = false };
        var h = await Harness.StartAsync(editor: editor);
        var coordinator = h.Services.GetRequiredService<TaskSnapshotCoordinator>();
        Exception? refused = null;
        editor.DuringStageAndLocate = (_, _) => refused = Record.Exception(() => coordinator.LoadTaskAsync(h.Earlier.Id).GetAwaiter().GetResult());

        h.GiveShownChangeCode();
        await h.Staging.WorkflowEngine.ArmAsync(ScopedMutationId.Direct("s1"));

        Assert.IsType<InvalidOperationException>(refused);
        Assert.Equal(h.Shown.Id, h.Sessions.Selected.RunId);
        Assert.True(h.Gate.CanSwitchTask);
    }

    [Fact]
    public async Task While_a_run_generates_a_live_session_may_be_shown_but_history_is_not_restored()
    {
        var h = await Harness.StartAsync();
        var finished = h.BeginPlanTask(inOwnSession: true);
        await h.CompleteWithChangeAsync(finished, "n1");

        var generating = h.Pipeline.BeginExecution("A typed prompt", null, AttachmentPhases.Default);
        Assert.False(h.Gate.CanSwitchTask);
        Assert.True(h.Gate.CanSelectLiveSession);

        await Assert.ThrowsAsync<InvalidOperationException>(() => h.Services.GetRequiredService<TaskSnapshotCoordinator>().LoadTaskAsync(h.Earlier.Id));
        await h.StagedRun.StagePlanRunAsync(Guid.NewGuid(), finished.TaskId);

        Assert.Equal(finished.TaskId, h.Sessions.Selected.RunId);
        Assert.Equal(finished.TaskId, h.StagedRun.StagedRunId);
        Assert.Equal(PromptPhaseLabels.Background(PromptPhaseLabels.Hydration), h.Prompt.ActivePhaseLabel); // the shown session's own panels

        generating.MarkCompleted();
        h.Pipeline.EndExecution(generating);
    }

    [Fact]
    public async Task A_run_in_its_own_session_leaves_the_shown_sessions_panels_and_names_itself_where_the_phase_is()
    {
        var h = await Harness.StartAsync();
        var before = h.Panels();

        var context = h.BeginPlanTask(inOwnSession: true);
        h.Stream(context, "Background answer", 5000);

        var after = h.Panels();
        Assert.Equal(before.Answer, after.Answer);
        Assert.Equal(before.HasHydration, after.HasHydration);
        Assert.Equal(before.Context, after.Context);
        Assert.Equal(before.Phases, after.Phases);
        Assert.Equal("Design (background)", after.Phase);
        Assert.True(h.Prompt.IsGenerating); // one generation at a time, app-wide

        context.MarkCompleted();
        h.Pipeline.EndExecution(context);
        Assert.Equal(before.Answer, h.Prompt.AgentResponse);
        Assert.Equal(string.Empty, h.Prompt.ActivePhaseLabel);
    }

    [Fact]
    public async Task Selecting_a_session_shows_its_runs_panels_and_selecting_back_shows_the_first_again()
    {
        var h = await Harness.StartAsync();
        var first = h.Sessions.Selected;
        var before = h.Panels();
        var context = h.BeginPlanTask(inOwnSession: true);
        h.Stream(context, "Background answer", 5000);

        Assert.True(h.Staging.SelectRun(context.TaskId));

        var shown = h.Panels();
        Assert.Contains("Background answer", shown.Answer, StringComparison.Ordinal);
        Assert.Equal(PromptPhaseLabels.Design, shown.Phase);
        Assert.True(shown.HasHydration);
        Assert.Equal(new[] { "src/hydrated.cs" }, h.Prompt.HydrationFiles);
        Assert.StartsWith("5,010/", shown.Context, StringComparison.Ordinal);
        Assert.Equal(new[] { PipelinePhases.Design }, shown.Phases);

        Assert.True(h.Sessions.Select(first));
        var back = h.Panels();
        Assert.Equal(before.Answer, back.Answer);
        Assert.Equal("Design (background)", back.Phase);
        Assert.Equal(before.HasHydration, back.HasHydration);
        Assert.Equal(before.Phases, back.Phases);

        context.MarkCompleted();
        h.Pipeline.EndExecution(context);
    }

    [Fact]
    public async Task The_token_budget_uses_the_runs_own_profile()
    {
        var selected = new ModelProviderConfig { ProfileName = "Selected in the UI", ContextWindow = 50_000 };
        var own = new ModelProviderConfig { ProfileName = "Own run profile", ContextWindow = 200_000 };
        {
            var h = await Harness.StartAsync(settings: settings =>
            {
                settings.AgentProfiles.Insert(0, selected);
                settings.AgentProfiles.Add(own);
            });
            var context = h.BeginPlanTask(inOwnSession: false, profileName: own.ProfileName);
            h.Stream(context, "Answer", 19_990);

            Assert.Equal("20K/200K (10.0%)", h.TokenBudget.ContextUsageDisplay);
            Assert.Contains(own.ProfileName, h.TokenBudget.ContextUsageTooltip, StringComparison.Ordinal);

            context.MarkCompleted();
            h.Pipeline.EndExecution(context);
        }
    }

    [Fact]
    public async Task A_plan_task_whose_profile_is_gone_does_not_start_on_another_profile()
    {
        var selected = new ModelProviderConfig { ProfileName = "Selected in the UI", ContextWindow = 50_000 };
        var h = await Harness.StartAsync(settings: settings => settings.AgentProfiles.Insert(0, selected));

        var error = Assert.Throws<InvalidOperationException>(() => h.BeginPlanTask(inOwnSession: false, profileName: "Renamed away"));

        Assert.Contains("'Renamed away' no longer exists", error.Message, StringComparison.Ordinal);
        Assert.False(h.Pipeline.IsGenerating);
    }

    [Fact]
    public async Task A_plan_task_without_a_profile_runs_on_the_one_selected_in_the_ui()
    {
        var h = await Harness.StartAsync();
        var context = h.BeginPlanTask(inOwnSession: false, profileName: null);

        Assert.True(h.Pipeline.IsGenerating);
        context.MarkCompleted();
        h.Pipeline.EndExecution(context);
    }

    [Fact]
    public async Task A_typed_prompt_shows_its_progress_in_the_panels_as_before()
    {
        var h = await Harness.StartAsync();
        var context = h.Pipeline.BeginExecution("A typed prompt", null, AttachmentPhases.Default, promptType: PromptType.Ask);
        Assert.Equal("Thinking...", h.Prompt.AgentResponse);
        Assert.Equal(PromptPhaseLabels.Answering, h.Prompt.ActivePhaseLabel);

        h.Stream(context, "Typed answer", 2990);

        var shown = h.Panels();
        Assert.Equal("Typed answer", shown.Answer);
        Assert.True(shown.HasHydration);
        Assert.StartsWith("3,000/", shown.Context, StringComparison.Ordinal);
        Assert.Equal(new[] { PipelinePhases.Design }, shown.Phases);

        context.MarkCompleted();
        h.Pipeline.EndExecution(context);
        Assert.Equal("Typed answer", h.Prompt.AgentResponse);
        Assert.Equal(string.Empty, h.Prompt.ActivePhaseLabel);
        Assert.False(h.Prompt.IsGenerating);
    }

    [Fact]
    public async Task A_task_run_plays_the_design_hymn_when_its_change_set_arrives_and_the_coding_hymn_when_it_completes()
    {
        // Sounds are on by default in the harness's own settings.
        {
            var h = await Harness.StartAsync();
            var context = h.BeginPlanTask(inOwnSession: true);
            h.Pipeline.ApplyProgress(new PromptExecutionProgress(string.Empty, StructuredPayload: Outline("n1", "src/n1.cs")), context);
            Assert.Equal([CueSound.DesignArrived], h.Cues.Played);

            context.MarkCompleted();
            h.Pipeline.EndExecution(context);
            Assert.Equal([CueSound.DesignArrived, CueSound.CodingDone], h.Cues.Played);
        }
    }

    [Fact]
    public async Task An_ask_plays_the_design_hymn_once_when_it_completes_and_never_the_coding_hymn()
    {
        // Sounds are on by default in the harness's own settings.
        {
            var h = await Harness.StartAsync();
            var context = h.Pipeline.BeginExecution("A typed prompt", null, AttachmentPhases.Default, promptType: PromptType.Ask);
            h.Stream(context, "Typed answer", 100);
            Assert.Empty(h.Cues.Played);

            context.MarkCompleted();
            h.Pipeline.EndExecution(context);
            Assert.Equal([CueSound.DesignArrived], h.Cues.Played);
            Assert.Empty(h.Notifications.Shown);
        }
    }

    [Fact]
    public async Task A_task_run_sends_a_desktop_notification_with_task_snippet_when_enabled()
    {
        {
            var h = await Harness.StartAsync(settings: settings => settings.NotifyOnTaskSynthesized = true);
            var settings = h.Settings.Current;
            var context = h.Pipeline.BeginExecution(
                "Add desktop notifications for Phase 2\nSecond line details",
                null,
                AttachmentPhases.Default,
                promptType: PromptType.Task);
            h.Pipeline.ApplyProgress(new PromptExecutionProgress(string.Empty, StructuredPayload: Outline("n1", "src/n1.cs")), context);

            context.MarkCompleted();
            h.Pipeline.EndExecution(context);

            var shown = Assert.Single(h.Notifications.Shown);
            Assert.Equal("Task ready (1 change)", shown.Title);
            Assert.Equal("Add desktop notifications for Phase 2", shown.Message);

            settings.NotifyOnTaskSynthesized = false;
            var second = h.Pipeline.BeginExecution("Second task", null, AttachmentPhases.Default, promptType: PromptType.Task);
            h.Pipeline.ApplyProgress(new PromptExecutionProgress(string.Empty, StructuredPayload: Outline("n2", "src/n2.cs")), second);
            second.MarkCompleted();
            h.Pipeline.EndExecution(second);

            Assert.Single(h.Notifications.Shown);
        }
    }

    [Fact]
    public void FormatTaskSnippet_ExtractsFirstLineTruncatesAndHandlesBlank()
    {
        Assert.Equal("Changes are ready to review.", DesktopNotificationExtensions.FormatTaskSnippet("   \r\n  "));
        Assert.Equal("First line", DesktopNotificationExtensions.FormatTaskSnippet("\n  First line  \r\nSecond line"));
        Assert.Equal("123456789…", DesktopNotificationExtensions.FormatTaskSnippet("123456789012345", maxLength: 10));
    }

    [Fact]
    public async Task A_finished_run_reports_when_its_history_record_is_written()
    {
        var store = new HeldTaskSaves();
        var h = await Harness.StartAsync(store.Wrap);
        var runSaves = h.Services.GetRequiredService<IRunHistorySaves>();
        var context = h.Pipeline.BeginExecution("A typed prompt", null, AttachmentPhases.Default, promptType: PromptType.Task);
        await h.Services.GetRequiredService<IRunHistorySaves>().WhenRunStartedAsync(context.TaskId).WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(context.TaskId, h.HistoryService.ActiveTask?.Id);
        h.Pipeline.ApplyProgress(new PromptExecutionProgress(string.Empty, StructuredPayload: Outline("n1", "src/n1.cs")), context);

        store.Hold = true;
        context.MarkCompleted();
        h.Pipeline.EndExecution(context);

        // The run has ended; its record is not written yet, and the wait says so.
        var saved = runSaves.WhenRunSavedAsync(context.TaskId);
        Assert.False(saved.IsCompleted);
        Assert.NotEqual(TaskRunStatus.Completed, (await h.Repository.GetTaskAsync(context.TaskId))?.Status);

        store.Release();
        await saved.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(TaskRunStatus.Completed, (await h.Repository.GetTaskAsync(context.TaskId))?.Status);
        Assert.True(runSaves.WhenRunSavedAsync(context.TaskId).IsCompleted);
    }

    [Fact]
    public async Task Closing_while_a_finished_run_is_still_being_written_fits_the_apps_exit_budget()
    {
        var store = new HeldTaskSaves();
        var h = await Harness.StartAsync(store.Wrap);
        var context = h.Pipeline.BeginExecution("A typed prompt", null, AttachmentPhases.Default, promptType: PromptType.Task);
        await h.Services.GetRequiredService<IRunHistorySaves>().WhenRunStartedAsync(context.TaskId).WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(context.TaskId, h.HistoryService.ActiveTask?.Id);
        store.Hold = true;
        context.MarkCompleted();
        h.Pipeline.EndExecution(context);

        // The production budget fits in the 3 s exit teardown; the test uses a shorter budget to verify both waits share it.
        Assert.True(TaskSnapshotCoordinator.DefaultLifecycleDrainBudget <= TimeSpan.FromSeconds(1.5));
        var coordinator = h.Services.GetRequiredService<TaskSnapshotCoordinator>();
        coordinator.LifecycleDrainBudget = TimeSpan.FromMilliseconds(120);
        var closing = System.Diagnostics.Stopwatch.StartNew();
        await coordinator.DisposeAsync();

        // The planned waits here come to about 1.1 s (the 120 ms drain, then up to 0.5 s each for the history flush and
        // its lock); the bound is the apps' 3 s exit teardown, which is what a close must fit in.
        Assert.True(closing.Elapsed < TimeSpan.FromSeconds(3), $"closing took {closing.Elapsed}");
        store.Release();
    }

    /// <summary>Passes every call to the wrapped store; while <see cref="Hold"/> is set, task saves wait for <see cref="Release"/>.</summary>
    public class HeldTaskSaves : System.Reflection.DispatchProxy
    {
        private ISessionRepository _inner = null!;
        private readonly TaskCompletionSource _released = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private HeldTaskSaves _state = null!;

        public bool Hold { get; set; }

        public void Release() => _released.TrySetResult();

        public ISessionRepository Wrap(ISessionRepository inner)
        {
            var proxy = Create<ISessionRepository, HeldTaskSaves>();
            var self = (HeldTaskSaves)(object)proxy;
            self._inner = inner;
            self._state = this;
            return proxy;
        }

        protected override object? Invoke(System.Reflection.MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod!.Name == nameof(ISessionRepository.SaveTaskAsync) && _state.Hold)
            {
                return SaveAfterReleaseAsync(targetMethod, args);
            }

            return targetMethod.Invoke(_inner, args);
        }

        private async System.Threading.Tasks.Task SaveAfterReleaseAsync(System.Reflection.MethodInfo method, object?[]? args)
        {
            await _state._released.Task;
            await (System.Threading.Tasks.Task)method.Invoke(_inner, args)!;
        }
    }

    private sealed class RecordingDesktopNotifications : IDesktopNotificationService
    {
        public List<(string Title, string Message)> Shown { get; } = [];

        public void NotifyIfUnfocused(string title, string message) => Shown.Add((title, message));
    }

    private sealed class RecordingCueSounds : ICueSoundPlayer
    {
        public List<CueSound> Played { get; } = [];

        public void Play(CueSound cue) => Played.Add(cue);

        public Task PlayAsync(CueSound cue, CancellationToken cancellationToken = default)
        {
            Play(cue);
            return System.Threading.Tasks.Task.CompletedTask;
        }
    }
}
