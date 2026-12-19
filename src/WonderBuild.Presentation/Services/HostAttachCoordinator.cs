using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Serilog;
using WonderBuild.Core.Ipc;
using WonderBuild.Presentation.Abstractions;

namespace WonderBuild.Presentation.Services;

/// <summary>
/// Moves the Brain between editor windows (docs/hands-protocol.md, "Control pipe"). A window asks through the Brain's
/// control pipe, or the Brain's own reconnect finds another workspace; <see cref="HostAttachPolicy"/> decides whether it
/// connects at once or asks the user first. Connecting to another workspace stops a running task; "Not now" leaves the
/// Brain as it is until a WonderBuild command in a window asks again. A lost connection is shown with OK, and after it
/// every reconnect is asked about.
/// </summary>
public sealed class HostAttachCoordinator : IAsyncDisposable
{
    private readonly IHostSwitchTarget _target;
    private readonly IUserConfirmationService _confirmation;
    private readonly IUiDispatcher _dispatcher;
    private readonly Func<bool> _isTaskRunning;
    private readonly Action _stopTask;
    private readonly IHostDockingService? _docking;
    private readonly IDiagnosticsLogSink? _logSink;
    private readonly Func<string, Func<BrainControlStatus>, Action<BrainAttachRequest>, IAsyncDisposable>? _serverFactory;

    // Workspaces the user answered "Not now" for ("" for a window without a folder); a command from a window clears it.
    private readonly HashSet<string> _declined = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _gate = new();
    // One dialog at a time: a request waits until "Connection lost" is acknowledged.
    private readonly SemaphoreSlim _dialogs = new(1, 1);
    // A request is being handled. Read and written only under _gate, together with _pending.
    private bool _busy;
    // The latest request that came while another was handled; it is handled next (an older one waiting is replaced).
    private HostCandidate? _pending;
    private IAsyncDisposable? _server;
    private volatile bool _disposed;

    /// <param name="isTaskRunning">Whether a task is being generated (read on the UI thread).</param>
    /// <param name="stopTask">Stops it (called on the UI thread).</param>
    /// <param name="serverFactory">Tests only: replaces the control pipe server.</param>
    public HostAttachCoordinator(
        IHostSwitchTarget target,
        IUserConfirmationService confirmation,
        IUiDispatcher dispatcher,
        Func<bool> isTaskRunning,
        Action stopTask,
        IHostDockingService? docking = null,
        IDiagnosticsLogSink? logSink = null,
        Func<string, Func<BrainControlStatus>, Action<BrainAttachRequest>, IAsyncDisposable>? serverFactory = null)
    {
        _target = target ?? throw new ArgumentNullException(nameof(target));
        _confirmation = confirmation ?? throw new ArgumentNullException(nameof(confirmation));
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _isTaskRunning = isTaskRunning ?? throw new ArgumentNullException(nameof(isTaskRunning));
        _stopTask = stopTask ?? throw new ArgumentNullException(nameof(stopTask));
        _docking = docking;
        _logSink = logSink;
        _serverFactory = serverFactory;
        _target.WorkspaceSwitchRequested += OnWorkspaceSwitchRequested;
        _target.ConnectionLost += OnConnectionLost;
    }

    /// <summary>
    /// Whether the window behind a Hands pipe is gone (its in-app editor session ended): such a request is dropped, and
    /// a Connect answered for it is not dialled. Null: every window counts as there.
    /// </summary>
    public Func<string, bool>? IsWindowGone { get; set; }

    private bool Gone(HostCandidate candidate)
    {
        try
        {
            return IsWindowGone?.Invoke(candidate.PipeName) == true;
        }
        catch (Exception ex)
        {
            Log.Debug("[HostAttach] Checking whether '{Pipe}' is still there failed: {Message}", candidate.PipeName, ex.Message);
            return false;
        }
    }

    private void OnConnectionLost() => _ = ShowConnectionLostAsync();

