using System.ComponentModel;
using WonderBuild.Core.History;
using Microsoft.Extensions.DependencyInjection;
using WonderBuild.Core.Models;
using WonderBuild.Core.Orchestration.Schemas;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.Common;
using WonderBuild.Presentation.Services;
using WonderBuild.Presentation.Staging.Abstractions;
using WonderBuild.Presentation.Staging.Coordination;
using WonderBuild.Presentation.Staging.ViewModels.Graph;
using WonderBuild.Presentation.Staging.ViewModels.Components;
using WonderBuild.Presentation.Staging.Services;

namespace WonderBuild.Presentation.Tests;

public sealed class InspectionFocusModalViewModelTests
{
    private static (StagingAreaCoordinatorViewModel Coordinator, InspectionFocusModalViewModel Modal, TestDiagnosticsLogSink LogSink) CreateTestContext()
    {
        var logSink = new TestDiagnosticsLogSink();
        var sp = PresentationHost.Create();
        var coordinator = sp.GetRequiredService<StagingAreaCoordinatorViewModel>();
        var modal = new InspectionFocusModalViewModel(coordinator, new ImmediateUiDispatcher(), logSink);

        return (coordinator, modal, logSink);
    }

    private static void Enqueue(StagingAreaCoordinatorViewModel coord, params MutationVertex[] vertices)
    {
        coord.QueueStore.Register(vertices);
        coord.QueueStore.SetActiveQueue(vertices);
    }

    [Fact]
    public void EnterFocusModeFor_WhenMutationNotLoaded_LogsWarningAndDoesNotActivate()
    {
        var (coord, modal, logSink) = CreateTestContext();

        var vertex = new MutationVertex
        {
            Id = "m1",
            TargetSymbol = "MyMethod",
            ReplacementCode = null // Not loaded
        };

        modal.EnterFocusModeFor(vertex);

        Assert.False(modal.IsFocusModeActive);
        Assert.Null(modal.InspectionFocusMutation);
        Assert.Contains(logSink.Messages, m => m.Contains("still synthesizing") && m.Contains("MyMethod"));
    }

    [Fact]
    public void EnterFocusModeFor_WhenMutationLoaded_EntersFocusModeAndKeepsStatePending()
    {
        var (coord, modal, _) = CreateTestContext();

        var vertex = new MutationVertex
        {
            Id = "m1",
            TargetSymbol = "CalculateTotal",
            Action = MutationAction.ReplaceBlock,
            ReplacementCode = "return a + b;",
            Description = "Updated total calculation"
        };

        modal.EnterFocusModeFor(vertex);

        Assert.True(modal.IsFocusModeActive);
        Assert.NotNull(modal.InspectionFocusMutation);
        Assert.Same(vertex, modal.InspectionFocusMutation.Vertex);
        Assert.Equal(MutationState.Pending, vertex.State);
        Assert.Equal("return a + b;", modal.InspectionFocusMutation.CodePayload);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CanFocusFirstMutation_RequiresALoadedMutationInTheQueue(bool queueHasLoadedMutation)
    {
        var (coord, modal, _) = CreateTestContext();

        if (queueHasLoadedMutation)
        {
            var vertex = new MutationVertex
            {
                Id = "m1",
                TargetSymbol = "Foo",
                ReplacementCode = "void Foo() {}"
            };
            Enqueue(coord, vertex);
        }

        Assert.Equal(queueHasLoadedMutation, modal.CanFocusFirstMutation());
    }

    [Theory]
    [InlineData(null, MutationState.Pending)] // first item not loaded yet
    [InlineData("int a = 1;", MutationState.Applied)] // first item already applied
    public async Task FocusFirstAvailableMutation_SkipsToTheFirstLoadedChangeStillToApply(string? firstCode, MutationState firstState)
    {
        var (coord, modal, _) = CreateTestContext();

        var first = new MutationVertex { Id = "m1", TargetSymbol = "First", ReplacementCode = firstCode, State = firstState };
        var second = new MutationVertex { Id = "m2", TargetSymbol = "Second", ReplacementCode = "int x = 42;" };
        Enqueue(coord, first, second);

        await modal.FocusFirstAvailableMutationAsync();

        Assert.True(modal.IsFocusModeActive);
        Assert.Same(second, modal.InspectionFocusMutation?.Vertex);
    }

    [Fact]
    public async Task SkipMutationCommand_SkipsCurrentMutationInQueue()
    {
        var (coord, modal, _) = CreateTestContext();

        var vertex = new MutationVertex
        {
            Id = "m1",
            TargetSymbol = "SkippedMethod",
            ReplacementCode = "doSomething();"
        };
        Enqueue(coord, vertex);
        coord.WorkflowEngine!.InitializeChangeSet(StagingGraphEvaluator.ProjectToDomain(coord.OrderedMutationQueue));

        modal.EnterFocusModeFor(vertex);
        await modal.ExecuteDiscardAsync();

        Assert.Equal(MutationState.Skipped, vertex.State);
    }

    [Fact]
    public void ExitFocusMode_ClearsFocusAndCancelsPendingAllIsDoneTimer()
    {
        var (coord, modal, _) = CreateTestContext();

        var vertex = new MutationVertex
        {
            Id = "m1",
            TargetSymbol = "Target",
            ReplacementCode = "code();"
        };
        Enqueue(coord, vertex);

        modal.EnterFocusModeFor(vertex);
        Assert.True(modal.IsFocusModeActive);

        modal.AllIsDone();
        Assert.True(modal.IsAllDone);

        // Exiting immediately should safely cancel pending CTS without unobserved exceptions
        modal.ExitFocusMode();
        Assert.False(modal.IsFocusModeActive);
        Assert.Null(modal.InspectionFocusMutation);
    }

    [Fact]
    public async Task The_completion_card_closes_Inspection_Focus_by_itself_after_its_delay()
    {
        var (coord, modal, _) = CreateTestContext();
        var vertex = new MutationVertex { Id = "m1", TargetSymbol = "Target", ReplacementCode = "code();" };
        Enqueue(coord, vertex);
        Assert.Equal(TimeSpan.FromSeconds(3), modal.AllDoneAutoClose);
        modal.AllDoneAutoClose = TimeSpan.FromMilliseconds(30);

        modal.EnterFocusModeFor(vertex);
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        modal.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(InspectionFocusModalViewModel.IsFocusModeActive) && !modal.IsFocusModeActive) closed.TrySetResult();
        };
        modal.AllIsDone();
        Assert.True(modal.IsAllDone);

