using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Serilog;
using WonderBuild.Core.Attributes;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.Ipc;
using WonderBuild.Core.Ipc.Contracts;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.Common;

namespace WonderBuild.Presentation.Services;

[GenViewModel]
public sealed partial class PeripheralSyncCoordinator : ViewModelBase, IPeripheralSyncCoordinator, IHostSwitchTarget
{
    private static readonly int[] ReconnectDelaysMs = [1000, 2000, 4000, 8000, 15000, 30000];

    private readonly IUiDispatcher _dispatcher;
    private int _closeRequested;
    private readonly SemaphoreSlim _connectLock = new(1, 1);
    private readonly CancellationTokenSource _disposeCts = new();
    private volatile bool _disposed;
    private int _disposeStarted;
    private volatile bool _hasConnected;
    private long _statusSequence;
    // Read and written on the main thread only.
    private long _appliedStatusSequence;
    private int _reconnectLoopRunning;

    // INVARIANT: while parked, the Brain does not reconnect on its own: the editor said it is leaving
    // (window/hostDetaching), or an editor with another workspace waits for the user. A window then asks through the
    // control pipe (HostAttachCoordinator), which calls SwitchHostAsync.
    private volatile bool _parked;

    // The window the user confirmed (SwitchHostAsync): its handshake is admitted when it still has that folder.
    private volatile HostCandidate? _confirmed;

    // A confirmed window that could not say its folder: the next handshakes (the reconnect loop's) are checked against
    // that yes until it expires, so the user is not asked again about the window they just confirmed.
    private volatile ConfirmedRetry? _confirmedRetry;
    private static readonly TimeSpan ConfirmedRetryTime = TimeSpan.FromSeconds(60);

    private sealed record ConfirmedRetry(HostCandidate Candidate, DateTime Until);

    // SwitchHostAsync is leaving the old editor: that disconnect is not a lost connection.
    private volatile bool _switching;
    private readonly IMutationWorkflowEngine _workflowEngine;
    private readonly IHostDockingService? _dockingService;
    private readonly IDiagnosticsLogSink? _logSink;
    private readonly IEditorPeripheral _peripheral;
    public IEditorPeripheral Peripheral => _peripheral;

    public event Action<MutationStatusEventPayload>? MutationStatusReceived;
    public event Action<MutationDisarmedEventPayload>? MutationDisarmed;
    public event Action? HostDisconnected;
    public event Action<HostCandidate>? WorkspaceSwitchRequested;
    public event Action? ConnectionLost;

    public string? ConnectedPipeName => IsConnected && _peripheral is HandsBridgeClient client ? client.PipeName : null;

    [GenProp]
    private bool _isConnected;

    // INVARIANT: true from an unexpected drop of a linked editor until the next link; meanwhile Task, Bug and Plan runs are
    // refused and no editor is linked without the user's yes.
    [GenProp]
    private bool _isConnectionLost;

    [GenProp]
    private string _connectionStatus = "Disconnected";

    [GenProp]
    private string _activeFilePath = string.Empty;

    [GenProp]
    private int _activeFileVersion;

    [GenProp]
    private string? _workspaceRootPath;

    [GenProp]
    private string? _workspaceKey;

    [GenProp]
    private string? _workspaceName;

    public PeripheralSyncCoordinator(
        IEditorPeripheral peripheral,
        IMutationWorkflowEngine workflowEngine,
        IUiDispatcher dispatcher,
        IHostDockingService? dockingService = null,
        IDiagnosticsLogSink? logSink = null)
    {
        _peripheral = peripheral ?? throw new ArgumentNullException(nameof(peripheral));
        _workflowEngine = workflowEngine ?? throw new ArgumentNullException(nameof(workflowEngine));
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _dockingService = dockingService;
        _logSink = logSink;

        // Symmetric event subscriptions
        _peripheral.ConnectionStatusChanged += OnConnectionStatusChanged;
        _peripheral.ActiveFileChanged += OnActiveFileChanged;
        _peripheral.MutationStatusChanged += OnMutationStatusChanged;
        _peripheral.MutationDisarmed += OnMutationDisarmed;
        _peripheral.FocusRequested += RequestFocus;
        _peripheral.CloseRequested += RequestClose;
        if (_peripheral is HandsBridgeClient bridge)
        {
            bridge.HostDetaching += OnHostDetaching;
            bridge.AdmitWorkspace = AdmitWorkspace;
        }
    }

