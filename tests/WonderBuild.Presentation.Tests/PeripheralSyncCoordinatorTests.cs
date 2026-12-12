using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using WonderBuild.Core.Context;
using WonderBuild.Core.Ipc;
using WonderBuild.Core.Models;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.Common;
using WonderBuild.Presentation.Services;
using WonderBuild.Tests.Shared;
using Xunit;

namespace WonderBuild.Presentation.Tests;

public sealed class PeripheralSyncCoordinatorTests
{
    private sealed class StubWorkflowEngine : IMutationWorkflowEngine
    {
        public MutationItemState? CurrentlyArmedItem { get; set; }
        public IReadOnlyList<MutationItemState> Items => Array.Empty<MutationItemState>();
        public event Action<MutationItemState>? ItemStateChanged { add { } remove { } }
        public event Action<MutationItemState?>? ArmedItemChanged { add { } remove { } }

        public MutationStatusEventPayload? LastHandledStatusEvent { get; private set; }

        public Task<bool> ArmAsync(ScopedMutationId scopedId, CancellationToken ct = default) => Task.FromResult(true);
        public Task<bool> DirectApplyAsync(ScopedMutationId scopedId, CancellationToken ct = default) => Task.FromResult(true);
        public Task<bool> DisarmAsync(CancellationToken ct = default) => Task.FromResult(true);
        public Task<bool> DisarmAsync(string? reason, CancellationToken ct = default) => Task.FromResult(true);
        public Task MarkDoneAsync(ScopedMutationId scopedId, CancellationToken ct = default) => Task.CompletedTask;
        public Task DiscardAsync(ScopedMutationId scopedId, CancellationToken ct = default) => Task.CompletedTask;
        public Task LocateAgainAsync(CancellationToken ct = default) => Task.CompletedTask;
        public void InitializeChangeSet(IEnumerable<MutationItemState> items) { }
        public void HandleStatusEvent(MutationStatusEventPayload statusEvent) => LastHandledStatusEvent = statusEvent;
        public void HandleDisarmEvent(MutationDisarmedEventPayload disarmEvent) { }
    }

    [Theory]
    [InlineData(MutationState.Applied, true)]
    [InlineData(MutationState.Active, false)]
    public void OnMutationStatusChanged_RequestsFocusOnlyWhenApplied(MutationState state, bool expectFocus)
    {
        var peripheral = new FakeEditorPeripheral();
        var workflowEngine = new StubWorkflowEngine();
        var dispatcher = new ImmediateUiDispatcher();
        var dockingService = new DummyHostDockingService();

        var coordinator = new PeripheralSyncCoordinator(peripheral, workflowEngine, dispatcher, dockingService);

        peripheral.RaiseMutationStatusChanged(new MutationStatusEventPayload("mut-1", state, "src/Test.cs"));

        Assert.Equal(expectFocus, dockingService.FocusRequested);
    }

    [Fact]
    public void WindowControlRequests_FromPeripheral_DelegateToDockingService()
    {
        var peripheral = new FakeEditorPeripheral();
        var workflowEngine = new StubWorkflowEngine();
        var dispatcher = new ImmediateUiDispatcher();
        var dockingService = new DummyHostDockingService();

        var coordinator = new PeripheralSyncCoordinator(peripheral, workflowEngine, dispatcher, dockingService);

        Assert.False(dockingService.FocusRequested);
        Assert.False(dockingService.CloseRequested);

        peripheral.RaiseFocusRequested();
        Assert.True(dockingService.FocusRequested);

        peripheral.RaiseCloseRequested();
        Assert.True(dockingService.CloseRequested);
    }

    [Fact]
    public void The_editors_close_asks_the_user_answers_the_editor_and_a_cancel_keeps_the_app_open()
    {
        var peripheral = new FakeEditorPeripheral();
        var dockingService = new DummyHostDockingService { ConfirmCloseAnswer = false };
        var coordinator = new PeripheralSyncCoordinator(peripheral, new StubWorkflowEngine(), new ImmediateUiDispatcher(), dockingService);

        peripheral.RaiseCloseRequested();
        Assert.False(dockingService.CloseRequested);
        Assert.Equal(new[] { false }, peripheral.CloseAnswers);

        // A later close asks again, and this time the user says yes: the answer goes out before the close.
        dockingService.ConfirmCloseAnswer = true;
        peripheral.RaiseCloseRequested();
        Assert.True(dockingService.CloseRequested);
        Assert.Equal(new[] { false, true }, peripheral.CloseAnswers);
        Assert.Equal(2, dockingService.ConfirmCloseCount);
    }

