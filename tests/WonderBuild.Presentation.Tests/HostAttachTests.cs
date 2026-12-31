using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using WonderBuild.Core.Ipc;
using WonderBuild.Core.Models;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.Services;
using WonderBuild.Tests.Shared;

namespace WonderBuild.Presentation.Tests;

/// <summary>Moving the Brain between editor windows (docs/hands-protocol.md, "Control pipe").</summary>
public sealed class HostAttachTests
{
    private const string RootA = @"C:\Dev\FolderA";
    private const string RootB = @"C:\Dev\FolderB";
    private static readonly string KeyA = WorkspaceInfoPayload.ComputeWorkspaceKey(RootA)!;

    private static HostCandidate B(HostAttachReason reason, string pipe = "pipe-b") => new(pipe, RootB, "FolderB", reason);

    [Theory]
    // Connected to that very window: a command only brings the Brain forward.
    [InlineData(true, "pipe-b", RootB, HostAttachReason.Command, false, HostAttachDecision.FocusOnly)]
    [InlineData(true, "pipe-b", RootB, HostAttachReason.Startup, false, HostAttachDecision.Ignore)]
    // Connected to another window: a window that only opened never takes it; a command asks (another folder) or moves it.
    [InlineData(true, "pipe-a", RootA, HostAttachReason.Startup, false, HostAttachDecision.Ignore)]
    [InlineData(true, "pipe-a", RootA, HostAttachReason.Command, false, HostAttachDecision.Ask)]
    [InlineData(true, "pipe-a", RootB, HostAttachReason.Command, false, HostAttachDecision.Connect)]
    // Waiting for an editor: same folder (a reload) or none yet connects; another folder asks unless declined.
    [InlineData(false, null, RootB, HostAttachReason.Startup, false, HostAttachDecision.Connect)]
    [InlineData(false, null, null, HostAttachReason.Startup, false, HostAttachDecision.Connect)]
    [InlineData(false, null, RootA, HostAttachReason.Startup, false, HostAttachDecision.Ask)]
    [InlineData(false, null, RootA, HostAttachReason.Reconnect, false, HostAttachDecision.Ask)]
    [InlineData(false, null, RootA, HostAttachReason.Startup, true, HostAttachDecision.Ignore)]
    [InlineData(false, null, RootA, HostAttachReason.Reconnect, true, HostAttachDecision.Ignore)]
    [InlineData(false, null, RootA, HostAttachReason.Command, true, HostAttachDecision.Ask)]
    public void Decide(bool connected, string? connectedPipe, string? currentRoot, HostAttachReason reason, bool declined, HostAttachDecision expected)
    {
        string? currentKey = WorkspaceInfoPayload.ComputeWorkspaceKey(currentRoot);
        Assert.Equal(expected, HostAttachPolicy.Decide(connected, connectedPipe, currentKey, B(reason), declined));
    }

    // After a lost connection nothing reconnects without a yes, not even the same folder; a window without a folder (a
    // closed folder, before the next one opens) is not asked about unless a command there asks.
    [Theory]
    [InlineData(RootB, HostAttachReason.Startup, false, HostAttachDecision.Ask)]
    [InlineData(RootB, HostAttachReason.Reconnect, false, HostAttachDecision.Ask)]
    [InlineData(RootA, HostAttachReason.Startup, false, HostAttachDecision.Ask)]
    [InlineData(RootB, HostAttachReason.Startup, true, HostAttachDecision.Ignore)]
    [InlineData(RootB, HostAttachReason.Command, true, HostAttachDecision.Ask)]
    [InlineData(null, HostAttachReason.Startup, false, HostAttachDecision.Ignore)]
    [InlineData(null, HostAttachReason.Reconnect, false, HostAttachDecision.Ignore)]
    [InlineData(null, HostAttachReason.Command, false, HostAttachDecision.Ask)]
    public void Decide_AfterALostConnection_AlwaysAsks(string? candidateRoot, HostAttachReason reason, bool declined, HostAttachDecision expected)
    {
        var candidate = new HostCandidate("pipe-b", candidateRoot, null, reason);
        string currentKey = WorkspaceInfoPayload.ComputeWorkspaceKey(RootB)!;
        Assert.Equal(expected, HostAttachPolicy.Decide(false, null, currentKey, candidate, declined, connectionLost: true));
    }

    [Fact]
    public void Decide_AWindowWithoutAFolder_IsAnotherWorkspace()
    {
        var noFolder = new HostCandidate("pipe-b", null, null, HostAttachReason.Startup);
        Assert.Equal(HostAttachDecision.Ask, HostAttachPolicy.Decide(false, null, KeyA, noFolder, declined: false));
    }

    [Fact]
    public void Question_NamesBothFolders_AndWarnsOnlyWhenATaskRuns()
    {
        string idle = HostAttachPolicy.Question(B(HostAttachReason.Startup), "FolderA", isConnected: false, taskRunning: false);
        string busy = HostAttachPolicy.Question(B(HostAttachReason.Command), "FolderA", isConnected: true, taskRunning: true);

        Assert.Contains("'FolderB'", idle);
        Assert.Contains("'FolderA'", idle);
        Assert.DoesNotContain("stopped", idle);
        Assert.Contains("still connected", busy);
        Assert.Contains("running task will be stopped", busy);
    }