    /// <summary>
    /// The handshake's check: an editor with the workspace the Brain is on (or any, before the Brain has one, or the
    /// one the user just confirmed) is linked; another workspace is refused and reported, so the user can confirm it.
    /// </summary>
    private bool AdmitWorkspace(WorkspaceInfoPayload? info)
    {
        string? key = info is { HasWorkspace: true } ? info.WorkspaceKey : null;
        string pipe = _peripheral is HandsBridgeClient client ? client.PipeName : BrainLaunchOptions.DefaultHandsPipeName;
        var candidate = new HostCandidate(pipe, info is { HasWorkspace: true } ? info.RootPath : null, info?.WorkspaceName, HostAttachReason.Reconnect);

        var confirmed = _confirmed;
        _confirmed = null;
        var retry = confirmed == null ? _confirmedRetry : null;
        if (retry != null)
        {
            _confirmedRetry = null;
            if (DateTime.UtcNow <= retry.Until) confirmed = retry.Candidate;
        }

        if (confirmed != null)
        {
            if (info == null)
            {
                // INVARIANT: a confirmed window is linked only once it says it has the confirmed folder: the editor on
                // the pipe may be another one. Not parked: the reconnect loop asks it again, against the same yes.
                _confirmedRetry = retry ?? new ConfirmedRetry(confirmed, DateTime.UtcNow + ConfirmedRetryTime);
                Log.Information("[PeripheralSyncCoordinator] The confirmed editor on '{Pipe}' did not say which folder it has open; not linked yet, asking again.", pipe);
                return false;
            }
            if (string.Equals(confirmed.WorkspaceKey ?? string.Empty, key ?? string.Empty, StringComparison.OrdinalIgnoreCase))
            {
                _parked = false;
                return true;
            }
            return Refuse(candidate, "the window changed since the user confirmed it");
        }

        if (info == null)
        {
            // The editor did not say which folder it has open (its answer failed). Before the Brain has a workspace there
            // is nothing to check it against; after that it is not linked unchecked, as it could be another folder or,
            // after a lost connection, need the user's yes. Not parked: the reconnect loop asks it again.
            if (!IsConnectionLost && WorkspaceKey == null)
            {
                _parked = false;
                return true;
            }
            Log.Information("[PeripheralSyncCoordinator] The editor on '{Pipe}' did not say which folder it has open; not linked, asking again.", pipe);
            return false;
        }

        if (IsConnectionLost)
        {
            if (key == null)
            {
                _parked = true;
                Log.Information("[PeripheralSyncCoordinator] A window without a folder on '{Pipe}' after the lost connection; not linked.", pipe);
                return false;
            }
            return Refuse(candidate, "the connection was lost");
        }

        string? current = WorkspaceKey;
        if (current == null || string.Equals(current, key, StringComparison.OrdinalIgnoreCase))
        {
            _parked = false;
            return true;
        }

        return Refuse(candidate, "another folder");
    }

    /// <summary>Not linked: the Brain parks and the user is asked about <paramref name="candidate"/>.</summary>
    private bool Refuse(HostCandidate candidate, string why)
    {
        _parked = true;
        Log.Information("[PeripheralSyncCoordinator] Editor with '{Workspace}' found on '{Pipe}' ({Why}); waiting for the user.",
            candidate.DisplayName, candidate.PipeName, why);
        WorkspaceSwitchRequested?.Invoke(candidate);
        return false;
    }

    private void OnHostDetaching()
    {
        _parked = true;
        _dispatcher.Invoke(() => _logSink?.AppendLog("[Peripheral] The editor window is closing or switching folders; Contrepoint stays open and waits for an editor to connect."));
    }

