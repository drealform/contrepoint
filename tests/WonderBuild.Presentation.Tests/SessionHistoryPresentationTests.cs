using WonderBuild.Presentation.Staging.ViewModels.Components;
using WonderBuild.Presentation.Staging.ViewModels.Graph;
using Microsoft.Extensions.DependencyInjection;
using WonderBuild.Core.History;
using WonderBuild.Core.Ipc;
using WonderBuild.Presentation.Services;
using WonderBuild.Presentation.ViewModels;
using WonderBuild.Presentation.ViewModels.Components;

namespace WonderBuild.Presentation.Tests;

[Collection("SystemHealthTelemetryTests")]
public sealed class SessionHistoryPresentationTests
{
    public enum TaskOutcome
    {
        Completed,
        UserCancelled,
        TimedOut,
        CancelledDuringPlanStreaming
    }

    [Fact]
    public async Task HistoricalAttachment_UsesMetadataUntilItsContentIsRequested()
    {
        var harness = new SessionHistoryHarness();
        byte[] bytes = [1, 2, 3, 4];
        string base64 = Convert.ToBase64String(bytes);
        string hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(base64)));
        await harness.SeedSessionAsync("Attachments", SessionHistoryHarness.Task("Attached file") with
        {
            Attachments = [new TaskAttachmentRecord("test.bin", "application/octet-stream", AttachmentKind.BinaryDocument, bytes.Length, hash, 50)]
        });

        await harness.InitializeAsync();
        var item = Assert.Single(harness.Prompt.AttachmentTray.Items);
        Assert.Equal(bytes.Length, item.ByteLength);
        Assert.Equal(50, item.EstimatedTokens);
        await harness.Repository.SaveBlobAsync(base64);

        var loaded = await PromptAttachmentTrayViewModel.LoadAttachmentsAsync([item], CancellationToken.None);
        Assert.Equal(bytes, Assert.Single(loaded).Data.ToArray());
    }

    /// <summary>
    /// The Presentation container over an in-memory session repository, with helpers to seed a stored session
    /// and to run tasks through the real pipeline coordinator.
    /// </summary>
    private sealed class SessionHistoryHarness
    {
        public EphemeralInMemorySessionRepository Repository { get; } = new();
        public IServiceProvider Services { get; }

        public SessionHistoryHarness(IUserConfirmationService? confirmation = null, IPeripheralSyncCoordinator? peripheral = null)
        {
            Services = PresentationHost.Create(services =>
            {
                services.AddSingleton<ISessionRepository>(Repository);
                if (confirmation != null)
                {
                    services.AddSingleton(confirmation);
                }
            }, replace: services =>
            {
                // After the app's own registrations, so it replaces the real editor link.
                if (peripheral != null) services.AddSingleton(peripheral);
            });
        }

        public SessionHistoryViewModel History => Services.GetRequiredService<SessionHistoryViewModel>();
        public PromptExecutionViewModel Prompt => Services.GetRequiredService<PromptExecutionViewModel>();
        private PromptPipelineCoordinator Pipeline => Prompt.PipelineCoordinator;

        public static TaskRecord Task(string prompt) => new()
        {
            Id = Guid.NewGuid(),
            UserPrompt = prompt,
            Status = TaskRunStatus.Completed,
            StartedAtUtc = DateTime.UtcNow
        };

        /// <summary>Stores a session holding <paramref name="tasks"/> (in order) and makes it the current one.</summary>
        public async Task<(SessionRecord Session, TaskRecord[] Tasks)> SeedSessionAsync(string title, params TaskRecord[] tasks)
        {
            var sessionId = Guid.NewGuid();
            var stored = tasks.Select((t, i) => t with { SessionId = sessionId, Sequence = i + 1 }).ToArray();
            var session = new SessionRecord(
                Id: sessionId,
                Title: title,
                WorkspaceKey: null,
                WorkspaceRootPath: null,
                CreatedAtUtc: DateTime.UtcNow,
                UpdatedAtUtc: DateTime.UtcNow,
                TaskCount: stored.Length,
                LatestTaskId: stored.LastOrDefault()?.Id,
                NextSequence: stored.Length + 1,
                Tokens: SessionTokenTotals.Empty,
                Context: SessionContextState.Empty);

            await Repository.SaveSessionAsync(session);
            foreach (var task in stored)
            {
                await Repository.SaveTaskAsync(task);
            }
            await Repository.SetCurrentSessionIdAsync(session.Id);
            return (session, stored);
        }

        public async Task<SessionHistoryViewModel> InitializeAsync()
        {
            var history = History;
            await history.InitializeAsync();
            return history;
        }

        /// <summary>Runs one task through the pipeline to the given end state.</summary>
        internal async Task<ExecutionRunContext> RunTaskAsync(string prompt, TaskOutcome outcome)
        {
            Prompt.UserPrompt = prompt;
            var context = Pipeline.BeginExecution(prompt, null, AttachmentPhases.Default);

            switch (outcome)
            {
                case TaskOutcome.Completed:
                    await WaitForTabAsync(context.TaskId);
                    context.MarkCompleted();
                    break;
                case TaskOutcome.UserCancelled:
                    await WaitForTabAsync(context.TaskId);
                    context.Cts.Cancel();
                    context.RecordFailure(new OperationCanceledException(context.Cts.Token));
                    break;
                case TaskOutcome.TimedOut:
                    await WaitForTabAsync(context.TaskId);
                    context.RecordFailure(new TimeoutException("Phase 0 Workspace Discovery timed out."));
                    break;
                case TaskOutcome.CancelledDuringPlanStreaming:
                    // Phase 1 has streamed only a draft plan root; the user stops with no delay.
                    Pipeline.ApplyProgress(new WonderBuild.Core.Llm.PromptExecutionProgress(
                        ContentSnapshot: "{ \"challenge_level\": \"trivial\", \"architectural_notes\": \"Partial draft\"",
                        Chunk: "\"Partial draft\"",
                        StructuredPayload: new WonderBuild.Core.Orchestration.Schemas.DraftChangeSetRootPayload(
                            WonderBuild.Core.Orchestration.Schemas.ChallengeLevel.Trivial,
                            "Partial draft")), context);
                    Assert.False(context.HasLoadedChangeSet);
                    Prompt.CancelGeneration();
                    context.RecordFailure(new InvalidOperationException("IPC aborted due to cancellation"));
                    break;
            }

            Pipeline.EndExecution(context);
            await WaitForTabToStopRunningAsync(context.TaskId);
            return context;
        }

        /// <summary>Starts a task and leaves it running.</summary>
        public async Task<Guid> StartTaskAsync(string prompt)
        {
            Prompt.UserPrompt = prompt;
            var context = Pipeline.BeginExecution(prompt, null, AttachmentPhases.Default);
            await Eventually.WaitAsync(() => History.SelectedTaskTab?.Id == context.TaskId);
            return context.TaskId;
        }

        // History reacts to pipeline events through async continuations; wait for them to land.
        private Task WaitForTabAsync(Guid taskId) =>
            Eventually.WaitAsync(() => History.TaskTabs.Any(t => t.Id == taskId));

        private Task WaitForTabToStopRunningAsync(Guid taskId) =>
            Eventually.WaitAsync(() => History.TaskTabs.Any(t => t.Id == taskId && t.Status != TaskRunStatus.Running));
    }

    [Fact]
    public void SequentialTaskNavigation_StepsBetweenTabsCorrectly()
    {
        var vm = new SessionHistoryHarness().History;

        var sessionId = Guid.NewGuid();
        var tab1 = new TaskTabViewModel(new TaskHeaderRecord(Guid.NewGuid(), sessionId, 1, "Task 1", null, DateTime.UtcNow, null, TaskRunStatus.Completed, TaskMutationSummary.Empty));
        var tab2 = new TaskTabViewModel(new TaskHeaderRecord(Guid.NewGuid(), sessionId, 2, "Task 2", null, DateTime.UtcNow, null, TaskRunStatus.Completed, TaskMutationSummary.Empty));
        var tab3 = new TaskTabViewModel(new TaskHeaderRecord(Guid.NewGuid(), sessionId, 3, "Task 3", null, DateTime.UtcNow, null, TaskRunStatus.Running, TaskMutationSummary.Empty));

        vm.TaskTabs.Add(tab1);
        vm.TaskTabs.Add(tab2);
        vm.TaskTabs.Add(tab3);

        vm.SelectedTaskTab = tab1;
        Assert.False(vm.CanSelectPreviousTask);
        Assert.True(vm.CanSelectNextTask);

        vm.SelectNextTask();
        Assert.Equal(tab2, vm.SelectedTaskTab);
        Assert.True(vm.CanSelectPreviousTask);
        Assert.True(vm.CanSelectNextTask);

        vm.SelectNextTask();
        Assert.Equal(tab3, vm.SelectedTaskTab);
        Assert.True(vm.CanSelectPreviousTask);
        Assert.False(vm.CanSelectNextTask);

        vm.SelectPreviousTask();
        Assert.Equal(tab2, vm.SelectedTaskTab);
    }

    [Fact]
    public async Task DeleteSession_UsesInjectedConfirmationService()
    {
        var fakeDialog = new FakeConfirmationService { ResultToReturn = false };
        var vm = new SessionHistoryHarness(fakeDialog).History;

        var session = new SessionRecord(
            Guid.NewGuid(),
            "Test Session",
            "wsKey",
            "wsRoot",
            DateTime.UtcNow,
            DateTime.UtcNow,
            1,
            null,
            1,
            SessionTokenTotals.Empty,
            SessionContextState.Empty);
        vm.AvailableSessions.Add(session);
        vm.SelectedSession = session;

        await ((AsyncRelayCommand)vm.DeleteCurrentSessionCommand).ExecuteAsync();

        // The user declined, so the session stays.
        Assert.Equal(1, fakeDialog.CallCount);
        Assert.Contains(session, vm.AvailableSessions);
    }

    /// <summary>An editor link whose workspace key and name the test sets, raising each change on its own.</summary>
    private sealed class WorkspacePeripheral(string key) : IPeripheralSyncCoordinator
    {
        public IEditorPeripheral Peripheral => throw new NotImplementedException();
        public bool IsConnected => true;
        public string ConnectionStatus => "Connected";
        public string ActiveFilePath => string.Empty;
        public int ActiveFileVersion => 0;
        public string? WorkspaceName { get; set; } = key;
        public string? WorkspaceRootPath => null;
        public string? WorkspaceKey { get; set; } = key;

        public void Raise(string property) => PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(property));

        public event Action<MutationStatusEventPayload>? MutationStatusReceived { add { } remove { } }
        public event Action<MutationDisarmedEventPayload>? MutationDisarmed { add { } remove { } }
        public event Action? HostDisconnected { add { } remove { } }
        public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;

        public Task StartAsync(int timeoutMs = 2500, CancellationToken ct = default) => Task.CompletedTask;
        public Task RefreshWorkspaceInfoAsync(CancellationToken ct = default) => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    // A workspace switch raises the key and then the name; following on both ran a second switch that could reopen the
    // switch gate while the first was still restoring.
    [Fact]
    public async Task Only_a_workspace_key_change_makes_the_session_follow_the_workspace()
    {
        var peripheral = new WorkspacePeripheral("ws-a");
        var harness = new SessionHistoryHarness(peripheral: peripheral);
        var vm = await harness.InitializeAsync();
        var service = harness.Services.GetRequiredService<SessionHistoryService>();
        Assert.Equal("ws-a", service.ActiveSession?.WorkspaceKey);

        // A name change alone, with a key the active session does not belong to, must not switch.
        peripheral.WorkspaceKey = "ws-b";
        peripheral.WorkspaceName = "Renamed";
        peripheral.Raise(nameof(IPeripheralSyncCoordinator.WorkspaceName));
        await Task.Delay(200);
        Assert.Equal("ws-a", service.ActiveSession?.WorkspaceKey);
        Assert.Equal("Renamed", vm.WorkspaceName);

        peripheral.Raise(nameof(IPeripheralSyncCoordinator.WorkspaceKey));
        await Eventually.WaitAsync(() => service.ActiveSession?.WorkspaceKey == "ws-b");
    }

    // 1.1.0 item 17 (log of 2026-12-20 11:47): the app starts standalone, so the startup restore reads no workspace key
    // and restores the last current session (another workspace's); the editor that started the app connects while
    // history is still initializing, and that key change is dropped (FollowWorkspaceAsync needs _historyInitialized).
    [Fact]
    public async Task A_workspace_linked_while_history_initializes_is_followed_once_it_is_ready()
    {
        var peripheral = new WorkspacePeripheral("ws-b") { WorkspaceKey = null, WorkspaceName = null };
        var harness = new SessionHistoryHarness(peripheral: peripheral);
        var previous = new SessionRecord(Guid.NewGuid(), "Previous workspace", "ws-a", null, DateTime.UtcNow, DateTime.UtcNow,
            0, null, 1, SessionTokenTotals.Empty, SessionContextState.Empty);
        await harness.Repository.SaveSessionAsync(previous);
        await harness.Repository.SetCurrentSessionIdAsync(previous.Id);

        var vm = harness.History;
        var service = harness.Services.GetRequiredService<SessionHistoryService>();
        // The editor's workspace arrives after the restore read the key, before initialization ends.
        bool linked = false;
        service.ActiveSessionChanged += _ =>
        {
            if (linked) return;
            linked = true;
            peripheral.WorkspaceKey = "ws-b";
            peripheral.WorkspaceName = "ws-b";
            peripheral.Raise(nameof(IPeripheralSyncCoordinator.WorkspaceKey));
        };

        await vm.InitializeAsync();

        Assert.True(linked);
        await Eventually.WaitAsync(() => service.ActiveSession?.WorkspaceKey == "ws-b", TimeSpan.FromSeconds(2));
    }

    [Fact]
    public async Task SessionHistoryViewModel_InitializesAndRestoresSessionsAndTaskTabs()
    {
        var harness = new SessionHistoryHarness();
        var (_, tasks) = await harness.SeedSessionAsync("Persisted Session",
            SessionHistoryHarness.Task("Refactor pipeline"), SessionHistoryHarness.Task("Add tests"));

        var vm = await harness.InitializeAsync();

        Assert.Single(vm.AvailableSessions);
        Assert.Equal("Persisted Session", vm.AvailableSessions[0].Title);
        Assert.Equal(new[] { tasks[0].Id, tasks[1].Id }, vm.TaskTabs.Select(t => t.Id));
        Assert.Equal(tasks[1].Id, vm.SelectedTaskTab?.Id);
    }

    [Fact]
    public async Task DeleteTask_RemovesTabReactivelyViaTaskDeletedEvent()
    {
        var harness = new SessionHistoryHarness();
        var (_, tasks) = await harness.SeedSessionAsync("Test Session",
            SessionHistoryHarness.Task("Task 1"), SessionHistoryHarness.Task("Task 2"));
        var vm = await harness.InitializeAsync();
        Assert.Equal(2, vm.TaskTabs.Count);

        await ((AsyncRelayCommand<TaskTabViewModel>)vm.DeleteTaskCommand).ExecuteAsync(vm.TaskTabs[0]);

        Assert.Single(vm.TaskTabs);
        Assert.Equal(tasks[1].Id, vm.TaskTabs[0].Id);
    }

    [Fact]
    public async Task DeleteAllTasks_ClearsAllTabsAndResetsState()
    {
        var harness = new SessionHistoryHarness();
        var (session, _) = await harness.SeedSessionAsync("Test Session",
            SessionHistoryHarness.Task("Task 1"), SessionHistoryHarness.Task("Task 2"));
        var vm = await harness.InitializeAsync();

        Assert.Equal(2, vm.TaskTabs.Count);
        Assert.True(vm.CanDeleteAllTasks);

        await ((AsyncRelayCommand)vm.DeleteAllTasksCommand).ExecuteAsync();

        Assert.Empty(vm.TaskTabs);
        Assert.Null(vm.SelectedTaskTab);
        Assert.False(vm.CanDeleteAllTasks);
        Assert.Empty(await harness.Repository.ListTasksAsync(session.Id));
    }

    [Fact]
    public async Task CreateNewSession_AddsAndSelectsIt_AndDeleteCurrentSession_RemovesIt()
    {
        var vm = await new SessionHistoryHarness().InitializeAsync();
        int initialCount = vm.AvailableSessions.Count;

        await ((AsyncRelayCommand)vm.CreateNewSessionCommand).ExecuteAsync();
        Assert.Equal(initialCount + 1, vm.AvailableSessions.Count);

        var created = vm.SelectedSession;
        Assert.NotNull(created);

        await ((AsyncRelayCommand)vm.DeleteCurrentSessionCommand).ExecuteAsync();
        Assert.DoesNotContain(vm.AvailableSessions, s => s.Id == created.Id);
    }

    [Fact]
    public async Task ManageSessions_DeletesTheCheckedSessions_AndKeepsTheCurrentOne()
    {
        var harness = new SessionHistoryHarness();
        var (old1, _) = await harness.SeedSessionAsync("Old 1", SessionHistoryHarness.Task("Task 1"));
        var (old2, _) = await harness.SeedSessionAsync("Old 2", SessionHistoryHarness.Task("Task 2"), SessionHistoryHarness.Task("Task 3"));
        var (current, _) = await harness.SeedSessionAsync("Current", SessionHistoryHarness.Task("Task 4"));
        var vm = await harness.InitializeAsync();
        var dialogs = (FakeSessionManagerDialogService)harness.Services.GetRequiredService<ISessionManagerDialogService>();
        dialogs.OnShowAsync = async dialog =>
        {
            Assert.Equal(3, dialog.Items.Count);
            dialog.SelectAllCommand.Execute(null);
            Assert.Equal("2 selected · 3 tasks", dialog.SelectionSummary);
            await ((AsyncRelayCommand)dialog.DeleteSelectedCommand).ExecuteAsync();
        };

        await ((AsyncRelayCommand)vm.ManageSessionsCommand).ExecuteAsync();

        Assert.Equal(current.Id, Assert.Single(await harness.Repository.ListSessionsAsync(null)).Id);
        Assert.Empty(await harness.Repository.ListTasksAsync(old1.Id));
        Assert.Empty(await harness.Repository.ListTasksAsync(old2.Id));
        Assert.Equal(current.Id, Assert.Single(dialogs.LastDialog!.Items).Id);
        Assert.Equal("Deleted 2 sessions.", dialogs.LastDialog.StatusText);
        Assert.DoesNotContain(vm.AvailableSessions, s => s.Id == old1.Id || s.Id == old2.Id);
        Assert.Single(vm.TaskTabs);
    }

    [Fact]
    public async Task ManageSessions_RenamesASession_InHistoryAndThePicker()
    {
        var harness = new SessionHistoryHarness();
        var (old, _) = await harness.SeedSessionAsync("Old name", SessionHistoryHarness.Task("Task 1"));
        await harness.SeedSessionAsync("Current", SessionHistoryHarness.Task("Task 2"));
        var vm = await harness.InitializeAsync();
        var dialogs = (FakeSessionManagerDialogService)harness.Services.GetRequiredService<ISessionManagerDialogService>();
        dialogs.OnShowAsync = async dialog =>
        {
            var item = dialog.Items.Single(i => i.Id == old.Id);
            dialog.StartRenameCommand.Execute(item);
            item.EditingTitle = "Renamed";
            await ((AsyncRelayCommand<SessionManagerItemViewModel>)dialog.CommitRenameCommand).ExecuteAsync(item);
        };

        await ((AsyncRelayCommand)vm.ManageSessionsCommand).ExecuteAsync();

        Assert.Equal("Renamed", (await harness.Repository.GetSessionAsync(old.Id))!.Title);
        Assert.Contains(vm.AvailableSessions, s => s.Id == old.Id && s.Title == "Renamed");
    }

    [Fact]
    public async Task ToggleTimelineCollapseCommand_TogglesStateAndPersistsToUserSettings()
    {
        var harness = new SessionHistoryHarness();
        var settings = harness.Services.GetRequiredService<WonderBuild.Core.Configuration.UserSettingsManager>();
        var vm = await harness.InitializeAsync();
        bool initialState = vm.IsTimelineCollapsed;

        await ((AsyncRelayCommand)vm.ToggleTimelineCollapseCommand).ExecuteAsync();
        Assert.Equal(!initialState, vm.IsTimelineCollapsed);
        Assert.Equal(!initialState, settings.Current.IsTimelineCollapsed);

        await ((AsyncRelayCommand)vm.ToggleTimelineCollapseCommand).ExecuteAsync();
        Assert.Equal(initialState, vm.IsTimelineCollapsed);
        Assert.Equal(initialState, settings.Current.IsTimelineCollapsed);
    }

    [Fact]
    public async Task SwitchTask_RestoresDiagnosticsLogAndCompositionsInSingleBatch()
    {
        var harness = new SessionHistoryHarness();
        var logDoc = new TaskLogDocument(
            Id: Guid.NewGuid(),
            TaskId: Guid.Empty,
            Lines: new List<string> { "Log line 1", "Log line 2", "Log line 3" },
            Truncated: false,
            CompositionRecords: new[] { new WonderBuild.Core.Llm.PromptCache.PromptCompositionRecord(PhaseId: "Phase_1", PhaseName: "Phase One") });
        await harness.Repository.SaveTaskLogAsync(logDoc);

        var (_, tasks) = await harness.SeedSessionAsync("Switch Test Session",
            SessionHistoryHarness.Task("Historical Prompt 1") with { LogId = logDoc.Id, PromptType = "Ask" },
            SessionHistoryHarness.Task("Latest Prompt 2"));

        var vm = await harness.InitializeAsync();
        var diagnostics = harness.Services.GetRequiredService<DiagnosticConsoleViewModel>();

        Assert.Equal(2, vm.TaskTabs.Count);
        Assert.Equal(tasks[1].Id, vm.SelectedTaskTab?.Id);
        Assert.False(vm.IsViewingHistoricalTask);

        await ((AsyncRelayCommand<TaskTabViewModel>)vm.SelectTaskTabCommand).ExecuteAsync(vm.TaskTabs[0]);

        Assert.Equal(tasks[0].Id, vm.SelectedTaskTab?.Id);
        Assert.True(vm.IsViewingHistoricalTask);
        Assert.Contains("Log line 1", diagnostics.DiagnosticsLog);
        Assert.Single(diagnostics.Composition.PhaseCompositions);

        await ((AsyncRelayCommand)vm.ReturnToLatestTaskCommand).ExecuteAsync();
        Assert.Equal(tasks[1].Id, vm.SelectedTaskTab?.Id);
        Assert.False(vm.IsViewingHistoricalTask);
    }

    [Fact]
    public async Task Deleting_a_plan_tab_is_refused_while_a_task_is_staged_and_otherwise_deletes_the_plan()
    {
        var (harness, planTab, taskRun) = await SeedPlanAsync(PlanTaskStatus.Staged);
        var vm = await harness.InitializeAsync();
        var plans = harness.Services.GetRequiredService<IPlanRepository>();
        var deleteTask = (AsyncRelayCommand<TaskTabViewModel>)vm.DeleteTaskCommand;

        await deleteTask.ExecuteAsync(vm.TaskTabs.Single(t => t.Id == planTab.Id));
        Assert.Contains(vm.TaskTabs, t => t.Id == planTab.Id);
        var plan = await plans.GetPlanAsync(planTab.PlanId!.Value);
        Assert.NotNull(plan);

        var applied = plan! with { Tasks = plan.Tasks.Select(t => t with { Status = PlanTaskStatus.Applied }).ToList() };
        await plans.SavePlanAsync(applied);

        // The delete itself re-checks under the plan's gate (a task may get staged while the confirmation is open).
        await plans.SavePlanAsync(plan);
        Assert.NotNull(await harness.Services.GetRequiredService<IPlanTabDeletion>().DeletePlanWithTabAsync(plan.Id));
        Assert.NotNull(await plans.GetPlanAsync(plan.Id));

        await plans.SavePlanAsync(applied);
        await deleteTask.ExecuteAsync(vm.TaskTabs.Single(t => t.Id == planTab.Id));

        Assert.Null(await plans.GetPlanAsync(plan.Id));
        Assert.Null((await harness.Repository.GetTaskAsync(taskRun.Id))!.PlanId);
        var left = Assert.Single(vm.TaskTabs);
        Assert.Equal(taskRun.Id, left.Id);
        Assert.False(left.IsInPlan); // an ordinary task tab: no band, no link
    }

    [Fact]
    public async Task Deleting_a_settled_task_tab_of_a_plan_clears_its_run_on_the_planned_task()
    {
        var (harness, planTab, taskRun) = await SeedPlanAsync(PlanTaskStatus.Applied);
        var vm = await harness.InitializeAsync();

        await ((AsyncRelayCommand<TaskTabViewModel>)vm.DeleteTaskCommand).ExecuteAsync(vm.TaskTabs.Single(t => t.Id == taskRun.Id));

        var plan = await harness.Services.GetRequiredService<IPlanRepository>().GetPlanAsync(planTab.PlanId!.Value);
        var task = plan!.Tasks.OrderBy(t => t.Order).First();
        Assert.Null(task.TaskRecordId);
        Assert.Equal(PlanTaskStatus.Applied, task.Status);
    }

    [Fact]
    public async Task Deleting_the_current_session_forgets_its_plans_so_none_is_saved_back()
    {
        var (harness, planTab, _) = await SeedPlanAsync(PlanTaskStatus.Applied);
        var vm = await harness.InitializeAsync();
        var coordinator = harness.Services.GetRequiredService<PlanCoordinator>();
        var plans = harness.Services.GetRequiredService<IPlanRepository>();
        var planId = planTab.PlanId!.Value;
        var sessionId = vm.SelectedSession!.Id;
        await coordinator.ActivateAsync(planId);
        Assert.Equal(planId, coordinator.ActivePlan?.Id);

        await ((AsyncRelayCommand)vm.DeleteCurrentSessionCommand).ExecuteAsync();

        Assert.Null(await harness.Repository.GetSessionAsync(sessionId));
        Assert.Null(coordinator.ActivePlan);
        // A later write to the plan (an open view keeping its graph direction) finds nothing to write back.
        await coordinator.SetGraphLayoutOrientationAsync(planId, "LR");
        Assert.Null(await plans.GetPlanAsync(planId));
    }

    [Fact]
    public async Task Deleting_the_current_session_is_refused_while_its_plan_has_live_work()
    {
        var (harness, planTab, taskRun) = await SeedPlanAsync(PlanTaskStatus.Staged);
        var vm = await harness.InitializeAsync();
        var plans = harness.Services.GetRequiredService<IPlanRepository>();
        var sessionId = vm.SelectedSession!.Id;

        await ((AsyncRelayCommand)vm.DeleteCurrentSessionCommand).ExecuteAsync();

        Assert.NotNull(await harness.Repository.GetSessionAsync(sessionId));
        Assert.NotNull(await harness.Repository.GetTaskAsync(taskRun.Id));
        Assert.NotNull(await plans.GetPlanAsync(planTab.PlanId!.Value));
        Assert.Contains(vm.AvailableSessions, s => s.Id == sessionId);
    }

    [Fact]
    public async Task Deleting_inactive_sessions_when_locked_or_containing_active_leaves_plans_untouched()
    {
        var (harness, planTab, _) = await SeedPlanAsync(PlanTaskStatus.Applied);
        var planId = planTab.PlanId!.Value;
        var activeSessionId = (await harness.Repository.ListSessionsAsync()).Single().Id;

        var otherPlanId = Guid.NewGuid();
        var (inactiveSession, _) = await harness.SeedSessionAsync("Inactive With Plan",
            SessionHistoryHarness.Task("Other plan") with { PromptType = "Plan", PlanId = otherPlanId });
        var plans = harness.Services.GetRequiredService<IPlanRepository>();
        await plans.SavePlanAsync(PlanTestData.Plan(new[]
        {
            PlanTestData.Task(0, "Other step", PlanTaskStatus.Applied)
        }, "Other", inactiveSession.Id, PlanState.Approved) with { Id = otherPlanId });

        var vm = await harness.InitializeAsync();
        await harness.Services.GetRequiredService<SessionHistoryService>().SwitchSessionAsync(activeSessionId);
        await vm.RefreshSessionListAsync();

        // Passing the active session in the batch refuses the batch before deleting any session's plans.
        var activeBatch = await vm.DeleteInactiveSessionsAsync(new[] { inactiveSession.Id, activeSessionId });
        Assert.NotNull(activeBatch.Problem);
        Assert.Empty(activeBatch.Deleted);
        Assert.NotNull(await plans.GetPlanAsync(otherPlanId));
        Assert.NotNull(await plans.GetPlanAsync(planId));

        // Locking the interaction gate also refuses before deleting any session's plans.
        var gate = (SessionInteractionGate)harness.Services.GetRequiredService<ISessionInteractionGate>();
        gate.SetExecutingSwitch(true);
        try
        {
            var lockedBatch = await vm.DeleteInactiveSessionsAsync(new[] { inactiveSession.Id });
            Assert.NotNull(lockedBatch.Problem);
            Assert.Empty(lockedBatch.Deleted);
            Assert.NotNull(await plans.GetPlanAsync(otherPlanId));
        }
        finally
        {
            gate.SetExecutingSwitch(false);
        }
    }

    /// <summary>A session with a plan: its planning call (the Plan tab), then its first task's run, the latest.</summary>
    private static async Task<(SessionHistoryHarness Harness, TaskRecord PlanTab, TaskRecord TaskRun)> SeedPlanAsync(PlanTaskStatus firstTask)
    {
        var harness = new SessionHistoryHarness();
        var planId = Guid.NewGuid();
        var (session, tasks) = await harness.SeedSessionAsync("Plan Session",
            SessionHistoryHarness.Task("Plan the cache") with { PromptType = "Plan", PlanId = planId },
            SessionHistoryHarness.Task("1. Cache store") with { PromptType = "Task", PlanId = planId, GraphJson = StagedChangeSet() });

        var plans = harness.Services.GetRequiredService<IPlanRepository>();
        await plans.SavePlanAsync(PlanTestData.Plan(new[]
        {
            PlanTestData.Task(0, "Cache store", firstTask, taskRecordId: tasks[1].Id),
            PlanTestData.Task(1, "Use it", PlanTaskStatus.Pending)
        }, "Cache", session.Id, PlanState.Approved) with { Id = planId });
        return (harness, tasks[0], tasks[1]);
    }

    /// <summary>A task run's saved change set: one change, m1 in src/Cache.cs.</summary>
    private static string StagedChangeSet()
    {
        var plan = new ChangeSet(
            ChallengeLevel: "Moderate",
            ArchitecturalNotes: "Cache store",
            HasIncompleteContext: false,
            MissingFilesSummary: string.Empty,
            Challenges: Array.Empty<PlanChallenge>(),
            Alternatives: Array.Empty<PlanAlternative>(),
            DirectTargets: new[] { new MutationTarget("m1", "src/Cache.cs", "Block Cache", "MethodCache", MutationAction.ReplaceBlock, "anchorCache") });
        return TaskSnapshotSerializer.Serialize(new TaskGraphSnapshot(
            plan, "Done.", null, Array.Empty<string>(), false, Array.Empty<MutationOverlay>(), new[] { new ScopedMutationId(ScopedMutationId.DirectScope, "m1") }));
    }

    [Fact]
    public async Task Opening_a_plan_tab_keeps_its_staged_task_in_the_staging_area()
    {
        var (harness, planTab, taskRun) = await SeedPlanAsync(PlanTaskStatus.Staged);
        harness.Services.GetRequiredService<MainWindowViewModel>(); // owns the plan view and its link to the graph
        var vm = await harness.InitializeAsync();
        var stagedRun = harness.Services.GetRequiredService<IStagedRunSource>();
        var history = harness.Services.GetRequiredService<SessionHistoryService>();

        await ((AsyncRelayCommand<TaskTabViewModel>)vm.SelectTaskTabCommand).ExecuteAsync(vm.TaskTabs.Single(t => t.Id == planTab.Id));

        // The plan tab is selected, over its staged task's run: that run settles the task and takes the snapshot writes.
        Assert.Equal(planTab.Id, vm.SelectedTaskTab?.Id);
        Assert.False(vm.IsViewingHistoricalTask);
        Assert.Equal(taskRun.Id, stagedRun.StagedRunId);
        Assert.Equal(taskRun.Id, history.ActiveTask?.Id);

        // The plan is shown, with the staged run's change nested under its task and queued to apply.
        var staging = harness.Services.GetRequiredService<StagingAreaCoordinatorViewModel>();
        await Eventually.WaitAsync(() => staging.ShownPlan != null);
        Assert.NotNull(staging.ShownPlan);
        Assert.Contains(staging.StagingGraph!.Vertices, v => v is MutationVertex { Id: "m1" });
        Assert.Contains(staging.OrderedMutationQueue, m => m.Id == "m1");

        // A write to the staged run (applying a change saves its snapshot) leaves the plan tab selected.
        history.UpdateTaskChallengeLevel("Moderate");
        Assert.Equal(planTab.Id, vm.SelectedTaskTab?.Id);
    }

    [Fact]
    public async Task Opening_a_plan_tab_with_nothing_staged_shows_the_plan_not_a_historical_task()
    {
        var (harness, planTab, _) = await SeedPlanAsync(PlanTaskStatus.Applied);
        var vm = await harness.InitializeAsync();
        var stagedRun = harness.Services.GetRequiredService<IStagedRunSource>();

        await ((AsyncRelayCommand<TaskTabViewModel>)vm.SelectTaskTabCommand).ExecuteAsync(vm.TaskTabs.Single(t => t.Id == planTab.Id));

        Assert.Equal(planTab.Id, vm.SelectedTaskTab?.Id);
        Assert.False(vm.IsViewingHistoricalTask); // the plan shows its own state
        Assert.Equal(planTab.Id, stagedRun.StagedRunId);
    }

    [Fact]
    public async Task A_task_action_puts_its_run_back_under_the_plans_tab()
    {
        var (harness, planTab, taskRun) = await SeedPlanAsync(PlanTaskStatus.Applied);
        var vm = await harness.InitializeAsync();
        var stagedRun = harness.Services.GetRequiredService<IStagedRunSource>();
        await ((AsyncRelayCommand<TaskTabViewModel>)vm.SelectTaskTabCommand).ExecuteAsync(vm.TaskTabs.Single(t => t.Id == planTab.Id));
        Assert.Equal(planTab.Id, stagedRun.StagedRunId); // nothing staged: the planning call's own record

        await stagedRun.StagePlanRunAsync(planTab.PlanId!.Value, taskRun.Id);

        Assert.Equal(taskRun.Id, stagedRun.StagedRunId);
        Assert.Equal(taskRun.Id, harness.Services.GetRequiredService<SessionHistoryService>().ActiveTask?.Id);
        Assert.Equal(planTab.Id, vm.SelectedTaskTab?.Id);
        Assert.False(vm.IsViewingHistoricalTask);
    }

    [Fact]
    public async Task The_staged_run_is_announced_after_its_changes_are_in_the_engine()
    {
        var (harness, planTab, taskRun) = await SeedPlanAsync(PlanTaskStatus.Applied);
        var vm = await harness.InitializeAsync();
        var stagedRun = harness.Services.GetRequiredService<IStagedRunSource>();
        var engine = harness.Services.GetRequiredService<IMutationWorkflowEngine>();
        var seen = new List<(Guid? Run, string[] Changes)>();
        stagedRun.StagedRunChanged += () => seen.Add((stagedRun.StagedRunId, engine.Items.Select(i => i.Id.MutationId).ToArray()));

        await ((AsyncRelayCommand<TaskTabViewModel>)vm.SelectTaskTabCommand).ExecuteAsync(vm.TaskTabs.Single(t => t.Id == planTab.Id));
        await stagedRun.StagePlanRunAsync(planTab.PlanId!.Value, taskRun.Id);
        await stagedRun.StagePlanRunAsync(planTab.PlanId!.Value, taskRun.Id); // the same run again: nothing changes

        Assert.Equal(new Guid?[] { planTab.Id, taskRun.Id }, seen.Select(s => s.Run));
        Assert.Empty(seen[0].Changes); // the planning call has no changes
        Assert.Equal(new[] { "m1" }, seen[1].Changes); // announced once the run's change is in the engine
    }

    [Fact]
    public async Task A_quick_ask_call_is_not_counted_among_the_running_tasks_calls()
    {
        var harness = new SessionHistoryHarness();
        await harness.InitializeAsync();
        var pipeline = harness.Prompt.PipelineCoordinator;
        var context = pipeline.BeginExecution("A running task", null, AttachmentPhases.Default);

        WonderBuild.Core.Telemetry.SystemHealthTelemetryStore.Instance.RecordLlmDispatch(Dispatch(WonderBuild.Core.Telemetry.LlmDispatchPhases.QuickAsk));
        WonderBuild.Core.Telemetry.SystemHealthTelemetryStore.Instance.RecordLlmDispatch(Dispatch("Consultation"));

        Assert.Single(context.LlmCalls); // the task's own call only
        context.MarkCompleted();
        pipeline.EndExecution(context);
    }

    private static WonderBuild.Core.Telemetry.LlmDispatchTelemetry Dispatch(string phase) => new(
        Guid.NewGuid(), DateTime.UtcNow, phase, "Profile", "model", "endpoint", false, 10, 20, 100, 10, 0, 0, 0, true, null);

    [Fact]
    public void MainWindowViewModel_SelectedWorkspaceTab_PersistsByName_AndReadsLegacyIndex()
    {
        // The container's own settings, set before the main view model reads them.
        var services = new SessionHistoryHarness().Services;
        var current = services.GetRequiredService<WonderBuild.Core.Configuration.UserSettingsManager>().Current;
        {
            // A choice saved by an older build (position 1 of the old order = Linear Codex) still opens the Codex.
            current.SelectedWorkspaceTab = null;
            current.SelectedWorkspaceTabIndex = 1;
            current.EnableArchitectureDag = false;

            var mainVm = services.GetRequiredService<MainWindowViewModel>();
            Assert.Equal(MainWindowViewModel.CodexTabIndex, mainVm.SelectedWorkspaceTabIndex);

            // New choices are saved by name.
            mainVm.SelectedWorkspaceTabIndex = MainWindowViewModel.GraphTabIndex;
            Assert.Equal("Graph", current.SelectedWorkspaceTab);

            // Architecture is first, but not selectable while its switch is off: a saved Architecture opens the graph.
            current.SelectedWorkspaceTab = "Architecture";
            Assert.Equal(MainWindowViewModel.GraphTabIndex, MainWindowViewModel.ResolveSavedWorkspaceTab(current));
            current.EnableArchitectureDag = true;
            Assert.Equal(MainWindowViewModel.ArchitectureTabIndex, MainWindowViewModel.ResolveSavedWorkspaceTab(current));
        }
    }

    // A task the user stopped (before or while the plan streams) stays as a temporary STOPPED tab and is
    // dropped when the next task starts. A task that failed on its own stays in history as ERROR.
    // Either way the interrupted prompt stays in the prompt box.
    [Theory]
    [InlineData(TaskOutcome.UserCancelled, TaskRunStatus.Cancelled, "STOPPED", false)]
    [InlineData(TaskOutcome.CancelledDuringPlanStreaming, TaskRunStatus.Cancelled, "STOPPED", false)]
    [InlineData(TaskOutcome.TimedOut, TaskRunStatus.Failed, "ERROR", true)]
    public async Task InterruptedTask_KeepsItsPrompt_AndIsKeptOrDroppedWhenTheNextTaskStarts(
        TaskOutcome outcome, TaskRunStatus expectedStatus, string expectedBadge, bool keptAfterNextTask)
    {
        var harness = new SessionHistoryHarness();
        var history = await harness.InitializeAsync();

        await harness.RunTaskAsync("Earlier prompt", TaskOutcome.Completed);
        Assert.Single(history.TaskTabs);

        var interrupted = await harness.RunTaskAsync("Interrupted prompt", outcome);

        Assert.Equal("Interrupted prompt", harness.Prompt.UserPrompt);
        Assert.Equal(2, history.TaskTabs.Count);
        Assert.Equal(interrupted.TaskId, history.SelectedTaskTab?.Id);
        var tab = history.TaskTabs.Single(t => t.Id == interrupted.TaskId);
        Assert.Equal(expectedStatus, tab.Status);
        Assert.Equal(expectedBadge, tab.StateBadgeText);
        if (outcome == TaskOutcome.CancelledDuringPlanStreaming)
        {
            // The stopped task shows a response card rather than an empty graph.
            var graph = (WonderBuild.Presentation.Staging.ViewModels.Graph.StagingGraph)harness.Services.GetRequiredService<IStagingAreaCoordinator>().StagingGraph!;
            Assert.Contains(graph.Vertices, v => v is WonderBuild.Presentation.Staging.ViewModels.Graph.AskResponseVertex);
        }

        var nextId = await harness.StartTaskAsync("Next prompt");

        Assert.Equal(keptAfterNextTask, history.TaskTabs.Any(t => t.Id == interrupted.TaskId));
        Assert.Equal(keptAfterNextTask ? 3 : 2, history.TaskTabs.Count);
        Assert.Equal(nextId, history.SelectedTaskTab?.Id);
        Assert.Equal("Next prompt", harness.Prompt.UserPrompt);
    }
}