    [Fact]
    public async Task Connect_StopsTheRunningTask_ThenSwitches()
    {
        var target = new FakeSwitchTarget { WorkspaceKey = KeyA, WorkspaceName = "FolderA" };
        var dialog = new ScriptedChoice(0);
        var order = new List<string>();
        bool running = true;
        var coordinator = Create(target, dialog, () => running, () => { order.Add("stop"); running = false; });
        target.OnSwitch = _ => order.Add("switch");

        await coordinator.HandleAsync(B(HostAttachReason.Startup));

        Assert.Equal(1, dialog.Calls);
        Assert.Contains("will be stopped", dialog.LastMessage);
        Assert.Equal(new[] { "stop", "switch" }, order);
        Assert.Equal("pipe-b", Assert.Single(target.Switches));
    }

    [Fact]
    public async Task NotNow_KeepsTheBrainAsItIs_UntilACommandAsksAgain()
    {
        var target = new FakeSwitchTarget { WorkspaceKey = KeyA, WorkspaceName = "FolderA" };
        var dialog = new ScriptedChoice(1);
        var coordinator = Create(target, dialog);

        await coordinator.HandleAsync(B(HostAttachReason.Startup));
        await coordinator.HandleAsync(B(HostAttachReason.Reconnect));
        Assert.Equal(1, dialog.Calls);
        Assert.Empty(target.Switches);

        dialog.Answer = 0;
        await coordinator.HandleAsync(B(HostAttachReason.Command));
        Assert.Equal(2, dialog.Calls);
        Assert.Equal("pipe-b", Assert.Single(target.Switches));
    }

    [Fact]
    public async Task SameFolder_ConnectsWithoutAsking_AndNeverStopsATask()
    {
        var target = new FakeSwitchTarget { WorkspaceKey = WorkspaceInfoPayload.ComputeWorkspaceKey(RootB) };
        var dialog = new ScriptedChoice(1);
        bool stopped = false;
        var coordinator = Create(target, dialog, () => true, () => stopped = true);

        await coordinator.HandleAsync(B(HostAttachReason.Startup));

        Assert.Equal(0, dialog.Calls);
        Assert.False(stopped);
        Assert.Single(target.Switches);
    }

    [Fact]
    public async Task CommandFromTheConnectedWindow_OnlyBringsTheBrainForward()
    {
        var target = new FakeSwitchTarget { IsConnected = true, ConnectedPipeName = "pipe-b", WorkspaceKey = KeyA };
        var docking = new DummyHostDockingService();
        var coordinator = Create(target, new ScriptedChoice(0), docking: docking);

        await coordinator.HandleAsync(B(HostAttachReason.Command));

        Assert.True(docking.FocusRequested);
        Assert.Empty(target.Switches);
    }

    [Fact]
    public async Task RefusedReconnect_IsAskedAbout()
    {
        var target = new FakeSwitchTarget { WorkspaceKey = KeyA };
        var dialog = new ScriptedChoice(0);
        _ = Create(target, dialog);

        target.RaiseSwitchRequested(B(HostAttachReason.Reconnect));

        await target.Switched.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(1, dialog.Calls);
    }

    [Fact]
    public async Task ALostConnection_IsShownWithOk_AndTheReconnectQuestionWaitsForIt()
    {
        var target = new FakeSwitchTarget { WorkspaceKey = WorkspaceInfoPayload.ComputeWorkspaceKey(RootB), WorkspaceName = "FolderB", IsConnectionLost = true };
        var ok = new TaskCompletionSource<int>();
        var dialog = new ScriptedChoice(0) { OkAnswer = ok.Task };
        var coordinator = Create(target, dialog);

        target.RaiseConnectionLost();
        var request = coordinator.HandleAsync(B(HostAttachReason.Startup));

        await dialog.Asked.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(HostAttachPolicy.ConnectionLostTitle, dialog.Titles[0]);
        Assert.Contains("'FolderB'", dialog.Messages[0]);
        Assert.False(request.IsCompleted); // the question waits for OK

        ok.SetResult(0);
        await request;
        Assert.Equal(new[] { HostAttachPolicy.ConnectionLostTitle, HostAttachPolicy.ReconnectTitle }, dialog.Titles);
        Assert.Contains("Reconnect Contrepoint", dialog.Messages[1]);
        Assert.Equal("pipe-b", Assert.Single(target.Switches));
    }

    [Fact]
    public async Task ARequestWhileAQuestionIsOpen_IsAskedAboutNext()
    {
        var target = new FakeSwitchTarget { WorkspaceKey = KeyA, WorkspaceName = "FolderA", IsConnectionLost = true };
        var first = new TaskCompletionSource<int>();
        var dialog = new ScriptedChoice(0) { NextAnswer = first.Task };
        var coordinator = Create(target, dialog);

        var asking = coordinator.HandleAsync(B(HostAttachReason.Startup));
        await dialog.Asked.WaitAsync(TimeSpan.FromSeconds(30));
        await coordinator.HandleAsync(new HostCandidate("pipe-c", @"C:\Dev\FolderC", "FolderC", HostAttachReason.Startup));

        first.SetResult(1); // Not now for FolderB
        await asking;
        Assert.Equal(2, dialog.Titles.Count);
        Assert.Contains("'FolderC'", dialog.Messages[1]);
        Assert.Equal("pipe-c", Assert.Single(target.Switches));
    }