    public async Task SwitchHostAsync(HostCandidate confirmed, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(confirmed);
        ArgumentException.ThrowIfNullOrWhiteSpace(confirmed.PipeName);
        if (_disposed || _peripheral is not HandsBridgeClient client) return;

        // Parked while leaving the old window, so its disconnect starts no reconnect to it and is no lost connection.
        _parked = true;
        _confirmedRetry = null; // this yes replaces an earlier one
        _switching = true;
        try
        {
            await client.SwitchPipeAsync(confirmed.PipeName).ConfigureAwait(false);
        }
        finally
        {
            _switching = false;
        }
        _parked = false;
        _confirmed = confirmed;
        _hasConnected = true;
        await StartAsync(timeoutMs: 2500, ct).ConfigureAwait(false);
        // Not reached (the window closed meanwhile): the next window asks again; the reconnect loop keeps trying this one.
        _confirmed = null;
        // The old editor is gone and the new one did not link: treated as lost, so tasks are refused and the old folder
        // is not shown as connected.
        if (!client.IsConnected && !_disposed)
        {
            _dispatcher.Invoke(() => IsConnectionLost = true);
        }
    }

    public async Task StartAsync(int timeoutMs = 2500, CancellationToken ct = default)
    {
        if (_disposed || ct.IsCancellationRequested) return;

        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct, _disposeCts.Token);
        try
        {
            await _connectLock.WaitAsync(linkedCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        try
        {
            if (_disposed || linkedCts.Token.IsCancellationRequested) return;

            if (_peripheral is HandsBridgeClient client)
            {
                // Already linked (a reconnect attempt raced a switch): a second handshake would report it twice.
                if (client.IsConnected && IsConnected) return;
                await client.StartAsync(timeoutMs, linkedCts.Token);
                if (client.IsConnected)
                {
                    _hasConnected = true;
                    // A Hands that predates host/getInfo (protocol 0) names no editor: docking keeps the VS Code family.
                    var host = client.HostInfo;
                    string? hostKind = host.ProtocolVersion > 0 ? host.HostKind : null;
                    _dispatcher.Invoke(() => _dockingService?.SetHostEditor(hostKind, host.Pid, host.WorkspaceName));
                    await RefreshWorkspaceInfoAsync(linkedCts.Token);
                }
            }
        }
        catch (OperationCanceledException) when (_disposed || linkedCts.Token.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            Log.Error(ex, "[SessionSyncCoordinator] Failed to start brain session");
            _dispatcher.Invoke(() =>
            {
                IsConnected = false;
                ConnectionStatus = $"Connection Error: {ex.Message}";
            });
        }
        finally
        {
            _connectLock.Release();
        }
    }

    public async Task RefreshWorkspaceInfoAsync(CancellationToken ct = default)
    {
        if (!_peripheral.IsConnected) return;

        try
        {
            var wsInfo = await _peripheral.GetWorkspaceInfoAsync(ct);
            if (wsInfo != null && wsInfo.HasWorkspace)
            {
                _dispatcher.Invoke(() =>
                {
                    WorkspaceRootPath = wsInfo.RootPath;
                    WorkspaceKey = wsInfo.WorkspaceKey;
                    WorkspaceName = wsInfo.WorkspaceName;
                    _dockingService?.SetHostWorkspace(WorkspaceName);
                    _logSink?.AppendLog($"[Peripheral] Workspace linked: '{WorkspaceName}' ({WorkspaceKey?[..8]}...)");
                });
            }
            else if (wsInfo != null)
            {
                // The editor has no folder open: the app has none either.
                _dispatcher.Invoke(() =>
                {
                    WorkspaceRootPath = null;
                    WorkspaceKey = null;
                    WorkspaceName = null;
                });
            }
            else
            {
                // INVARIANT: a failed query says nothing about the folder: the workspace stays as it is (clearing it would
                // switch settings, sessions and the architecture to none, and let the next reconnect link any folder).
                Log.Warning("[PeripheralSyncCoordinator] The editor did not say which folder it has open; keeping workspace '{Workspace}'.",
                    WorkspaceName ?? "none");
            }
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            Log.Warning(ex, "[PeripheralSyncCoordinator] Failed to query workspace info from host.");
        }
    }

    public async ValueTask DisposeAsync()
    {
        // Disposed by more than one owner on exit: the second call must not touch the disposed token source and lock.
        if (Interlocked.Exchange(ref _disposeStarted, 1) != 0) return;
        _disposed = true;
        try { _disposeCts.Cancel(); } catch (ObjectDisposedException) { }

        _peripheral.ConnectionStatusChanged -= OnConnectionStatusChanged;
        _peripheral.ActiveFileChanged -= OnActiveFileChanged;
        _peripheral.MutationStatusChanged -= OnMutationStatusChanged;
        _peripheral.MutationDisarmed -= OnMutationDisarmed;
        _peripheral.FocusRequested -= RequestFocus;
        _peripheral.CloseRequested -= RequestClose;
        if (_peripheral is HandsBridgeClient bridge)
        {
            bridge.HostDetaching -= OnHostDetaching;
            bridge.AdmitWorkspace = null;
        }

        if (_workflowEngine.CurrentlyArmedItem != null)
        {
            try
            {
                await _workflowEngine.DisarmAsync("Coordinator disposed");
            }
            catch { }
        }

        if (_peripheral is IAsyncDisposable asyncDisposable)
        {
            await asyncDisposable.DisposeAsync();
        }

        _disposeCts.Dispose();
        _connectLock.Dispose();
    }

    private void OnConnectionStatusChanged(string statusMessage, bool isConnected)
    {
        if (isConnected)
        {
            _hasConnected = true;
        }

        // Read when the status arrives: a switch or a close may have ended by the time the dispatcher runs this.
        bool expectedDrop = _switching || _disposed || Volatile.Read(ref _closeRequested) == 1;
        long sequence = Interlocked.Increment(ref _statusSequence);

        // Posted, never waited for: the bridge reports its status from its own thread, and a busy main thread must not
        // fail the handshake (a blocking call timed out and ended it). A post can run after a later status already
        // applied on the main thread, so only the newest status applies.
        _ = _dispatcher.InvokeAsync(() => { _ = ApplyConnectionStatusAsync(statusMessage, isConnected, expectedDrop, sequence); });
    }

    private async Task ApplyConnectionStatusAsync(string statusMessage, bool isConnected, bool expectedDrop, long sequence)
    {
        if (sequence <= _appliedStatusSequence) return;
        _appliedStatusSequence = sequence;

        try
        {
            bool wasConnected = IsConnected;
            // IsConnected first: listeners of ConnectionStatus (command states, the title) read it.
            IsConnected = isConnected;
            ConnectionStatus = statusMessage;
            _logSink?.AppendLog($"[Peripheral] {statusMessage}");

            if (isConnected)
            {
                IsConnectionLost = false;
            }
            else if (wasConnected && !expectedDrop && _hasConnected && !IsConnectionLost)
            {
                IsConnectionLost = true;
                Log.Information("[PeripheralSyncCoordinator] The editor connection was lost; tasks wait and reconnecting needs the user's yes.");
                ConnectionLost?.Invoke();
            }

            if (!isConnected)
            {
                HostDisconnected?.Invoke();
                if (_workflowEngine.CurrentlyArmedItem != null)
                {
                    _logSink?.AppendLog("[Peripheral] Host disconnected. Armed state released.");
                    // This lambda is async void on the dispatcher: a throw here would end the app, and skip the reconnect.
                    try
                    {
                        await _workflowEngine.DisarmAsync("Host disconnected");
                    }
                    catch (Exception ex)
                    {
                        Log.Warning(ex, "[PeripheralSyncCoordinator] Releasing the armed item after the disconnect failed.");
                    }
                }

                if (_hasConnected && !_parked && !_disposed && _peripheral is HandsBridgeClient)
                {
                    ScheduleReconnect();
                }
            }
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "[PeripheralSyncCoordinator] Applying the connection status failed.");
        }
    }