        await closed.Task.WaitAsync(TimeSpan.FromSeconds(30));

        Assert.False(modal.IsFocusModeActive);
        Assert.False(modal.IsAllDone);
    }

    [Fact]
    public async Task A_closed_window_stops_the_completion_cards_auto_close()
    {
        var (coord, modal, _) = CreateTestContext();
        var vertex = new MutationVertex { Id = "m1", TargetSymbol = "Target", ReplacementCode = "code();" };
        Enqueue(coord, vertex);
        modal.AllDoneAutoClose = TimeSpan.FromMilliseconds(30);
        modal.EnterFocusModeFor(vertex);
        modal.AllIsDone();

        modal.Dispose();
        await Task.Delay(150);

        Assert.True(modal.IsFocusModeActive); // the timer was cancelled, so nothing ran on the closed window
    }

    [Fact]
    public void VertexStateTransition_ForwardsWithoutMultiplicativeFanOutAndUpdatesCommands()
    {
        var (coord, modal, _) = CreateTestContext();

        var vertex = new MutationVertex
        {
            Id = "m1",
            TargetSymbol = "Compute",
            Action = MutationAction.ReplaceBlock,
            ReplacementCode = "return 1;",
            State = MutationState.Pending
        };
        Enqueue(coord, vertex);

        modal.EnterFocusModeFor(vertex);
        var focusVm = modal.InspectionFocusMutation!;
        var notifications = new List<string>();
        focusVm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != null) notifications.Add(e.PropertyName);
        };

        Assert.False(modal.DisarmCommand.CanExecute(null));

        vertex.State = MutationState.Active;

        Assert.True(modal.DisarmCommand.CanExecute(null));
        Assert.True(focusVm.IsArmed);
        Assert.Equal("Locate Again", focusVm.LocateButtonText);
        Assert.Contains("Locate Again", focusVm.HotkeyHintText);
        Assert.Contains("ACTIVE", focusVm.StateText);
        Assert.Equal(1, notifications.Count(p => p == nameof(InspectionFocusViewModel.State)));
        Assert.Equal(1, notifications.Count(p => p == nameof(InspectionFocusViewModel.IsArmed)));
        Assert.True(notifications.Count < 30, $"Expected no multiplicative fan-out, got {notifications.Count} notifications.");
    }

    [Fact]
    public void VertexHoldApplyProgress_ForwardsOnlyProgressWithoutModalCommandRequery()
    {
        var (coord, modal, _) = CreateTestContext();

        var vertex = new MutationVertex
        {
            Id = "m1",
            TargetSymbol = "Compute",
            ReplacementCode = "return 1;"
        };
        Enqueue(coord, vertex);

        modal.EnterFocusModeFor(vertex);
        var focusVm = modal.InspectionFocusMutation!;
        var focusProps = new List<string>();
        var modalProps = new List<string>();
        focusVm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != null) focusProps.Add(e.PropertyName);
        };
        modal.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != null) modalProps.Add(e.PropertyName);
        };

        vertex.HoldApplyProgress = 0.5;

        Assert.Equal(new[] { nameof(InspectionFocusViewModel.HoldApplyProgress) }, focusProps);
        Assert.Empty(modalProps);
    }

    private static TaskOutlineSchema Outline(string id, string file) =>
        new(targetChanges: new[] { new TargetChangeItem(id, file, "d", "Run", MutationAction.ReplaceSymbol, "void Run()") });

    private static (IServiceProvider Sp, StagingAreaCoordinatorViewModel Coord, IStagingSessions Sessions, InspectionFocusModalViewModel Modal) CreatePlanContext()
    {
        var sp = PresentationHost.Create();
        var coord = sp.GetRequiredService<StagingAreaCoordinatorViewModel>();
        var sessions = sp.GetRequiredService<IStagingSessions>();
        var modal = sp.GetRequiredService<InspectionFocusModalViewModel>();
        coord.SetLiveRunSelector(run =>
        {
            coord.SelectRun(run);
            return Task.CompletedTask;
        });
        return (sp, coord, sessions, modal);
    }

    [Fact]
    public async Task FocusFirstAvailableMutation_WhenTask1AppliedAndTask2StagedInOwnSession_SwitchesToTask2()
    {
        var (_, coord, sessions, modal) = CreatePlanContext();
        var run1 = Guid.NewGuid();
        var run2 = Guid.NewGuid();
        var task1 = new FakePlanTask(1, "Task 1") { IsActive = true, TaskRecordId = run1 };
        var task2 = new FakePlanTask(2, "Task 2", task1.Id) { IsActive = true, TaskRecordId = run2 };

        var target1 = coord.BeginRun(run1, task1.Id, inOwnSession: false);
        target1.AcceptPayload(Outline("m1", "src/A.cs"));
        target1.AcceptPayload(new MutationCodeResult("m1", ReplacementCode: "void A() { }", Succeeded: true));
        coord.OrderedMutationQueue.Single().State = MutationState.Applied;

        var target2 = coord.BeginRun(run2, task2.Id, inOwnSession: true);
        target2.AcceptPayload(Outline("m2", "src/B.cs"));
        target2.AcceptPayload(new MutationCodeResult("m2", ReplacementCode: "void B() { }", Succeeded: true));

        task1.IsActive = false;
        task1.HasSettledRun = true;
        coord.ShowPlan(new FakePlan(task1, task2));

        Assert.True(modal.CanFocusFirstMutation());

        await modal.FocusFirstAvailableMutationAsync();

        Assert.Equal(run2, sessions.Selected.RunId);
        Assert.True(modal.IsFocusModeActive);
        Assert.False(modal.IsAllDone);
        Assert.Equal("m2", modal.InspectionFocusMutation?.Vertex.Id);
    }

    [Fact]
    public async Task CtrlSpace_DuringAllIsDoneBanner_ExitsBannerSwitchesToTask2AndOpensPendingMutation()
    {
        var (sp, coord, sessions, modal) = CreatePlanContext();
        var router = sp.GetRequiredService<IUserIntentRouter>();
        var gate = sp.GetRequiredService<ISessionInteractionGate>();
        coord.SetLiveRunSelector(run =>
        {
            Assert.True(gate.CanSelectLiveSession);
            coord.SelectRun(run);
            return Task.CompletedTask;
        });

        var run1 = Guid.NewGuid();
        var run2 = Guid.NewGuid();
        var task1 = new FakePlanTask(1, "Task 1") { IsActive = true, TaskRecordId = run1 };
        var task2 = new FakePlanTask(2, "Task 2", task1.Id) { IsActive = true, TaskRecordId = run2 };

        var target1 = coord.BeginRun(run1, task1.Id, inOwnSession: false);
        target1.AcceptPayload(Outline("m1", "src/A.cs"));
        target1.AcceptPayload(new MutationCodeResult("m1", ReplacementCode: "void A() { }", Succeeded: true));

        var target2 = coord.BeginRun(run2, task2.Id, inOwnSession: true);
        target2.AcceptPayload(Outline("m2", "src/B.cs"));
        target2.AcceptPayload(new MutationCodeResult("m2", ReplacementCode: "void B() { }", Succeeded: true));

        coord.ShowPlan(new FakePlan(task1, task2));

        // Focus Task 1, then mark Task 1's mutation applied so AllIsDone banner appears.
        await modal.FocusFirstAvailableMutationAsync();
        Assert.Equal("m1", modal.InspectionFocusMutation?.Vertex.Id);
        coord.OrderedMutationQueue.Single().State = MutationState.Applied;
        modal.AdvanceFocusModeNext("m1");
        Assert.True(modal.IsFocusModeActive);
        Assert.True(modal.IsAllDone);

        task1.IsActive = false;
        task1.HasSettledRun = true;

        bool executed = router.TryExecuteShortcut(new(AppKey.Space, KeyModifier.Ctrl));

        Assert.True(executed);
        Assert.Equal(run2, sessions.Selected.RunId);
        Assert.True(modal.IsFocusModeActive);
        Assert.False(modal.IsAllDone);
        Assert.Equal("m2", modal.InspectionFocusMutation?.Vertex.Id);
    }

    /// <summary>
    /// The completion card names the plan's next task; with no change of it staged yet, Continue (Ctrl+Space) opens that
    /// task, to be run.
    /// </summary>
    [Fact]
    public async Task CompletionCard_NamesTheNextTask_AndContinueOpensItWhenItHasNoChangesYet()
    {
        var (sp, coord, _, modal) = CreatePlanContext();
        var router = sp.GetRequiredService<IUserIntentRouter>();
        var run1 = Guid.NewGuid();
        var task1 = new FakePlanTask(1, "Task 1") { IsActive = true, TaskRecordId = run1, Check = " Run the app: the A tab opens. " };
        var task2 = new FakePlanTask(2, "Use it", task1.Id);
        var target1 = coord.BeginRun(run1, task1.Id, inOwnSession: false);
        target1.AcceptPayload(Outline("m1", "src/A.cs"));
        target1.AcceptPayload(new MutationCodeResult("m1", ReplacementCode: "void A() { }", Succeeded: true));
        coord.ShowPlan(new FakePlan(task1, task2));
        var opened = new List<IPlanTaskNode>();
        var openedOnce = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        coord.PlanTaskFocusRequested += task =>
        {
            opened.Add(task);
            openedOnce.TrySetResult();
        };

        await modal.FocusFirstAvailableMutationAsync();
        coord.OrderedMutationQueue.Single().State = MutationState.Applied;
        Assert.Equal(TimeSpan.FromSeconds(5), modal.AllDoneAutoCloseWithNext);
        modal.AllDoneAutoCloseWithNext = TimeSpan.FromHours(1); // never within the test, however slow the machine
        modal.AllDoneAutoClose = TimeSpan.FromMilliseconds(10); // a next task gets the longer delay instead
        modal.AdvanceFocusModeNext("m1");
        await Task.Delay(150);

        Assert.True(modal.IsAllDone);
        Assert.Equal("✓ Task 1/2 done", modal.AllDoneText);
        Assert.Equal("1 applied · 1 file", modal.AllDoneSummary);
        Assert.Equal("Next: 2. Use it", modal.AllDoneNextText);
        Assert.Equal("Check: Run the app: the A tab opens.", modal.AllDoneCheckText); // what to try now that it is applied
        Assert.True(modal.HasAllDoneCheck);
        Assert.False(modal.IsPlanDone);

        task1.IsActive = false;
        task1.HasSettledRun = true;
        Assert.True(router.TryExecuteShortcut(new(AppKey.Space, KeyModifier.Ctrl)));
        await openedOnce.Task.WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Same(task2, Assert.Single(opened));
        Assert.False(modal.IsFocusModeActive);
    }

    [Fact]
    public async Task FocusFirstAvailableMutation_PrefersUnblockedTaskWhenSelectedTaskIsApplyBlocked()
    {
        var (_, coord, sessions, modal) = CreatePlanContext();
        var run1 = Guid.NewGuid();
        var run2 = Guid.NewGuid();
        var task1 = new FakePlanTask(1, "Task 1") { IsActive = true, TaskRecordId = run1 };
        var task2 = new FakePlanTask(2, "Task 2", task1.Id) { IsActive = true, TaskRecordId = run2 };

        var target1 = coord.BeginRun(run1, task1.Id, inOwnSession: false);
        target1.AcceptPayload(Outline("m1", "src/A.cs"));
        target1.AcceptPayload(new MutationCodeResult("m1", ReplacementCode: "void A() { }", Succeeded: true));

        var target2 = coord.BeginRun(run2, task2.Id, inOwnSession: true);
        target2.ApplyBlockedReason = "Apply task 1 first.";
        target2.AcceptPayload(Outline("m2", "src/B.cs"));
        target2.AcceptPayload(new MutationCodeResult("m2", ReplacementCode: "void B() { }", Succeeded: true));

        coord.ShowPlan(new FakePlan(task1, task2));
        Assert.True(coord.SelectRun(run2)); // Task 2 is selected, but blocked on Task 1

        await modal.FocusFirstAvailableMutationAsync();

        Assert.Equal(run1, sessions.Selected.RunId);
        Assert.Equal("m1", modal.InspectionFocusMutation?.Vertex.Id);
    }

    [Fact]
    public void AppliedMutation_DisablesPrimaryCommandsAndEnablesReArmAndReDirectApply()
    {
        var (coord, modal, _) = CreateTestContext();
        var vertex = new MutationVertex
        {
            Id = "m1",
            TargetSymbol = "Foo",
            ReplacementCode = "void Foo() {}",
            State = MutationState.Applied
        };
        Enqueue(coord, vertex);
        coord.WorkflowEngine!.InitializeChangeSet(StagingGraphEvaluator.ProjectToDomain(coord.OrderedMutationQueue));

        modal.EnterFocusModeFor(vertex);

        Assert.False(modal.LocateAndCopyCommand.CanExecute(null));
        Assert.False(modal.DirectApplyCommand.CanExecute(null));
        Assert.False(modal.MarkDoneCommand.CanExecute(null));
        Assert.False(modal.DiscardCommand.CanExecute(null));
        Assert.True(modal.ReArmCommand.CanExecute(null));
        Assert.True(modal.ReDirectApplyCommand.CanExecute(null));
    }

    [Fact]
    public async Task ReArmCommand_OnAppliedMutation_ArmsItemInWorkflowEngine()
    {
        var sp = PresentationHost.Create();
        var sessions = new StagingSessions(new TaskStagingSessionFactory(new FakeMutationStagingDispatcher()));
        var coord = new StagingAreaCoordinatorViewModel(
            sp.GetRequiredService<IUiDispatcher>(),
            sessions,
            sp.GetRequiredService<IStagingGraphBuilder>(),
            sp.GetRequiredService<IStagingBranchSynthesisService>(),
            sp.GetRequiredService<IAgentProfileProvider>(),
            sp.GetRequiredService<IClipboardService>(),
            sp.GetRequiredService<ICodeHighlightingService>(),
            sp.GetRequiredService<WonderBuild.Core.Configuration.IUserSettingsSource>());
        using var modal = new InspectionFocusModalViewModel(coord, sp.GetRequiredService<IUiDispatcher>());
        var vertex = new MutationVertex
        {
            Id = "m1",
            FilePath = "src/Foo.cs",
            TargetSymbol = "Foo",
            SearchAnchor = "void Foo()",
            ReplacementCode = "void Foo() { }",
            State = MutationState.Applied
        };
        Enqueue(coord, vertex);
        coord.WorkflowEngine!.InitializeChangeSet(StagingGraphEvaluator.ProjectToDomain(coord.OrderedMutationQueue));

        modal.EnterFocusModeFor(vertex);
        await ((AsyncRelayCommand)modal.ReArmCommand).ExecuteAsync();

        Assert.NotNull(coord.WorkflowEngine.CurrentlyArmedItem);
        Assert.Equal("m1", coord.WorkflowEngine.CurrentlyArmedItem.Id.MutationId);
        Assert.Equal(MutationState.Active, vertex.State);
    }

    [Fact]
    public void ReadOnlyMutation_DisablesAllMutatingCommandsInFocusModal()
    {
        var (coord, modal, _) = CreateTestContext();
        var vertex = new MutationVertex
        {
            Id = "m1",
            TargetSymbol = "Foo",
            ReplacementCode = "void Foo() {}",
            State = MutationState.Pending,
            IsReadOnly = true
        };
        Enqueue(coord, vertex);

        modal.EnterFocusModeFor(vertex);

        Assert.False(modal.LocateAndCopyCommand.CanExecute(null));
        Assert.False(modal.DirectApplyCommand.CanExecute(null));
        Assert.False(modal.ReArmCommand.CanExecute(null));
        Assert.False(modal.ReDirectApplyCommand.CanExecute(null));
        Assert.False(modal.MarkDoneCommand.CanExecute(null));
        Assert.False(modal.DiscardCommand.CanExecute(null));
        Assert.False(modal.RetryCommand.CanExecute(null));
        Assert.False(modal.AskAboutThisCommand.CanExecute(null));
    }

    [Fact]
    public async Task CanFocusFirstMutation_NotifiesWhenTask2LoadsInUnselectedSession()
    {
        var (_, coord, sessions, modal) = CreatePlanContext();
        var run1 = Guid.NewGuid();
        var run2 = Guid.NewGuid();
        var task1 = new FakePlanTask(1, "Task 1") { IsActive = true, TaskRecordId = run1 };
        var task2 = new FakePlanTask(2, "Task 2", task1.Id) { IsActive = true, TaskRecordId = run2 };

        var target1 = coord.BeginRun(run1, task1.Id, inOwnSession: false);
        target1.AcceptPayload(Outline("m1", "src/A.cs"));
        target1.AcceptPayload(new MutationCodeResult("m1", ReplacementCode: "void A() { }", Succeeded: true));
        coord.RejectOpenMutations();

        var target2 = coord.BeginRun(run2, task2.Id, inOwnSession: true);
        target2.AcceptPayload(Outline("m2", "src/B.cs"));

        coord.ShowPlan(new FakePlan(task1, task2));
        Assert.False(modal.CanFocusFirstMutation());

        int canExecuteChanges = 0;
        modal.FocusFirstMutationCommand.CanExecuteChanged += (_, _) => canExecuteChanges++;

        target2.AcceptPayload(new MutationCodeResult("m2", ReplacementCode: "void B() { }", Succeeded: true));

        Assert.True(canExecuteChanges > 0);
        Assert.True(modal.CanFocusFirstMutation());

        await modal.FocusFirstAvailableMutationAsync();
        Assert.Equal(run2, sessions.Selected.RunId);
        Assert.Equal("m2", modal.InspectionFocusMutation?.Vertex.Id);
    }

    [Fact]
    public void EnterFocusModeFor_WhileAllIsDone_ClearsAllIsDoneAndCancelsTimer()
    {
        var (coord, modal, _) = CreateTestContext();
        var vertex = new MutationVertex { Id = "m1", TargetSymbol = "Target", ReplacementCode = "code();" };
        Enqueue(coord, vertex);

        modal.EnterFocusModeFor(vertex);
        modal.AllIsDone();
        Assert.True(modal.IsAllDone);

        modal.EnterFocusModeFor(vertex);
        Assert.True(modal.IsFocusModeActive);
        Assert.False(modal.IsAllDone);
    }

    [Fact]
    public async Task FocusFirstAvailableMutation_WithoutShownPlan_StaysOnSelectedSession()
    {
        var (_, coord, sessions, modal) = CreatePlanContext();
        var run1 = Guid.NewGuid();
        var run2 = Guid.NewGuid();

        var target1 = coord.BeginRun(run1, null, inOwnSession: false);
        target1.AcceptPayload(Outline("m1", "src/A.cs"));
        target1.AcceptPayload(new MutationCodeResult("m1", ReplacementCode: "void A() { }", Succeeded: true));
        coord.OrderedMutationQueue.Single().State = MutationState.Applied;

        var target2 = coord.BeginRun(run2, null, inOwnSession: true);
        target2.AcceptPayload(Outline("m2", "src/B.cs"));
        target2.AcceptPayload(new MutationCodeResult("m2", ReplacementCode: "void B() { }", Succeeded: true));

        await modal.FocusFirstAvailableMutationAsync();

        Assert.Equal(run1, sessions.Selected.RunId);
        Assert.Equal("m1", modal.InspectionFocusMutation?.Vertex.Id);
    }

    [Fact]
    public async Task LocateAndCopyCommand_RoutesThroughStagingActions_ReportsStatusAndRespectsPlanBlock()
    {
        var sp = PresentationHost.Create();
        var dispatcher = new FakeMutationStagingDispatcher();
        var sessions = new StagingSessions(new TaskStagingSessionFactory(dispatcher));
        var coord = new StagingAreaCoordinatorViewModel(
            sp.GetRequiredService<IUiDispatcher>(),
            sessions,
            sp.GetRequiredService<IStagingGraphBuilder>(),
            sp.GetRequiredService<IStagingBranchSynthesisService>(),
            sp.GetRequiredService<IAgentProfileProvider>(),
            sp.GetRequiredService<IClipboardService>(),
            sp.GetRequiredService<ICodeHighlightingService>(),
            sp.GetRequiredService<WonderBuild.Core.Configuration.IUserSettingsSource>(),
            stagingDispatcher: dispatcher);
        using var modal = new InspectionFocusModalViewModel(coord, sp.GetRequiredService<IUiDispatcher>());

        var statuses = new List<string>();
        coord.StatusReported += s => statuses.Add(s);

        var vertex = new MutationVertex
        {
            Id = "m1",
            FilePath = "src/Foo.cs",
            TargetSymbol = "Foo",
            SearchAnchor = "void Foo()",
            ReplacementCode = "void Foo() { }",
            State = MutationState.Pending
        };
        Enqueue(coord, vertex);
        coord.WorkflowEngine!.InitializeChangeSet(StagingGraphEvaluator.ProjectToDomain(coord.OrderedMutationQueue));

        sessions.Selected.ApplyBlockedReason = "Task 1 must be applied first.";
        modal.EnterFocusModeFor(vertex);
        await ((AsyncRelayCommand)modal.LocateAndCopyCommand).ExecuteAsync();

        Assert.Null(coord.WorkflowEngine.CurrentlyArmedItem);
        Assert.Contains(statuses, s => s.Contains("Task 1 must be applied first.", StringComparison.Ordinal));

        sessions.Selected.ApplyBlockedReason = null;
        await ((AsyncRelayCommand)modal.LocateAndCopyCommand).ExecuteAsync();

        Assert.NotNull(coord.WorkflowEngine.CurrentlyArmedItem);
        Assert.Contains(statuses, s => s.Contains("Paste to apply (", StringComparison.Ordinal));
    }

    [Fact]
    public async Task DiscardCommand_InFocusModal_RejectsCardAndMovesToRejectedDrawer()
    {
        var (_, coord, _, modal) = CreatePlanContext();
        coord.AcceptPayload(Outline("m1", "src/A.cs"));
        coord.AcceptPayload(new MutationCodeResult("m1", ReplacementCode: "void A() { }", Succeeded: true));

        var vertex = coord.OrderedMutationQueue.Single();
        var fileGroup = ((StagingGraph)coord.StagingGraph!).Vertices.OfType<FileGroupVertex>().Single();

        modal.EnterFocusModeFor(vertex);
        await ((AsyncRelayCommand)modal.DiscardCommand).ExecuteAsync();

        Assert.True(vertex.IsRejected);
        Assert.Equal(MutationState.Skipped, vertex.State);
        Assert.Contains(vertex, fileGroup.RejectedMutations);
    }

    [Fact]
    public async Task PeekInEditorCommand_WorksForReadOnlyAndAppliedWithoutArming()
    {
        var sp = PresentationHost.Create();
        var fakeDispatcher = new FakeMutationStagingDispatcher();
        var sessions = new StagingSessions(new TaskStagingSessionFactory(fakeDispatcher));
        var coord = new StagingAreaCoordinatorViewModel(
            sp.GetRequiredService<IUiDispatcher>(),
            sessions,
            sp.GetRequiredService<IStagingGraphBuilder>(),
            sp.GetRequiredService<IStagingBranchSynthesisService>(),
            sp.GetRequiredService<IAgentProfileProvider>(),
            sp.GetRequiredService<IClipboardService>(),
            sp.GetRequiredService<ICodeHighlightingService>(),
            sp.GetRequiredService<WonderBuild.Core.Configuration.IUserSettingsSource>(),
            stagingDispatcher: fakeDispatcher);
        using var modal = new InspectionFocusModalViewModel(coord, sp.GetRequiredService<IUiDispatcher>());

        var vertex = new MutationVertex
        {
            Id = "m1",
            FilePath = "src/Foo.cs",
            TargetSymbol = "Foo",
            SearchAnchor = "void Foo()",
            ReplacementCode = "void Foo() { }",
            State = MutationState.Applied,
            IsReadOnly = true
        };
        Enqueue(coord, vertex);

        modal.EnterFocusModeFor(vertex);
        Assert.True(modal.PeekInEditorCommand.CanExecute(null));

        await ((AsyncRelayCommand)modal.PeekInEditorCommand).ExecuteAsync();

        // An applied change is peeked where its applied code is: its anchor is no longer in the file.
        Assert.Equal(0, fakeDispatcher.PeekInEditorCallCount);
        Assert.Equal(1, fakeDispatcher.ShowAppliedCallCount);
        Assert.Equal("src/Foo.cs", fakeDispatcher.LastShownFilePath);
        Assert.Equal("void Foo() { }", fakeDispatcher.LastShownAppliedCode);
        Assert.Null(coord.WorkflowEngine!.CurrentlyArmedItem);
        Assert.Equal(MutationState.Applied, vertex.State);
    }

    [Fact]
    public async Task CopyCode_CopiesTheNewCodeWithoutArming_AndSaysWhatToDoNext()
    {
        var sp = PresentationHost.Create();
        var dispatcher = new FakeMutationStagingDispatcher();
        var coord = new StagingAreaCoordinatorViewModel(
            sp.GetRequiredService<IUiDispatcher>(),
            new StagingSessions(new TaskStagingSessionFactory(dispatcher)),
            sp.GetRequiredService<IStagingGraphBuilder>(),
            sp.GetRequiredService<IStagingBranchSynthesisService>(),
            sp.GetRequiredService<IAgentProfileProvider>(),
            sp.GetRequiredService<IClipboardService>(),
            sp.GetRequiredService<ICodeHighlightingService>(),
            sp.GetRequiredService<WonderBuild.Core.Configuration.IUserSettingsSource>(),
            stagingDispatcher: dispatcher);
        using var modal = new InspectionFocusModalViewModel(coord, sp.GetRequiredService<IUiDispatcher>());
        var clipboard = (DummyClipboardService)sp.GetRequiredService<IClipboardService>();
        var refused = new MutationVertex { Id = "m1", FilePath = "Views/BoardPage.xaml", TargetSymbol = "MenuFlyout", Action = MutationAction.InsertBefore, SearchAnchor = "<MenuFlyoutSeparator />", ReplacementCode = "<MenuFlyoutItem Text=\"Move\" />" };
        var delete = new MutationVertex { Id = "m2", FilePath = "Old.cs", TargetSymbol = "Old.cs", Action = MutationAction.DeleteFile };
        Enqueue(coord, refused);
        Enqueue(coord, delete);

        modal.EnterFocusModeFor(refused);
        Assert.True(modal.CopyCodeCommand.CanExecute(null));
        await ((AsyncRelayCommand)modal.CopyCodeCommand).ExecuteAsync();

        Assert.Equal("<MenuFlyoutItem Text=\"Move\" />", clipboard.LastCopiedText);
        Assert.Null(coord.WorkflowEngine!.CurrentlyArmedItem); // copied, not armed
        Assert.Equal(InspectionFocusModalViewModel.CopiedHint, modal.CopyCodeHint);
        Assert.Contains("Mark Done (M)", modal.CopyCodeHint);

        modal.EnterFocusModeFor(delete);
        Assert.Null(modal.CopyCodeHint); // the hint was about the other change
        Assert.False(modal.CopyCodeCommand.CanExecute(null)); // a delete has no code to paste
    }

    [Fact]
    public async Task CopyCode_LeavingInspectionFocusClearsTheHint()
    {
        var (_, modal, clipboard, change, _) = CreateCopyContext();
        using var disposeModal = modal;

        clipboard.Release(); // a copy that finishes at once
        modal.EnterFocusModeFor(change);
        await ((AsyncRelayCommand)modal.CopyCodeCommand).ExecuteAsync();
        Assert.Equal(InspectionFocusModalViewModel.CopiedHint, modal.CopyCodeHint);

        modal.ExitFocusMode();

        Assert.Null(modal.CopyCodeHint);
        Assert.False(modal.CanCopyCode);
    }

    [Fact]
    public async Task CopyCode_MovingOnToAnotherChangeDuringTheCopyLeavesNoHint()
    {
        var (_, modal, clipboard, change, other) = CreateCopyContext();
        using var disposeModal = modal;

        modal.EnterFocusModeFor(change);
        var copying = ((AsyncRelayCommand)modal.CopyCodeCommand).ExecuteAsync();
        modal.EnterFocusModeFor(other);
        clipboard.Release();
        await copying;

        Assert.Null(modal.CopyCodeHint); // the copy finished for the change left behind
    }

    [Fact]
    public async Task CanCopyCode_StaysTrueWhileACopyRuns_ThoughTheCommandIsDisabled()
    {
        var (_, modal, clipboard, change, _) = CreateCopyContext();
        using var disposeModal = modal;

        modal.EnterFocusModeFor(change);
        Assert.True(modal.CanCopyCode);
        var copying = ((AsyncRelayCommand)modal.CopyCodeCommand).ExecuteAsync();

        Assert.False(modal.CopyCodeCommand.CanExecute(null));
        Assert.True(modal.CanCopyCode); // the button stays shown

        clipboard.Release();
        await copying;
        Assert.True(modal.CanCopyCode);
    }

    private static (StagingAreaCoordinatorViewModel Coord, InspectionFocusModalViewModel Modal, GatedClipboard Clipboard, MutationVertex Change, MutationVertex Other) CreateCopyContext()
    {
        var sp = PresentationHost.Create();
        var dispatcher = new FakeMutationStagingDispatcher();
        var clipboard = new GatedClipboard();
        var coord = new StagingAreaCoordinatorViewModel(
            sp.GetRequiredService<IUiDispatcher>(),
            new StagingSessions(new TaskStagingSessionFactory(dispatcher)),
            sp.GetRequiredService<IStagingGraphBuilder>(),
            sp.GetRequiredService<IStagingBranchSynthesisService>(),
            sp.GetRequiredService<IAgentProfileProvider>(),
            clipboard,
            sp.GetRequiredService<ICodeHighlightingService>(),
            sp.GetRequiredService<WonderBuild.Core.Configuration.IUserSettingsSource>(),
            stagingDispatcher: dispatcher);
        var modal = new InspectionFocusModalViewModel(coord, sp.GetRequiredService<IUiDispatcher>());
        var change = new MutationVertex { Id = "m1", FilePath = "Views/BoardPage.xaml", TargetSymbol = "MenuFlyout", Action = MutationAction.InsertBefore, SearchAnchor = "<MenuFlyoutSeparator />", ReplacementCode = "<MenuFlyoutItem Text=\"Move\" />" };
        var other = new MutationVertex { Id = "m2", FilePath = "Views/BoardPage.xaml", TargetSymbol = "Other", Action = MutationAction.InsertBefore, SearchAnchor = "<Other />", ReplacementCode = "<Other2 />" };
        Enqueue(coord, change);
        Enqueue(coord, other);
        return (coord, modal, clipboard, change, other);
    }

    /// <summary>A clipboard whose copy finishes only when the test says so: a copy that is still running.</summary>
    private sealed class GatedClipboard : IClipboardService
    {
        private readonly TaskCompletionSource _gate = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Release() => _gate.TrySetResult();

        public Task SetTextAsync(string text) => _gate.Task;

        public Task<string> GetTextAsync() => Task.FromResult(string.Empty);
    }

    private static (StagingAreaCoordinatorViewModel Coord, InspectionFocusModalViewModel Modal, FakeMutationStagingDispatcher Dispatcher) CreateApplyContext(
        params MutationVertex[] vertices)
    {
        var sp = PresentationHost.Create();
        var dispatcher = new FakeMutationStagingDispatcher();
        var sessions = new StagingSessions(new TaskStagingSessionFactory(dispatcher));
        var coord = new StagingAreaCoordinatorViewModel(
            sp.GetRequiredService<IUiDispatcher>(),
            sessions,
            sp.GetRequiredService<IStagingGraphBuilder>(),
            sp.GetRequiredService<IStagingBranchSynthesisService>(),
            sp.GetRequiredService<IAgentProfileProvider>(),
            sp.GetRequiredService<IClipboardService>(),
            sp.GetRequiredService<ICodeHighlightingService>(),
            sp.GetRequiredService<WonderBuild.Core.Configuration.IUserSettingsSource>(),
            stagingDispatcher: dispatcher);
        var modal = new InspectionFocusModalViewModel(coord, sp.GetRequiredService<IUiDispatcher>());
        Enqueue(coord, vertices);
        coord.WorkflowEngine!.InitializeChangeSet(StagingGraphEvaluator.ProjectToDomain(coord.OrderedMutationQueue));
        return (coord, modal, dispatcher);
    }

    private static MutationVertex PendingChange(string id, string symbol, string challengeLevel = "low") => new()
    {
        Id = id,
        FilePath = $"src/{symbol}.cs",
        TargetSymbol = symbol,
        SearchAnchor = $"void {symbol}()",
        ReplacementCode = $"void {symbol}() {{ }}",
        ChallengeLevel = challengeLevel,
        State = MutationState.Pending
    };

    [Fact]
    public async Task ShowLastApplied_AfterADirectApply_ShowsThatChangesCode_FromTheNextChangeToo()
    {
        var first = PendingChange("m1", "Foo");
        var second = PendingChange("m2", "Bar");
        var (coord, modal, dispatcher) = CreateApplyContext(first, second);
        using var disposeModal = modal;

        modal.EnterFocusModeFor(first);
        Assert.False(modal.ShowLastAppliedCommand.CanExecute(null));

        await ((AsyncRelayCommand)modal.DirectApplyCommand).ExecuteAsync();

        Assert.Equal(0, dispatcher.ShowAppliedCallCount); // a plain Apply stays in the app
        Assert.Equal("m2", modal.InspectionFocusMutation?.Vertex.Id); // Inspect moved on to the next change
        Assert.Equal("Foo", modal.LastAppliedSymbol);
        Assert.Same(first, coord.LastDirectApplied);
        Assert.True(modal.ShowLastAppliedCommand.CanExecute(null));

        await ((AsyncRelayCommand)modal.ShowLastAppliedCommand).ExecuteAsync();

        Assert.Equal(1, dispatcher.ShowAppliedCallCount);
        Assert.Equal("src/Foo.cs", dispatcher.LastShownFilePath);
        Assert.Equal("void Foo() { }", dispatcher.LastShownAppliedCode);
    }

    [Fact]
    public async Task DirectApplyAndShow_AppliesThenShows_AndNeverSkipsTheHold()
    {
        var oneClick = PendingChange("m1", "Foo");
        var held = PendingChange("m2", "Bar", challengeLevel: "moderate");
        var (_, modal, dispatcher) = CreateApplyContext(oneClick, held);
        using var disposeModal = modal;

        modal.EnterFocusModeFor(held);
        Assert.True(modal.DirectApplyCommand.CanExecute(null));
        Assert.False(modal.DirectApplyAndShowCommand.CanExecute(null));

        modal.EnterFocusModeFor(oneClick);
        await ((AsyncRelayCommand)modal.DirectApplyAndShowCommand).ExecuteAsync();

        Assert.Equal(1, dispatcher.DirectApplyCallCount);
        Assert.Equal(MutationState.Applied, oneClick.State);
        Assert.Equal(1, dispatcher.ShowAppliedCallCount);
        Assert.Equal("void Foo() { }", dispatcher.LastShownAppliedCode);
    }

    [Fact]
    public async Task DirectApplyAndShow_WorksOnAHarderChange_OnceTheLimitIsOff()
    {
        var held = PendingChange("m2", "Bar", challengeLevel: "moderate");
        var (_, modal, dispatcher) = CreateApplyContext(held);
        using var disposeModal = modal;

        modal.EnterFocusModeFor(held);
        Assert.False(modal.DirectApplyAndShowCommand.CanExecute(null));

        held.DirectApplyLimited = false; // Limit Direct Apply turned off: no hold, so Apply & see may run
        Assert.True(modal.DirectApplyAndShowCommand.CanExecute(null));
        await ((AsyncRelayCommand)modal.DirectApplyAndShowCommand).ExecuteAsync();

        Assert.Equal(1, dispatcher.DirectApplyCallCount);
        Assert.Equal(1, dispatcher.ShowAppliedCallCount);
    }

    [Fact]
    public async Task SettledPlanTask_InspectUsesSettledSnapshotContextAndDoesNotAutoAdvanceOnLiveQueueChanges()
    {
        var sp = PresentationHost.Create();
        var settledRunId = Guid.NewGuid();
        var settledPlan = new ChangeSet(
            "Moderate",
            "Settled Snapshot Architecture",
            false,
            "None",
            Array.Empty<PlanChallenge>(),
            Array.Empty<PlanAlternative>(),
            new[]
            {
                new MutationTarget("s1", "src/Settled.cs", "desc", "S1", MutationAction.ReplaceSymbol, "void S1()"),
                new MutationTarget("s2", "src/Settled.cs", "desc", "S2", MutationAction.ReplaceSymbol, "void S2()")
            });
        var settledSnapshot = new TaskGraphSnapshot(
            settledPlan,
            string.Empty,
            null,
            Array.Empty<string>(),
            false,
            new[]
            {
                new MutationOverlay("", "s1", MutationState.Applied, MutationAction.ReplaceSymbol, "void S1()", "void S1() {}", IsRejected: false, ErrorMessage: null),
                new MutationOverlay("", "s2", MutationState.Applied, MutationAction.ReplaceSymbol, "void S2()", "void S2() {}", IsRejected: false, ErrorMessage: null)
            },
            new[] { ScopedMutationId.Direct("s1"), ScopedMutationId.Direct("s2") });
        var snapshots = new FakePlanTaskSnapshotSource((settledRunId, settledSnapshot));
        var sessions = new StagingSessions(new TaskStagingSessionFactory(new FakeMutationStagingDispatcher()));
        var coord = new StagingAreaCoordinatorViewModel(
            sp.GetRequiredService<IUiDispatcher>(),
            sessions,
            sp.GetRequiredService<IStagingGraphBuilder>(),
            sp.GetRequiredService<IStagingBranchSynthesisService>(),
            sp.GetRequiredService<IAgentProfileProvider>(),
            sp.GetRequiredService<IClipboardService>(),
            sp.GetRequiredService<ICodeHighlightingService>(),
            sp.GetRequiredService<WonderBuild.Core.Configuration.IUserSettingsSource>(),
            planSnapshots: snapshots);
        using var modal = new InspectionFocusModalViewModel(coord, sp.GetRequiredService<IUiDispatcher>());
        coord.MutationFocusRequested += v => modal.EnterFocusModeFor(v);

        // Live selected session has its own unrelated architectural notes & change
        coord.AcceptPayload(new TaskOutlineSchema(
            targetChanges: new[] { new TargetChangeItem("live1", "src/Live.cs", "desc", "Live1", MutationAction.ReplaceSymbol, "void Live1()") },
            architecturalNotes: "Live Session Architecture"));
        coord.AcceptPayload(new MutationCodeResult("live1", ReplacementCode: "void Live1() { }", Succeeded: true));

        var settledTask = new FakePlanTask(1, "Settled Task") { IsActive = false, HasSettledRun = true, TaskRecordId = settledRunId };
        // The settled task's changes load in the background (PreloadAsync), which raises StagingGraph once they are in.
        MutationVertex? SettledS1() => (coord.StagingGraph as StagingGraph)?.Vertices.OfType<PlanTaskVertex>().SingleOrDefault()?.ChangeSet?
            .Vertices.OfType<MutationVertex>().FirstOrDefault(m => m.Id == "s1");
        var loaded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        coord.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(StagingAreaCoordinatorViewModel.StagingGraph) && SettledS1()?.InspectCommand != null) loaded.TrySetResult();
        };
        coord.ShowPlan(new FakePlan(settledTask));
        await loaded.Task.WaitAsync(TimeSpan.FromSeconds(30));
        var settledS1 = SettledS1()!;

        Assert.NotNull(settledS1.InspectCommand);
        settledS1.InspectCommand!.Execute(null);

        Assert.True(modal.IsFocusModeActive);
        Assert.Same(settledS1, modal.InspectionFocusMutation?.Vertex);
        Assert.Equal("Settled Snapshot Architecture", modal.InspectionFocusMutation!.ArchitectureDescription);
        Assert.True(modal.CanNavigateNext);

        // Live session queue changes must NOT close or advance the settled read-only modal
        coord.RejectOpenMutations();
        Assert.True(modal.IsFocusModeActive);
        Assert.Same(settledS1, modal.InspectionFocusMutation?.Vertex);
    }

    [Fact]
    public async Task FocusFirstAvailableMutation_PrioritizesArmedChangeOnNonPrimaryAlternativeBranch()
    {
        var sp = PresentationHost.Create();
        var sessions = new StagingSessions(new TaskStagingSessionFactory(new FakeMutationStagingDispatcher()));
        var coord = new StagingAreaCoordinatorViewModel(
            sp.GetRequiredService<IUiDispatcher>(),
            sessions,
            sp.GetRequiredService<IStagingGraphBuilder>(),
            sp.GetRequiredService<IStagingBranchSynthesisService>(),
            sp.GetRequiredService<IAgentProfileProvider>(),
            sp.GetRequiredService<IClipboardService>(),
            sp.GetRequiredService<ICodeHighlightingService>(),
            sp.GetRequiredService<WonderBuild.Core.Configuration.IUserSettingsSource>());
        using var modal = new InspectionFocusModalViewModel(coord, sp.GetRequiredService<IUiDispatcher>());
        var mainVertex = new MutationVertex
        {
            Id = "m1",
            FilePath = "src/Main.cs",
            TargetSymbol = "MainRun",
            SearchAnchor = "void MainRun()",
            ReplacementCode = "void MainRun() { }"
        };
        var altVertex = new MutationVertex
        {
            Id = "am1",
            ScopeId = "alt-1",
            FilePath = "src/Alt.cs",
            TargetSymbol = "AltRun",
            SearchAnchor = "void AltRun()",
            ReplacementCode = "void AltRun() { }"
        };
        coord.QueueStore.Register(new[] { mainVertex, altVertex });
        coord.QueueStore.SetActiveQueue(new[] { mainVertex });
        coord.WorkflowEngine!.InitializeChangeSet(StagingGraphEvaluator.ProjectToDomain(new[] { mainVertex, altVertex }));

        await coord.ArmMutationAsync(altVertex.ScopedId);
        await modal.FocusFirstAvailableMutationAsync();

        Assert.True(modal.IsFocusModeActive);
        Assert.Same(altVertex, modal.InspectionFocusMutation?.Vertex);
    }

    private sealed class FakePlanTaskSnapshotSource : IPlanTaskSnapshotSource
    {
        private readonly Dictionary<Guid, TaskGraphSnapshot> _snapshots;
        public FakePlanTaskSnapshotSource(params (Guid Id, TaskGraphSnapshot Snapshot)[] entries) =>
            _snapshots = entries.ToDictionary(e => e.Id, e => e.Snapshot);
        public Task<TaskGraphSnapshot?> LoadAsync(Guid taskRecordId, CancellationToken ct = default) =>
            Task.FromResult(_snapshots.GetValueOrDefault(taskRecordId));
    }

    private sealed class FakePlan : IPlanGraphSource
    {
        private readonly List<IPlanTaskNode> _tasks;
        public FakePlan(params IPlanTaskNode[] tasks) => _tasks = tasks.ToList();
        public Guid? PlanId { get; } = Guid.NewGuid();
        public IReadOnlyList<IPlanTaskNode> TaskNodes => _tasks;
        public IReadOnlyList<PlanChallenge> RootChallenges { get; } = Array.Empty<PlanChallenge>();
        public event Action? StructureChanged { add { } remove { } }
        public event PropertyChangedEventHandler? PropertyChanged { add { } remove { } }
        public void OnChallengeChosen(PlanChallenge challenge) { }
    }

    private sealed class FakePlanTask : IPlanTaskNode
    {
        public FakePlanTask(int number, string title, params Guid[] needs)
        {
            Number = number;
            Title = title;
            NeedIds = needs;
        }
        public Guid Id { get; } = Guid.NewGuid();
        public int Number { get; }
        public string Title { get; }
        public IReadOnlyList<Guid> NeedIds { get; }
        public Guid? TaskRecordId { get; init; }
        public bool IsActive { get; set; }
        public bool HasSettledRun { get; set; }
        public string? Check { get; init; }
        public event PropertyChangedEventHandler? PropertyChanged { add { } remove { } }
    }
}