    [Fact]
    public async Task ControlPipeRequest_ReachesTheCoordinator()
    {
        var target = new FakeSwitchTarget { WorkspaceKey = KeyA, WorkspaceName = "FolderA" };
        Action<BrainAttachRequest>? attach = null;
        Func<BrainControlStatus>? status = null;
        var coordinator = Create(target, new ScriptedChoice(0), serverFactory: (_, s, a) => { status = s; attach = a; return new NoServer(); });
        coordinator.Start("unused.control");

        Assert.False(status!().Connected);
        attach!(new BrainAttachRequest("pipe-b", RootB, "FolderB", BrainControlProtocol.ReasonCommand));

        await target.Switched.WaitAsync(TimeSpan.FromSeconds(30));
    }

    // The folder the user chose in the editor when the app asked (Open repository root): connects at once, also after the
    // connection it dropped to open it and after a "Not now"; never takes the Brain from another connected window.
    [Theory]
    [InlineData(false, null, false, false, HostAttachDecision.Connect)]
    [InlineData(false, null, true, false, HostAttachDecision.Connect)]
    [InlineData(false, null, false, true, HostAttachDecision.Connect)]
    [InlineData(true, "pipe-a", false, false, HostAttachDecision.Ignore)]
    [InlineData(true, "pipe-b", false, false, HostAttachDecision.Ignore)]
    public void Decide_TheFolderTheUserChoseInTheEditor_ConnectsWithoutAsking(bool connected, string? connectedPipe, bool lost, bool declined, HostAttachDecision expected)
    {
        Assert.Equal(expected, HostAttachPolicy.Decide(connected, connectedPipe, KeyA, B(HostAttachReason.FolderOpened), declined, lost));
    }

    [Fact]
    public async Task TheFolderTheUserChoseInTheEditor_ReconnectsWithoutASecondQuestion_AndStopsTheOldFoldersTask()
    {
        var target = new FakeSwitchTarget { WorkspaceKey = KeyA, WorkspaceName = "FolderA", IsConnectionLost = true };
        var dialog = new ScriptedChoice(1);
        bool running = true, stopped = false;
        var coordinator = Create(target, dialog, () => running, () => { stopped = true; running = false; });

        coordinator.RequestAttach(new BrainAttachRequest("pipe-b", RootB, "FolderB", HostAttachPolicy.FolderOpenedReason));

        await target.Switched.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(0, dialog.Calls);
        Assert.True(stopped);
        Assert.Equal("pipe-b", Assert.Single(target.Switches));
    }

    [Fact]
    public async Task PeripheralSync_RefusesAnotherWorkspaceOnReconnect_AndConnectsAfterTheSwitch()
    {
        string pipe = TestPipeNames.New();
        var peripheral = new HandsBridgeClient(pipe);
        await using var sync = new PeripheralSyncCoordinator(peripheral, new NoWorkflowEngine(), new ImmediateUiDispatcher()) { SwitchTimeoutMs = 30_000 };
        var requests = new List<HostCandidate>();
        sync.WorkspaceSwitchRequested += requests.Add;

        // First editor: FolderA is linked (the Brain had no workspace yet).
        var handsA = await ListenAsync(pipe, RootA);
        await sync.StartAsync(timeoutMs: 30_000);
        Assert.True(sync.IsConnected);
        Assert.Equal(KeyA, sync.WorkspaceKey);
        await peripheral.SwitchPipeAsync(pipe); // the editor goes away
        await handsA.WaitAsync(TimeSpan.FromSeconds(30));

        // The same pipe now serves FolderB: refused and reported, the Brain stays on FolderA.
        await ListenAsync(pipe, RootB);
        await sync.StartAsync(timeoutMs: 30_000);
        Assert.False(sync.IsConnected);
        Assert.Equal(KeyA, sync.WorkspaceKey);
        var request = Assert.Single(requests);
        Assert.Equal(RootB, request.WorkspaceRoot);
        Assert.Equal(HostAttachReason.Reconnect, request.Reason);

        // Confirmed: the switch links FolderB.
        await ListenAsync(pipe, RootB);
        await sync.SwitchHostAsync(request with { Reason = HostAttachReason.Startup });
        Assert.True(sync.IsConnected);
        Assert.Equal(WorkspaceInfoPayload.ComputeWorkspaceKey(RootB), sync.WorkspaceKey);
        Assert.Equal(pipe, sync.ConnectedPipeName);
    }