    /// <summary>Tells the user the editor is gone; acknowledged with OK. A reconnect question waits until then.</summary>
    internal async Task ShowConnectionLostAsync()
    {
        if (_disposed) return;
        await _dialogs.WaitAsync().ConfigureAwait(false);
        try
        {
            // Disposed while waiting for another dialog (the app is closing): nothing to show.
            if (_disposed) return;
            await _confirmation.ChooseAsync(HostAttachPolicy.ConnectionLostTitle,
                HostAttachPolicy.ConnectionLostMessage(_target.WorkspaceName), new[] { HostAttachPolicy.OkChoice }).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "[HostAttach] Showing the lost connection failed.");
        }
        finally
        {
            _dialogs.Release();
        }
    }

    /// <summary>Starts serving the control pipe; editor windows find this Brain from now on.</summary>
    public void Start(string controlPipeName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(controlPipeName);
        if (_disposed || _server != null) return;

        if (_serverFactory != null)
        {
            _server = _serverFactory(controlPipeName, GetStatus, OnAttachRequested);
            return;
        }

        var server = new BrainControlServer(controlPipeName, GetStatus, OnAttachRequested);
        server.Start();
        _server = server;
    }

    private BrainControlStatus GetStatus() =>
        new(_target.IsConnected, _target.ConnectedPipeName, _target.WorkspaceName);

    /// <summary>
    /// An editor asks for this app as a window does through the control pipe: an editor session of the in-app host
    /// (<see cref="InAppEditorHosts"/>).
    /// </summary>
    public void RequestAttach(BrainAttachRequest request) => OnAttachRequested(request);

    private void OnAttachRequested(BrainAttachRequest request)
    {
        var reason = request.Reason switch
        {
            BrainControlProtocol.ReasonCommand => HostAttachReason.Command,
            HostAttachPolicy.FolderOpenedReason => HostAttachReason.FolderOpened,
            _ => HostAttachReason.Startup,
        };
        var candidate = new HostCandidate(request.PipeName, request.WorkspaceRoot, request.WorkspaceName, reason);
        _ = HandleAsync(candidate);
    }

    private void OnWorkspaceSwitchRequested(HostCandidate candidate) => _ = HandleAsync(candidate);

    /// <summary>
    /// Decides on one window's request and carries it out; one at a time. A request meanwhile waits and is handled next
    /// (only the latest), so a folder opened while a question is open is still asked about.
    /// </summary>
    internal async Task HandleAsync(HostCandidate candidate)
    {
        if (_disposed) return;
        lock (_gate)
        {
            if (_busy)
            {
                _pending = candidate;
                Log.Information("[HostAttach] Request from '{Pipe}' ({Workspace}) waits: another one is being handled.", candidate.PipeName, candidate.DisplayName);
                return;
            }
            _busy = true;
        }

        // The waiting request is taken and the busy flag cleared in one step under the gate, so a request that arrives
        // as this one finishes is either taken here or finds the flag cleared and runs itself; never neither.
        // DecideAndActAsync catches its own failures, so the flag is always cleared.
        HostCandidate? next = candidate;
        while (next != null)
        {
            await DecideAndActAsync(next).ConfigureAwait(false);
            lock (_gate)
            {
                next = _disposed ? null : _pending;
                _pending = null;
                _busy = next != null;
            }
        }
    }

    private async Task DecideAndActAsync(HostCandidate candidate)
    {
        try
        {
            // A request that waited (or came) for a window that has gone meanwhile: nothing to connect to.
            if (Gone(candidate))
            {
                Log.Information("[HostAttach] {Reason} request from '{Pipe}' ({Workspace}) dropped: its window is gone.",
                    candidate.Reason, candidate.PipeName, candidate.DisplayName);
                return;
            }

            string declinedKey = candidate.WorkspaceKey ?? string.Empty;
            bool declined;
            lock (_gate)
            {
                if (candidate.Reason == HostAttachReason.Command) _declined.Remove(declinedKey);
                declined = _declined.Contains(declinedKey);
            }

            bool lost = _target.IsConnectionLost;
            var decision = HostAttachPolicy.Decide(_target.IsConnected, _target.ConnectedPipeName, _target.WorkspaceKey, candidate, declined, lost);
            Log.Information("[HostAttach] {Reason} request from '{Pipe}' ({Workspace}): {Decision}{Lost}.",
                candidate.Reason, candidate.PipeName, candidate.DisplayName, decision, lost ? " (connection lost)" : "");

            switch (decision)
            {
                case HostAttachDecision.Ignore:
                    return;

                case HostAttachDecision.FocusOnly:
                    BringToFront();
                    return;

                case HostAttachDecision.Connect:
                    if (candidate.Reason == HostAttachReason.Command) BringToFront();
                    // A folder the user chose in the editor may be another workspace: its task stops, as after a yes.
                    bool otherFolder = candidate.Reason == HostAttachReason.FolderOpened && _target.WorkspaceKey != null &&
                        !string.Equals(_target.WorkspaceKey, candidate.WorkspaceKey, StringComparison.OrdinalIgnoreCase);
                    await ConnectAsync(candidate, stopTask: otherFolder).ConfigureAwait(false);
                    return;

                case HostAttachDecision.Ask:
                    int choice = await AskAsync(candidate).ConfigureAwait(false);
                    if (choice != 0)
                    {
                        lock (_gate) _declined.Add(declinedKey);
                        Append($"[Peripheral] Not connected to '{candidate.DisplayName}'. Run Show or Open App in that window to be asked again.");
                        return;
                    }
                    lock (_gate) _declined.Remove(declinedKey);
                    // The question stayed open while its window went (the user closed the folder meanwhile): not dialled.
                    if (TakeLiveCandidate(candidate) is not { } live)
                    {
                        Append($"[Peripheral] The window with '{candidate.DisplayName}' is gone; Contrepoint asks about it again when it comes back.");
                        return;
                    }
                    candidate = live;
                    // Reconnecting to the same folder keeps a running task (e.g. an Ask run while the connection was lost).
                    bool sameWorkspace = _target.WorkspaceKey != null &&
                        string.Equals(_target.WorkspaceKey, candidate.WorkspaceKey, StringComparison.OrdinalIgnoreCase);
                    await ConnectAsync(candidate, stopTask: !sameWorkspace).ConfigureAwait(false);
                    return;
            }
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "[HostAttach] Handling the request from '{Pipe}' failed.", candidate.PipeName);
            Append($"[Peripheral] Could not connect to '{candidate.DisplayName}': {ex.Message}");
        }
    }

    /// <summary>
    /// The window to connect to after the user's yes for <paramref name="answered"/>: that one while it is there; when it
    /// is gone, a newer request for the same folder that waits (taken from <see cref="_pending"/>), if its window is
    /// there; else null.
    /// </summary>
    private HostCandidate? TakeLiveCandidate(HostCandidate answered)
    {
        if (!Gone(answered)) return answered;
        lock (_gate)
        {
            if (_pending is { } waiting && !Gone(waiting) &&
                string.Equals(waiting.WorkspaceKey ?? string.Empty, answered.WorkspaceKey ?? string.Empty, StringComparison.OrdinalIgnoreCase))
            {
                _pending = null;
                Log.Information("[HostAttach] The window on '{Gone}' is gone; connecting to the newer one with '{Workspace}' on '{Pipe}'.",
                    answered.PipeName, waiting.DisplayName, waiting.PipeName);
                return waiting;
            }
        }
        return null;
    }

    private async Task<int> AskAsync(HostCandidate candidate)
    {
        await _dialogs.WaitAsync().ConfigureAwait(false);
        try
        {
            // Disposed while waiting for another dialog (the app is closing): answered as "Not now".
            if (_disposed) return 1;
            BringToFront();
            bool taskRunning = await _dispatcher.InvokeAsync(_isTaskRunning).ConfigureAwait(false);
            bool sameWorkspace = _target.WorkspaceKey != null &&
                string.Equals(_target.WorkspaceKey, candidate.WorkspaceKey, StringComparison.OrdinalIgnoreCase);
            string title = _target.IsConnectionLost ? HostAttachPolicy.ReconnectTitle : HostAttachPolicy.QuestionTitle;
            string message = HostAttachPolicy.Question(candidate, _target.WorkspaceName, _target.IsConnected, taskRunning, sameWorkspace);
            return await _confirmation.ChooseAsync(title, message,
                new[] { HostAttachPolicy.ConnectChoice, HostAttachPolicy.NotNowChoice }).ConfigureAwait(false);
        }
        finally
        {
            _dialogs.Release();
        }
    }

    /// <summary>
    /// Switches to the confirmed window. Another window found on the pipe instead is refused by the target and raised as
    /// a request, which waits in <see cref="_pending"/> and is asked about next.
    /// </summary>
    private async Task ConnectAsync(HostCandidate candidate, bool stopTask)
    {
        if (stopTask)
        {
            // A task of the old workspace cannot finish without its editor; it is stopped here and can be retried there.
            await _dispatcher.InvokeAsync(() =>
            {
                if (_isTaskRunning()) _stopTask();
            }).ConfigureAwait(false);
        }

        Append($"[Peripheral] Connecting to '{candidate.DisplayName}'...");
        await _target.SwitchHostAsync(candidate).ConfigureAwait(false);
    }

    private void BringToFront()
    {
        if (_docking == null) return;
        try
        {
            _dispatcher.Invoke(_docking.RequestFocus);
        }
        catch (Exception ex)
        {
            Log.Debug("[HostAttach] Bringing the window to the front failed: {Message}", ex.Message);
        }
    }

    private void Append(string line)
    {
        if (_logSink == null) return;
        try
        {
            _dispatcher.Invoke(() => _logSink.AppendLog(line));
        }
        catch (Exception ex)
        {
            Log.Debug("[HostAttach] Log line dropped: {Message}", ex.Message);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        _target.WorkspaceSwitchRequested -= OnWorkspaceSwitchRequested;
        _target.ConnectionLost -= OnConnectionLost;
        if (_server != null) await _server.DisposeAsync().ConfigureAwait(false);
    }
}
