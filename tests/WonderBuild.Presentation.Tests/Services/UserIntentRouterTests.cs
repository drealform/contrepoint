using Microsoft.Extensions.DependencyInjection;
using WonderBuild.Core.History;
using WonderBuild.Presentation.Staging.ViewModels.Components;
using WonderBuild.Presentation.ViewModels.Components;

namespace WonderBuild.Presentation.Tests.Services;

public sealed class UserIntentRouterTests
{
    private static IServiceProvider CreateServices() => PresentationHost.Create();

    [Theory]
    [InlineData(AppKey.Escape)]
    [InlineData(AppKey.Space)]
    [InlineData(AppKey.D)]
    [InlineData(AppKey.M)]
    [InlineData(AppKey.Delete)]
    [InlineData(AppKey.X)]
    [InlineData(AppKey.S)]
    [InlineData(AppKey.Left)]
    [InlineData(AppKey.Right)]
    [InlineData(AppKey.R)]
    [InlineData(AppKey.B)]
    public void FocusModalShortcuts_WhenModalInactive_DoNotExecute(AppKey key)
    {
        var sp = CreateServices();
        var coordinator = sp.GetRequiredService<IUserIntentRouter>();
        Assert.False(sp.GetRequiredService<InspectionFocusModalViewModel>().IsFocusModeActive);

        Assert.False(coordinator.TryExecuteShortcut(new(key)));
    }

    [Theory]
    [InlineData(UserIntentAction.ExitFocus)]
    [InlineData(UserIntentAction.AdvanceOrLocate)]
    public void FocusModalIntents_WhenModalInactive_DoNotExecute(UserIntentAction intent)
    {
        var sp = CreateServices();
        var coordinator = sp.GetRequiredService<IUserIntentRouter>();
        Assert.False(sp.GetRequiredService<InspectionFocusModalViewModel>().IsFocusModeActive);

        Assert.False(coordinator.TryExecuteIntent(intent));
    }

    [Fact]
    public void ArmedHudShortcuts_WhenModalActive_AreOverriddenByModal()
    {
        var sp = CreateServices();
        var coordinator = sp.GetRequiredService<IUserIntentRouter>();
        var focus = sp.GetRequiredService<InspectionFocusModalViewModel>();

        // Open modal
        focus.IsFocusModeActive = true;

        // Escape should trigger ExitFocus on modal rather than disarming HUD
        bool handled = coordinator.TryExecuteShortcut(new(AppKey.Escape));
        Assert.True(handled);
        Assert.False(focus.IsFocusModeActive);
    }

    [Fact]
    public void VisualGraphEntry_WhenModalInactive_RespectsCanFocusFirstMutation()
    {
        var sp = CreateServices();
        var coordinator = sp.GetRequiredService<IUserIntentRouter>();
        var focus = sp.GetRequiredService<InspectionFocusModalViewModel>();

        Assert.False(focus.IsFocusModeActive);
        Assert.False(focus.CanFocusFirstMutation());

        // Ctrl+Space is blocked when no mutations are loaded
        bool executed = coordinator.TryExecuteShortcut(new(AppKey.Space, KeyModifier.Ctrl));
        Assert.False(executed);
    }

    [Fact]
    public void CtrlSpace_IsBlockedWhenFocusOpen_UnlessAllIsDone()
    {
        var sp = CreateServices();
        var router = sp.GetRequiredService<IUserIntentRouter>();
        var coord = sp.GetRequiredService<WonderBuild.Presentation.Staging.ViewModels.Components.StagingAreaCoordinatorViewModel>();
        var focus = sp.GetRequiredService<InspectionFocusModalViewModel>();

        var vertex = new WonderBuild.Presentation.Staging.ViewModels.Graph.MutationVertex
        {
            Id = "m1",
            TargetSymbol = "Foo",
            ReplacementCode = "void Foo() {}"
        };
        coord.QueueStore.Register(new[] { vertex });
        coord.QueueStore.SetActiveQueue(new[] { vertex });

        focus.EnterFocusModeFor(vertex);
        Assert.True(focus.IsFocusModeActive);
        Assert.False(focus.IsAllDone);
        Assert.False(router.TryExecuteShortcut(new(AppKey.Space, KeyModifier.Ctrl)));

        focus.AllIsDone();
        Assert.True(focus.IsAllDone);
        Assert.True(router.TryExecuteShortcut(new(AppKey.Space, KeyModifier.Ctrl)));
        Assert.False(focus.IsAllDone);
        Assert.True(focus.IsFocusModeActive);
    }