    [Fact]
    public void The_exit_question_comes_forward_and_a_failed_one_keeps_the_app_open()
    {
        var peripheral = new FakeEditorPeripheral();
        var dockingService = new DummyHostDockingService { ConfirmCloseFailure = new InvalidOperationException("no dialog") };
        var coordinator = new PeripheralSyncCoordinator(peripheral, new StubWorkflowEngine(), new ImmediateUiDispatcher(), dockingService);

        peripheral.RaiseCloseRequested();

        Assert.True(dockingService.FocusedBeforeConfirm); // not hidden behind the editor
        Assert.False(dockingService.CloseRequested); // unknown whether work would be lost: kept open
        Assert.Equal(new[] { false }, peripheral.CloseAnswers);
    }

    /// <summary>A dispatcher whose posts wait until the test runs them, in any order; Invoke would block a real one.</summary>
    private sealed class QueuedUiDispatcher : IUiDispatcher
    {
        public List<Action> Posted { get; } = new();
        public void Invoke(Action action) => throw new InvalidOperationException("Invoke waits for the main thread.");
        public T Invoke<T>(Func<T> callback) => throw new InvalidOperationException("Invoke waits for the main thread.");
        public Task InvokeAsync(Action action)
        {
            Posted.Add(action);
            return Task.CompletedTask;
        }
        public Task<T> InvokeAsync<T>(Func<T> callback) => throw new InvalidOperationException("Not used here.");
    }

    [Fact]
    public async Task RefreshWorkspaceInfo_AFailedQuery_KeepsTheWorkspace_AndANoFolderAnswerClearsIt()
    {
        string root = Path.Combine(Path.GetTempPath(), "wb-ws-keep");
        var peripheral = new FakeEditorPeripheral { WorkspaceInfo = new WorkspaceInfoPayload(true, root, "Folder") };
        var coordinator = new PeripheralSyncCoordinator(peripheral, new StubWorkflowEngine(), new ImmediateUiDispatcher(), new DummyHostDockingService());
        await coordinator.RefreshWorkspaceInfoAsync();
        string? key = coordinator.WorkspaceKey;
        Assert.NotNull(key);

        peripheral.WorkspaceInfo = null; // the editor's answer failed
        await coordinator.RefreshWorkspaceInfoAsync();
        Assert.Equal(key, coordinator.WorkspaceKey);
        Assert.Equal("Folder", coordinator.WorkspaceName);

        peripheral.WorkspaceInfo = WorkspaceInfoPayload.Empty; // the editor has no folder open
        await coordinator.RefreshWorkspaceInfoAsync();
        Assert.Null(coordinator.WorkspaceKey);
    }

    [Fact]
    public void ConnectionStatus_IsPostedNotWaitedFor_SoABusyMainThreadCannotFailTheHandshake()
    {
        var peripheral = new FakeEditorPeripheral();
        var dispatcher = new QueuedUiDispatcher();
        var coordinator = new PeripheralSyncCoordinator(peripheral, new StubWorkflowEngine(), dispatcher, new DummyHostDockingService());

        peripheral.RaiseConnectionStatusChanged("Connecting to the editor...", false);

        Assert.Single(dispatcher.Posted);
        dispatcher.Posted[0]();
        Assert.Equal("Connecting to the editor...", coordinator.ConnectionStatus);
    }

    [Fact]
    public void ConnectionStatus_AnOlderPostRunningLate_DoesNotOverwriteTheNewerStatus()
    {
        var peripheral = new FakeEditorPeripheral();
        var dispatcher = new QueuedUiDispatcher();
        var coordinator = new PeripheralSyncCoordinator(peripheral, new StubWorkflowEngine(), dispatcher, new DummyHostDockingService());

        peripheral.RaiseConnectionStatusChanged("Connecting to the editor...", false);
        peripheral.RaiseConnectionStatusChanged("Connected", true);

        dispatcher.Posted[1]();
        dispatcher.Posted[0]();

        Assert.True(coordinator.IsConnected);
        Assert.Equal("Connected", coordinator.ConnectionStatus);
    }
}