    /// <summary>Up to a refused FolderB window, asked about once: the Brain stays on FolderA.</summary>
    private static async Task<(HandsBridgeClient Peripheral, PeripheralSyncCoordinator Sync, List<HostCandidate> Requests, string Pipe)> RefusedFolderBAsync()
    {
        string pipe = TestPipeNames.New();
        var peripheral = new HandsBridgeClient(pipe);
        var sync = new PeripheralSyncCoordinator(peripheral, new NoWorkflowEngine(), new ImmediateUiDispatcher()) { SwitchTimeoutMs = 30_000 };
        var requests = new List<HostCandidate>();
        sync.WorkspaceSwitchRequested += c => { lock (requests) requests.Add(c); };

        var handsA = await ListenAsync(pipe, RootA);
        await sync.StartAsync(timeoutMs: 30_000);
        await peripheral.SwitchPipeAsync(pipe); // the editor goes away
        await handsA.WaitAsync(TimeSpan.FromSeconds(30));
        await ListenAsync(pipe, RootB);
        await sync.StartAsync(timeoutMs: 30_000);
        lock (requests) Assert.Single(requests);
        return (peripheral, sync, requests, pipe);
    }

    // A confirmed window whose folder request failed was linked unchecked: it could have been another window.
    [Fact]
    public async Task PeripheralSync_AConfirmedWindowThatCannotSayItsFolder_IsLinkedOnlyOnceItSaysTheConfirmedOne_WithoutAskingAgain()
    {
        var (_, sync, requests, pipe) = await RefusedFolderBAsync();
        await using var _ = sync;
        HostCandidate request;
        lock (requests) request = requests[0];

        await ListenAsync(pipe, RootB, failWorkspaceInfo: true);
        await sync.SwitchHostAsync(request with { Reason = HostAttachReason.Startup });
        Assert.False(sync.IsConnected);
        lock (requests) Assert.Single(requests); // not asked again

        // The window answers now (the reconnect loop's next try, or this one): linked on the same yes.
        await ListenAsync(pipe, RootB);
        await sync.StartAsync(timeoutMs: 30_000);
        Assert.True(sync.IsConnected);
        Assert.Equal(WorkspaceInfoPayload.ComputeWorkspaceKey(RootB), sync.WorkspaceKey);
        lock (requests) Assert.Single(requests);
    }

    [Fact]
    public async Task PeripheralSync_AConfirmedWindowThatCannotSayItsFolder_ThenAnotherFolder_IsAskedAbout()
    {
        var (_, sync, requests, pipe) = await RefusedFolderBAsync();
        await using var _ = sync;
        HostCandidate request;
        lock (requests) request = requests[0];

        await ListenAsync(pipe, RootB, failWorkspaceInfo: true);
        await sync.SwitchHostAsync(request with { Reason = HostAttachReason.Startup });

        // Another folder answers on the pipe: not the confirmed one, so not linked, and the user is asked.
        await ListenAsync(pipe, RootA);
        await sync.StartAsync(timeoutMs: 30_000);
        Assert.False(sync.IsConnected);
        lock (requests)
        {
            Assert.Equal(2, requests.Count);
            Assert.Equal(RootA, requests[1].WorkspaceRoot);
        }
    }

    // Closing the folder in VS Code dropped the Brain's editor and the folder-less window was offered at once.
    [Fact]
    public async Task PeripheralSync_ALostEditor_IsReported_AndNoWindowIsLinkedWithoutAYes()
    {
        string pipe = TestPipeNames.New();
        var peripheral = new HandsBridgeClient(pipe);
        await using var sync = new PeripheralSyncCoordinator(peripheral, new NoWorkflowEngine(), new ImmediateUiDispatcher()) { SwitchTimeoutMs = 30_000 };
        var requests = new List<HostCandidate>();
        int lost = 0;
        sync.WorkspaceSwitchRequested += c => { lock (requests) requests.Add(c); };
        var connectionLost = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        sync.ConnectionLost += () =>
        {
            Interlocked.Increment(ref lost);
            connectionLost.TrySetResult();
        };

        var closeA = new TaskCompletionSource();
        var handsA = await ListenAsync(pipe, RootA, closeA.Task);
        await sync.StartAsync(timeoutMs: 30_000);
        Assert.True(sync.IsConnected);

        // The editor goes away on its own: lost, reported once; tasks wait.
        closeA.SetResult();
        await handsA.WaitAsync(TimeSpan.FromSeconds(30));
        await connectionLost.Task.WaitAsync(TimeSpan.FromSeconds(30)); // raised after IsConnectionLost is set
        Assert.True(sync.IsConnectionLost);
        Assert.Equal(1, lost);
        Assert.Equal(KeyA, sync.WorkspaceKey);

        // The window comes back without a folder: not linked, nobody asked.
        await ListenAsync(pipe, null);
        await sync.StartAsync(timeoutMs: 30_000);
        Assert.False(sync.IsConnected);
        lock (requests) Assert.Empty(requests);

        // The same folder comes back: still not linked, the user is asked.
        await ListenAsync(pipe, RootA);
        await sync.StartAsync(timeoutMs: 30_000);
        Assert.False(sync.IsConnected);
        HostCandidate request;
        lock (requests) request = Assert.Single(requests);
        Assert.Equal(RootA, request.WorkspaceRoot);

        // Confirmed for FolderA, but the pipe now serves FolderB: refused and asked about instead.
        await ListenAsync(pipe, RootB);
        await sync.SwitchHostAsync(request);
        Assert.False(sync.IsConnected);
        lock (requests) Assert.Equal(RootB, requests[^1].WorkspaceRoot);

        // Confirmed for the window that is there: linked, no longer lost.
        await ListenAsync(pipe, RootB);
        await sync.SwitchHostAsync(requests[^1]);
        Assert.True(sync.IsConnected);
        Assert.False(sync.IsConnectionLost);
        Assert.Equal(1, lost); // a switch is no lost connection
    }