    private void ScheduleReconnect()
    {
        if (Interlocked.CompareExchange(ref _reconnectLoopRunning, 1, 0) != 0) return;
        _ = Task.Run(RunReconnectLoopAsync);
    }

    private async Task RunReconnectLoopAsync()
    {
        int attempt = 0;

        try
        {
            Log.Information("[PeripheralSyncCoordinator] Peripheral disconnected; starting background reconnect loop.");
            while (!_disposed && !_parked && !_disposeCts.IsCancellationRequested && !_peripheral.IsConnected)
            {
                int delayMs = attempt < ReconnectDelaysMs.Length ? ReconnectDelaysMs[attempt] : ReconnectDelaysMs[^1];
                attempt++;

                try
                {
                    await Task.Delay(delayMs, _disposeCts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }

                if (_disposed || _parked || _disposeCts.IsCancellationRequested || _peripheral.IsConnected) break;

                Log.Debug("[PeripheralSyncCoordinator] Reconnect attempt #{Attempt}...", attempt);
                await StartAsync(timeoutMs: 2000, _disposeCts.Token).ConfigureAwait(false);
            }

            if (_peripheral.IsConnected)
            {
                Log.Information("[PeripheralSyncCoordinator] Reconnected to peripheral after {Attempts} attempt(s).", attempt);
            }
        }
        finally
        {
            Interlocked.Exchange(ref _reconnectLoopRunning, 0);
        }
    }

    private void OnActiveFileChanged(string filePath, int version)
    {
        _dispatcher.Invoke(() =>
        {
            ActiveFilePath = filePath;
            ActiveFileVersion = version;

            var fileName = Path.GetFileName(filePath);
            _logSink?.AppendLog($"[Peripheral] Active document changed: {fileName} (v{version})");
        });
    }

    private void OnMutationStatusChanged(MutationStatusEventPayload statusEvent)
    {
        ArgumentNullException.ThrowIfNull(statusEvent);

        _dispatcher.Invoke(() =>
        {
            _workflowEngine.HandleStatusEvent(statusEvent);
            MutationStatusReceived?.Invoke(statusEvent);

            if (statusEvent.State == MutationState.Applied)
            {
                _dockingService?.RequestFocus();
            }
        });
    }

    private void OnMutationDisarmed(MutationDisarmedEventPayload disarmEvent)
    {
        ArgumentNullException.ThrowIfNull(disarmEvent);

        _dispatcher.Invoke(() =>
        {
            _logSink?.AppendLog($"[Peripheral] Mutation '{disarmEvent.MutationId}' disarmed by editor (Reason: {disarmEvent.Reason})");
            _workflowEngine.HandleDisarmEvent(disarmEvent);
            MutationDisarmed?.Invoke(disarmEvent);
        });
    }

    private void RequestFocus() => _dockingService?.RequestFocus();

    private void RequestClose()
    {
        // Hands sends the close under its current and its legacy name (so an older Brain still closes), and both reach
        // this handler: the first one asks, a second while it is open is ignored (a second Close() on a closing WPF
        // window would throw).
        if (Interlocked.Exchange(ref _closeRequested, 1) == 1) return;
        _ = AnswerCloseRequestAsync();
    }

    /// <summary>
    /// The editor's close: the user confirms when there is work to lose, the editor hears the answer (window/closeAnswer)
    /// before the connection drops, then the Brain closes, or stays open and a later close asks again.
    /// </summary>
    private async Task AnswerCloseRequestAsync()
    {
        bool closing = true;
        try
        {
            if (_dockingService != null)
            {
                var docking = _dockingService;
                // Forward first: the question must not wait unseen behind the editor while its answer times out.
                closing = await (await _dispatcher.InvokeAsync(() =>
                {
                    docking.RequestFocus();
                    return docking.ConfirmCloseAsync();
                }).ConfigureAwait(false)).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            // Unknown whether there is work to lose: keep the app open; the editor says it stayed open.
            closing = false;
            Serilog.Log.Warning(ex, "[Peripheral] The exit question failed; keeping Contrepoint open.");
        }

        await _peripheral.AnswerCloseAsync(closing).ConfigureAwait(false);
        if (!closing)
        {
            Volatile.Write(ref _closeRequested, 0);
            _dispatcher.Invoke(() => _logSink?.AppendLog("[Peripheral] The editor asked to close Contrepoint; the user chose to keep it open."));
            return;
        }

        _dispatcher.Invoke(() => _dockingService?.RequestClose());
    }
}