    [Fact]
    public void SessionHistoryIntents_RouteToSessionCommands()
    {
        var sp = CreateServices();
        var coordinator = sp.GetRequiredService<IUserIntentRouter>();
        var history = sp.GetRequiredService<SessionHistoryViewModel>();

        var sessionId = Guid.NewGuid();
        var tab1 = new TaskTabViewModel(new TaskHeaderRecord(Guid.NewGuid(), sessionId, 1, "Task 1", null, DateTime.UtcNow, null, TaskRunStatus.Completed, TaskMutationSummary.Empty));
        var tab2 = new TaskTabViewModel(new TaskHeaderRecord(Guid.NewGuid(), sessionId, 2, "Task 2", null, DateTime.UtcNow, null, TaskRunStatus.Completed, TaskMutationSummary.Empty));

        history.TaskTabs.Add(tab1);
        history.TaskTabs.Add(tab2);
        history.SelectedTaskTab = tab1;

        bool nextHandled = coordinator.TryExecuteIntent(UserIntentAction.SelectNextTask);
        Assert.True(nextHandled);
        Assert.Equal(tab2, history.SelectedTaskTab);

        bool prevHandled = coordinator.TryExecuteIntent(UserIntentAction.SelectPreviousTask);
        Assert.True(prevHandled);
        Assert.Equal(tab1, history.SelectedTaskTab);
    }

    [Fact]
    public void CanConfigurePrompt_TrueWhenIdle_EvenWithEmptyPrompt()
    {
        var sp = CreateServices();
        var prompt = sp.GetRequiredService<PromptExecutionViewModel>();
        prompt.UserPrompt = string.Empty;

        // Prompt is empty, cannot send, but CAN configure prompt parameters (mode, quick, scope)
        Assert.False(prompt.CanSendPrompt);
        Assert.True(prompt.CanConfigurePrompt);

        // While generating, both cannot send and cannot configure
        prompt.PipelineCoordinator.IsGenerating = true;
        Assert.False(prompt.CanSendPrompt);
        Assert.False(prompt.CanConfigurePrompt);
    }

    [Fact]
    public void SubmitPromptIntent_GuardedByCanSendPrompt()
    {
        var sp = CreateServices();
        var coordinator = sp.GetRequiredService<IUserIntentRouter>();
        var prompt = sp.GetRequiredService<PromptExecutionViewModel>();
        prompt.UserPrompt = "Refactor this module";

        // When not generating (and prompt has content), CanSendPrompt is true
        Assert.True(prompt.CanSendPrompt);
        bool handled = coordinator.TryExecuteIntent(UserIntentAction.SubmitPrompt);
        Assert.True(handled);

        // When generating, CanSendPrompt is false and intent execution is blocked
        prompt.PipelineCoordinator.IsGenerating = true;
        Assert.False(prompt.CanSendPrompt);
        handled = coordinator.TryExecuteIntent(UserIntentAction.SubmitPrompt);
        Assert.False(handled);
    }

    [Fact]
    public void FocusMode_KeyL_TriggersPeekInEditorOnlyWhenFocusModeActive()
    {
        var sp = CreateServices();
        var router = sp.GetRequiredService<IUserIntentRouter>();
        var coord = sp.GetRequiredService<WonderBuild.Presentation.Staging.ViewModels.Components.StagingAreaCoordinatorViewModel>();
        var focus = sp.GetRequiredService<InspectionFocusModalViewModel>();

        var vertex = new WonderBuild.Presentation.Staging.ViewModels.Graph.MutationVertex
        {
            Id = "m1",
            FilePath = "src/Foo.cs",
            TargetSymbol = "Foo",
            ReplacementCode = "void Foo() {}"
        };
        coord.QueueStore.Register(new[] { vertex });
        coord.QueueStore.SetActiveQueue(new[] { vertex });

        Assert.False(router.TryExecuteShortcut(new(AppKey.L)));

        focus.EnterFocusModeFor(vertex);
        Assert.True(router.TryExecuteShortcut(new(AppKey.L)));
    }
}