    // Open repository root: the editor drops to open the folder and comes back on a new session; no "Connection lost".
    [Fact]
    public async Task PeripheralSync_AnEditorAskedToOpenAFolder_DropsWithoutALostConnection_AndIsLinkedOnIt()
    {
        string pipe = TestPipeNames.New();
        string pipeB = TestPipeNames.New();
        var peripheral = new HandsBridgeClient(pipe);
        await using var sync = new PeripheralSyncCoordinator(peripheral, new NoWorkflowEngine(), new ImmediateUiDispatcher()) { SwitchTimeoutMs = 30_000 };
        int lost = 0;
        sync.ConnectionLost += () => Interlocked.Increment(ref lost);

        var closeA = new TaskCompletionSource();
        var handsA = await ListenAsync(pipe, RootA, closeA.Task);
        await sync.StartAsync(timeoutMs: 30_000);
        Assert.True(sync.IsConnected);

        sync.ExpectReopen(pipe, TimeSpan.FromMinutes(2));
        closeA.SetResult();
        await handsA.WaitAsync(TimeSpan.FromSeconds(30));
        await WaitUntilAsync(() => !sync.IsConnected);
        Assert.False(sync.IsConnectionLost);

        await ListenAsync(pipeB, RootB);
        await sync.SwitchHostAsync(new HostCandidate(pipeB, RootB, "FolderB", HostAttachReason.FolderOpened));
        Assert.True(sync.IsConnected);
        Assert.False(sync.IsConnectionLost);
        Assert.Equal(0, lost);
    }

    [Fact]
    public async Task PeripheralSync_AnEditorAskedToOpenAFolder_ThatDoesNotComeBackInTime_IsLost()
    {
        string pipe = TestPipeNames.New();
        var peripheral = new HandsBridgeClient(pipe);
        await using var sync = new PeripheralSyncCoordinator(peripheral, new NoWorkflowEngine(), new ImmediateUiDispatcher()) { SwitchTimeoutMs = 30_000 };
        var connectionLost = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        sync.ConnectionLost += () => connectionLost.TrySetResult();

        var closeA = new TaskCompletionSource();
        var handsA = await ListenAsync(pipe, RootA, closeA.Task);
        await sync.StartAsync(timeoutMs: 30_000);
        Assert.True(sync.IsConnected);

        var until = DateTime.UtcNow + TimeSpan.FromSeconds(1);
        sync.ExpectReopen(pipe, TimeSpan.FromSeconds(1));
        closeA.SetResult();
        await handsA.WaitAsync(TimeSpan.FromSeconds(30));
        await WaitUntilAsync(() => !sync.IsConnected);
        bool lostAtOnce = sync.IsConnectionLost;
        if (DateTime.UtcNow < until) Assert.False(lostAtOnce); // on a slow machine the second may be over already

        await connectionLost.Task.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.True(sync.IsConnectionLost);
    }

    // Closing the folder or the window (editor/leaving, then window/hostDetaching): no lost connection; the same folder
    // connects again without a question, another folder asks the usual question, and runs wait meanwhile.
    [Fact]
    public async Task PeripheralSync_AnEditorThatLeaves_IsNotLost_TheSameFolderReconnectsSilently_AndAnotherOneIsAsked()
    {
        string pipe = TestPipeNames.New();
        var peripheral = new HandsBridgeClient(pipe);
        await using var sync = new PeripheralSyncCoordinator(peripheral, new NoWorkflowEngine(), new ImmediateUiDispatcher()) { SwitchTimeoutMs = 30_000 };
        int lost = 0;
        sync.ConnectionLost += () => Interlocked.Increment(ref lost);
        var dialog = new ScriptedChoice(0);
        await using var coordinator = new HostAttachCoordinator(sync, dialog, new ImmediateUiDispatcher(), () => false, () => { });

        var closeA = new TaskCompletionSource();
        var handsA = await ListenAsync(pipe, RootA, closeA.Task, detachOnClose: true);
        await sync.StartAsync(timeoutMs: 30_000);
        Assert.True(sync.IsConnected);

        // The folder closes: the editor says it leaves, then drops. Not lost; runs wait for an editor.
        closeA.SetResult();
        await handsA.WaitAsync(TimeSpan.FromSeconds(30));
        await WaitUntilAsync(() => !sync.IsConnected && sync.HasEditorLeft);
        Assert.False(sync.IsConnectionLost);
        Assert.Equal(PeripheralSyncCoordinator.EditorLeftStatus, sync.ConnectionStatus);
        Assert.Equal(KeyA, sync.WorkspaceKey);

        // The same folder opens again (a new session's pipe): connected without a question.
        string pipeA2 = TestPipeNames.New();
        var closeA2 = new TaskCompletionSource();
        var handsA2 = await ListenAsync(pipeA2, RootA, closeA2.Task, detachOnClose: true);
        await coordinator.HandleAsync(new HostCandidate(pipeA2, RootA, "FolderA", HostAttachReason.Startup));
        Assert.True(sync.IsConnected);
        Assert.False(sync.HasEditorLeft);
        Assert.Empty(dialog.Titles);

        // It leaves again, and another folder opens: the usual question, then the switch.
        closeA2.SetResult();
        await handsA2.WaitAsync(TimeSpan.FromSeconds(30));
        await WaitUntilAsync(() => !sync.IsConnected && sync.HasEditorLeft);
        string pipeB = TestPipeNames.New();
        await ListenAsync(pipeB, RootB);
        await coordinator.HandleAsync(new HostCandidate(pipeB, RootB, "FolderB", HostAttachReason.Startup));
        Assert.Equal(new[] { HostAttachPolicy.QuestionTitle }, dialog.Titles);
        Assert.True(sync.IsConnected);
        Assert.Equal(WorkspaceInfoPayload.ComputeWorkspaceKey(RootB), sync.WorkspaceKey);
        Assert.Equal(0, lost);
    }

    // A window that links and leaves again before the switch to it returns (VS Code adding a first folder restarts its
    // extensions right after they connected) left on purpose: no lost connection.
    [Fact]
    public async Task PeripheralSync_ASwitchToAnEditorThatLeavesRightAway_IsNotLost()
    {
        string pipe = TestPipeNames.New();
        var peripheral = new HandsBridgeClient(pipe);
        await using var sync = new PeripheralSyncCoordinator(peripheral, new NoWorkflowEngine(), new ImmediateUiDispatcher()) { SwitchTimeoutMs = 30_000 };
        int lost = 0;
        sync.ConnectionLost += () => Interlocked.Increment(ref lost);

        await ListenAsync(pipe, RootB, leaveOnce: () => sync.IsConnected);
        await sync.SwitchHostAsync(new HostCandidate(pipe, RootB, "FolderB", HostAttachReason.Startup));
        await WaitUntilAsync(() => !sync.IsConnected);
        Assert.Equal((false, true, 0, PeripheralSyncCoordinator.EditorLeftStatus), (sync.IsConnectionLost, sync.HasEditorLeft, lost, sync.ConnectionStatus));
    }

    // A question answered after its window went (the folder closed while it was open) never dials the dead pipe.
    [Fact]
    public async Task AQuestionForAWindowThatIsGone_ConnectsToTheNewerWindowOfThatFolder_OrToNothing()
    {
        var gone = new HashSet<string>();
        var target = new FakeSwitchTarget { WorkspaceKey = KeyA, WorkspaceName = "FolderA" };
        var first = new TaskCompletionSource<int>();
        var dialog = new ScriptedChoice(0) { NextAnswer = first.Task };
        var coordinator = Create(target, dialog);
        coordinator.IsWindowGone = pipe => { lock (gone) return gone.Contains(pipe); };

        // Asked about FolderB on pipe-b; the window closes and comes back on pipe-b2 while the question is open.
        var asking = coordinator.HandleAsync(B(HostAttachReason.Startup));
        await dialog.Asked.WaitAsync(TimeSpan.FromSeconds(30));
        lock (gone) gone.Add("pipe-b");
        await coordinator.HandleAsync(B(HostAttachReason.Startup, "pipe-b2"));
        first.SetResult(0);
        await asking;
        Assert.Equal("pipe-b2", Assert.Single(target.Switches));
        Assert.Single(dialog.Titles); // the newer window is the one the user said yes to: not asked again

        // Gone with nothing newer: nothing is dialled, and nothing is remembered as declined.
        var second = new TaskCompletionSource<int>();
        dialog.NextAnswer = second.Task;
        asking = coordinator.HandleAsync(B(HostAttachReason.Startup, "pipe-b3"));
        await WaitUntilAsync(() => dialog.Titles.Count == 2);
        lock (gone) gone.Add("pipe-b3");
        second.SetResult(0);
        await asking;
        Assert.Single(target.Switches);

        // A request whose window is gone before it is handled is dropped (here one that waited behind a question).
        var third = new TaskCompletionSource<int>();
        dialog.NextAnswer = third.Task;
        asking = coordinator.HandleAsync(new HostCandidate("pipe-c", @"C:\Dev\FolderC", "FolderC", HostAttachReason.Startup));
        await WaitUntilAsync(() => dialog.Titles.Count == 3);
        await coordinator.HandleAsync(B(HostAttachReason.Startup, "pipe-b4"));
        lock (gone) gone.Add("pipe-b4");
        third.SetResult(1); // Not now for FolderC
        await asking;
        Assert.Equal(3, dialog.Titles.Count);
        Assert.Single(target.Switches);
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline) throw new TimeoutException("The condition did not become true.");
            await Task.Delay(20);
        }
    }

    // A workspace request that failed once linked the editor unchecked, even after a lost connection.
    [Fact]
    public async Task PeripheralSync_AfterALostConnection_AnEditorThatCannotSayItsFolder_IsNotLinked()
    {
        string pipe = TestPipeNames.New();
        var peripheral = new HandsBridgeClient(pipe);
        await using var sync = new PeripheralSyncCoordinator(peripheral, new NoWorkflowEngine(), new ImmediateUiDispatcher()) { SwitchTimeoutMs = 30_000 };
        var requests = new List<HostCandidate>();
        sync.WorkspaceSwitchRequested += c => { lock (requests) requests.Add(c); };
        var connectionLost = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        sync.ConnectionLost += () => connectionLost.TrySetResult();

        var closeA = new TaskCompletionSource();
        var handsA = await ListenAsync(pipe, RootA, closeA.Task);
        await sync.StartAsync(timeoutMs: 30_000);
        Assert.True(sync.IsConnected);
        closeA.SetResult();
        await handsA.WaitAsync(TimeSpan.FromSeconds(30));
        await connectionLost.Task.WaitAsync(TimeSpan.FromSeconds(30));

        // The window is back but its workspace request fails: not linked, and the user is not asked about it.
        await ListenAsync(pipe, RootA, failWorkspaceInfo: true);
        await sync.StartAsync(timeoutMs: 30_000);
        Assert.False(sync.IsConnected);
        Assert.True(sync.IsConnectionLost);
        Assert.Equal(KeyA, sync.WorkspaceKey);
        lock (requests) Assert.Empty(requests);
    }

    private static HostAttachCoordinator Create(
        FakeSwitchTarget target,
        ScriptedChoice dialog,
        Func<bool>? isRunning = null,
        Action? stop = null,
        IHostDockingService? docking = null,
        Func<string, Func<BrainControlStatus>, Action<BrainAttachRequest>, IAsyncDisposable>? serverFactory = null) =>
        new(target, dialog, new ImmediateUiDispatcher(), isRunning ?? (() => false), stop ?? (() => { }), docking, null, serverFactory);

    /// <summary>
    /// A one-client Hands with a workspace at <paramref name="root"/> (none when null); ends when the client leaves, or
    /// closes the pipe itself when <paramref name="close"/> completes (the editor going away).
    /// </summary>
    /// <summary>
    /// Starts a fake editor on the pipe and returns once it listens (its serving task). Started in the background and
    /// used at once, the next step could find nobody there: the previous fake editor may still hold the pipe's one
    /// instance, which made the test fail on slower machines.
    /// </summary>
    /// <param name="failWorkspaceInfo">The editor answers its workspace request with an error (it could not say its folder).</param>
    /// <param name="detachOnClose">The editor says it is leaving (window/hostDetaching) before it closes the pipe.</param>
    /// <param name="leaveOnce">
    /// After its answer to the handshake's last request (workspace/getActiveFile), and once this holds (the app has
    /// linked it), the editor says it is leaving and closes the pipe.
    /// </param>
    private static async Task<Task> ListenAsync(string pipeName, string? root, Task? close = null, bool failWorkspaceInfo = false, bool detachOnClose = false,
        Func<bool>? leaveOnce = null)
    {
        var listening = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var serving = ServeAsync(pipeName, root, close, listening, failWorkspaceInfo, detachOnClose, leaveOnce);
        await Task.WhenAny(listening.Task, serving);
        if (serving.IsFaulted) await serving;
        return serving;
    }

    private static Task ServeAsync(string pipeName, string? root, Task? close, TaskCompletionSource listening, bool failWorkspaceInfo, bool detachOnClose,
        Func<bool>? leaveOnce) => Task.Run(async () =>
    {
        // The previous fake editor may still be closing the pipe's one instance: retry until it is free.
        NamedPipeServerStream? created = null;
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (created == null)
        {
            try
            {
                created = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
            }
            catch (IOException) when (DateTime.UtcNow < deadline)
            {
                await Task.Delay(20);
            }
        }

        await using var server = created;
        listening.TrySetResult();
        await server.WaitForConnectionAsync();
        try
        {
            // Inside the try: disposing the writer flushes the pipe, which throws once the client has left.
            using var reader = new StreamReader(server, new UTF8Encoding(false));
            await using var writer = new StreamWriter(server, new UTF8Encoding(false)) { AutoFlush = true };
            while (true)
            {
                var read = reader.ReadLineAsync();
                if (close != null && await Task.WhenAny(read, close) == close)
                {
                    // Closed, not disconnected (the server stream's dispose): the client still reads this line.
                    if (detachOnClose) await writer.WriteLineAsync("{\"jsonrpc\":\"2.0\",\"method\":\"window/hostDetaching\",\"params\":{}}");
                    return;
                }
                if (await read is not { } line) return;
                using var request = JsonDocument.Parse(line);
                string id = request.RootElement.GetProperty("id").GetString()!;
                string method = request.RootElement.GetProperty("method").GetString()!;
                string answer = method == "workspace/getWorkspaceInfo" && !failWorkspaceInfo
                    ? "{\"jsonrpc\":\"2.0\",\"id\":\"" + id + "\",\"result\":" +
                      JsonSerializer.Serialize(root == null
                          ? (object)new { hasWorkspace = false }
                          : new { hasWorkspace = true, rootPath = root, workspaceName = Path.GetFileName(root) }) + "}"
                    : "{\"jsonrpc\":\"2.0\",\"id\":\"" + id + "\",\"error\":{\"code\":-32601,\"message\":\"Method not found: " + method + "\"}}";
                await writer.WriteLineAsync(answer);
                if (leaveOnce != null && method == "workspace/getActiveFile")
                {
                    await WaitUntilAsync(leaveOnce);
                    await writer.WriteLineAsync("{\"jsonrpc\":\"2.0\",\"method\":\"window/hostDetaching\",\"params\":{}}");
                    return;
                }
            }
        }
        catch (IOException)
        {
            // The client left while an answer was being written, or before the writer's closing flush.
        }
    });

    private sealed class FakeSwitchTarget : IHostSwitchTarget
    {
        public bool IsConnected { get; set; }
        public string? ConnectedPipeName { get; set; }
        public string? WorkspaceKey { get; set; }
        public string? WorkspaceName { get; set; }
        public bool IsConnectionLost { get; set; }
        public List<string> Switches { get; } = new();
        private readonly TaskCompletionSource _switched = new(TaskCreationOptions.RunContinuationsAsynchronously);
        /// <summary>Completes once the first switch is recorded.</summary>
        public Task Switched => _switched.Task;
        public Action<string>? OnSwitch { get; set; }
        public event Action<HostCandidate>? WorkspaceSwitchRequested;
        public event Action? ConnectionLost;

        public void RaiseSwitchRequested(HostCandidate candidate) => WorkspaceSwitchRequested?.Invoke(candidate);
        public void RaiseConnectionLost() => ConnectionLost?.Invoke();

        public Task SwitchHostAsync(HostCandidate confirmed, CancellationToken ct = default)
        {
            OnSwitch?.Invoke(confirmed.PipeName);
            lock (Switches) Switches.Add(confirmed.PipeName);
            _switched.TrySetResult();
            return Task.CompletedTask;
        }
    }

    /// <summary>Answers questions with <see cref="Answer"/> (or a one-off <see cref="NextAnswer"/>) and OK with <see cref="OkAnswer"/>.</summary>
    private sealed class ScriptedChoice(int answer) : IUserConfirmationService
    {
        public int Answer { get; set; } = answer;
        public Task<int>? NextAnswer { get; set; }
        public Task<int> OkAnswer { get; set; } = Task.FromResult(0);
        public int Calls { get; private set; }
        public string LastMessage { get; private set; } = string.Empty;
        public List<string> Titles { get; } = new();
        public List<string> Messages { get; } = new();
        private readonly TaskCompletionSource _asked = new(TaskCreationOptions.RunContinuationsAsynchronously);
        /// <summary>Completes once the first dialog (a question or an OK) is shown.</summary>
        public Task Asked => _asked.Task;

        public Task<bool> ConfirmAsync(string title, string message, CancellationToken ct = default) =>
            throw new InvalidOperationException("Only the choice dialog is expected.");

        public Task<int> ChooseAsync(string title, string message, IReadOnlyList<string> choices, CancellationToken ct = default)
        {
            lock (Titles)
            {
                Titles.Add(title);
                Messages.Add(message);
            }
            _asked.TrySetResult();
            if (choices.SequenceEqual(new[] { HostAttachPolicy.OkChoice })) return OkAnswer;

            Calls++;
            LastMessage = message;
            Assert.Equal(new[] { HostAttachPolicy.ConnectChoice, HostAttachPolicy.NotNowChoice }, choices);
            if (NextAnswer is { } next)
            {
                NextAnswer = null;
                return next;
            }
            return Task.FromResult(Answer);
        }
    }

    private sealed class NoServer : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class NoWorkflowEngine : IMutationWorkflowEngine
    {
        public MutationItemState? CurrentlyArmedItem => null;
        public IReadOnlyList<MutationItemState> Items => Array.Empty<MutationItemState>();
        public event Action<MutationItemState>? ItemStateChanged { add { } remove { } }
        public event Action<MutationItemState?>? ArmedItemChanged { add { } remove { } }
        public Task<bool> ArmAsync(ScopedMutationId scopedId, CancellationToken ct = default) => Task.FromResult(true);
        public Task<bool> DirectApplyAsync(ScopedMutationId scopedId, CancellationToken ct = default) => Task.FromResult(true);
        public Task<bool> DisarmAsync(CancellationToken ct = default) => Task.FromResult(true);
        public Task<bool> DisarmAsync(string? reason, CancellationToken ct = default) => Task.FromResult(true);
        public Task MarkDoneAsync(ScopedMutationId scopedId, CancellationToken ct = default) => Task.CompletedTask;
        public Task DiscardAsync(ScopedMutationId scopedId, CancellationToken ct = default) => Task.CompletedTask;
        public Task LocateAgainAsync(CancellationToken ct = default) => Task.CompletedTask;
        public void InitializeChangeSet(IEnumerable<MutationItemState> items) { }
        public void HandleStatusEvent(MutationStatusEventPayload statusEvent) { }
        public void HandleDisarmEvent(MutationDisarmedEventPayload disarmEvent) { }
    }
}
