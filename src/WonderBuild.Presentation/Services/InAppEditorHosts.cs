using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Threading;
using System.Threading.Tasks;
using Serilog;
using WonderBuild.Core;
using WonderBuild.Core.History;
using WonderBuild.Core.Ipc;
using WonderBuild.Hands.Host.Locator;
using WonderBuild.Hands.Host.Remote;

namespace WonderBuild.Presentation.Services;

/// <summary>
/// The Hands host inside the app, for thin editor plugins (docs/editor-protocol.md; editor-hosts-plan.md, J1 and the
/// Neovim port). Serves the editor pipe and, on Windows, watches for plugins in WSL. Each plugin that connects becomes
/// an <see cref="EditorSession"/> with a Hands pipe of its own, which is handed to the attach rules as an editor window's
/// <c>brain/attach</c> is: the app connects at once or asks first, exactly as for VS Code or Visual Studio.
/// </summary>
public sealed class InAppEditorHosts : IAsyncDisposable
{
    private static readonly TimeSpan WslConnectWindow = TimeSpan.FromSeconds(5);

    private readonly CancellationTokenSource _stop = new();
    private readonly object _gate = new();
    private readonly List<EditorSession> _sessions = new();
    // The Hands pipes of every session this host served (each session's name is new): tells a window that is gone from
    // one that was never this host's.
    private readonly HashSet<string> _served = new(StringComparer.Ordinal);
    private readonly CoreLocator _locator = new();
    private readonly WorkspaceChoiceStore? _workspaceChoices;
    private readonly ExpectedReopens _reopens = new();
    private Action<BrainAttachRequest>? _attach;
    private WslEditorDiscovery? _wsl;
    private Task? _acceptLoop;
    private string? _pipeName;
    // Windows: the editor pipe's token file and the token in it (EditorPipeToken), sent in each native hello. The token
    // is null until written: once this app has claimed the pipe, so a second app never overwrites a live app's token.
    private string? _pipeTokenFile;
    private string? _pipeToken;
    // The background retry of a token write that failed (RetryTokenAsync): awaited on dispose, so it never writes over
    // the token of an app started after this one.
    private Task? _tokenRetry;

    /// <param name="workspaces">Where each session keeps the user's per-workspace answers (none: kept for the session only).</param>
    public InAppEditorHosts(IWorkspaceExclusionRepository? workspaces = null)
    {
        _workspaceChoices = workspaces != null ? new WorkspaceChoiceStore(workspaces) : null;
    }

    /// <summary>The pipe plugins connect to (null before <see cref="Start"/>).</summary>
    public string? PipeName => _pipeName;

    /// <summary>
    /// The app asks the editor of this session (its Hands pipe) to open a folder: its connection may drop now, and comes
    /// back on a new session within <see cref="ExpectedReopens.Window"/> (<see cref="IHostSwitchTarget.ExpectReopen"/>).
    /// </summary>
    public event Action<string>? ReopenExpected;

    /// <summary>
    /// True when <paramref name="handsPipeName"/> is the Hands pipe of a session of this host that has ended (its plugin
    /// left or dropped): a request for it has nothing to connect to. False for a live session and for a pipe this host
    /// never served (an editor window that serves its own).
    /// </summary>
    public bool IsSessionGone(string handsPipeName)
    {
        lock (_gate)
        {
            if (!_served.Contains(handsPipeName)) return false;
            foreach (var session in _sessions)
            {
                if (session.HandsPipeName == handsPipeName && !session.HasEnded) return false;
            }
            return true;
        }
    }

    /// <summary>Tests only: the background retry of the token write, once started.</summary>
    internal Task? TokenRetry => Volatile.Read(ref _tokenRetry);

    /// <summary>Tests only: the sessions open now.</summary>
    internal EditorSession[] Sessions
    {
        get
        {
            lock (_gate) return _sessions.ToArray();
        }
    }

    /// <summary>
    /// Starts serving <paramref name="pipeName"/> and, when <paramref name="wslFolder"/> is given, watching that WSL
    /// discovery folder (<see cref="WslEditorDiscovery.FolderFor"/>).
    /// <paramref name="attach"/> is the attach rules' entry (the control pipe's <c>brain/attach</c>).
    /// On Windows, when <paramref name="pipeTokenFile"/> is given (<see cref="EditorPipeToken.FileFor"/>), a fresh token
    /// is written there once this app has claimed the pipe (its first instance) and sent in each native hello, so plugins
    /// know the pipe is this app's. The file is kept when the app closes (a pipe served meanwhile by another program
    /// cannot show it). A token file that is not a full path (the user's local app data folder not known) is refused:
    /// nothing is written, and plugins on Windows do not connect.
    /// </summary>
    public void Start(string pipeName, Action<BrainAttachRequest> attach, string? wslFolder, string? pipeTokenFile = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pipeName);
        ArgumentNullException.ThrowIfNull(attach);
        if (_acceptLoop != null) return;
        // The Hands core's own lines (how it located, re-indented or refused an edit) go to the app's log with the sessions'.
        WonderBuild.Hands.Host.Core.Logger.Sink = Write;
        _attach = attach;
        _pipeName = pipeName;
        if (pipeTokenFile != null && OperatingSystem.IsWindows())
        {
            // A relative path would be written beside the working folder, its access list set there: refused, as plugins
            // refuse it (EditorPluginClient).
            if (string.IsNullOrWhiteSpace(pipeTokenFile) || !Path.IsPathFullyQualified(pipeTokenFile))
            {
                Log.Warning("[EditorHosts] The editor pipe's token file '{File}' is not a full path (the user's local app data folder is not known, or the profile root is relative): no token is written, so editor plugins on Windows do not connect.", pipeTokenFile);
            }
            else
            {
                _pipeTokenFile = pipeTokenFile;
            }
        }
        _acceptLoop = Task.Run(() => AcceptLoopAsync(pipeName, _stop.Token));

        if (string.IsNullOrWhiteSpace(wslFolder) || !OperatingSystem.IsWindows()) return;
        try
        {
            _wsl = new WslEditorDiscovery(wslFolder, endpoint => _ = ConnectWslAsync(endpoint), Write);
            _wsl.Start();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            Log.Warning(ex, "[EditorHosts] Watching for editors in WSL failed.");
            _wsl?.Dispose();
            _wsl = null;
        }
    }

    private static void Write(string message) => Log.Information("[EditorHosts] {Message}", message);

    private static EditorAppInfo App => new(BuildInfo.GetVersion(), Environment.ProcessId);

    private async Task AcceptLoopAsync(string pipeName, CancellationToken ct)
    {
        Write($"Serving the editor pipe '{pipeName}'.");
        // The first instance claims the name on Windows, so no other process serves it beside us. A failure to create an
        // instance (the name still held by an app that is closing) is retried with a growing delay instead of ending the
        // loop: plugins could otherwise never connect until the app restarts.
        bool first = true;
        var retryDelay = TimeSpan.FromSeconds(1);
        while (!ct.IsCancellationRequested)
        {
            NamedPipeServerStream server;
            try
            {
                var options = PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly
                    | (first && OperatingSystem.IsWindows() ? PipeOptions.FirstPipeInstance : PipeOptions.None);
                server = new NamedPipeServerStream(pipeName, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte, options);
                // The pipe is this app's now: its token goes out before the first editor is taken. A second app, which
                // fails to claim it, never writes over the live app's token.
                if (first && _pipeTokenFile != null) await WriteTokenAsync(_pipeTokenFile, ct).ConfigureAwait(false);
                first = false;
                retryDelay = TimeSpan.FromSeconds(1);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log.Warning("[EditorHosts] Could not serve the editor pipe '{Pipe}' ({Message}); trying again in {Seconds} s.",
                    pipeName, ex.Message, retryDelay.TotalSeconds);
                try
                {
                    await Task.Delay(retryDelay, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                retryDelay = TimeSpan.FromSeconds(Math.Min(retryDelay.TotalSeconds * 2, 30));
                continue;
            }

            try
            {
                await server.WaitForConnectionAsync(ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException)
            {
                await server.DisposeAsync().ConfigureAwait(false);
                return;
            }
            catch (IOException ex)
            {
                Log.Warning(ex, "[EditorHosts] Waiting for an editor on '{Pipe}' failed.", pipeName);
                await server.DisposeAsync().ConfigureAwait(false);
                continue;
            }

            _ = StartSessionAsync(server, EditorPathMapper.Native, token: null, wsl: null, pipeToken: Volatile.Read(ref _pipeToken));
        }
    }

    /// <summary>
    /// Writes the pipe's token, trying a few times (a plugin may hold the old file open a moment). When it cannot be
    /// written the pipe is still served, its hello without a token, which plugins refuse (nothing proves the pipe this
    /// app's, and the old file's token is not this app's); the write is tried again in the background, with a growing
    /// delay, until it succeeds and later sessions carry the token.
    /// </summary>
    private async Task WriteTokenAsync(string file, CancellationToken ct)
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                Volatile.Write(ref _pipeToken, EditorPipeToken.Write(file));
                Write($"Wrote the editor pipe's token file '{file}'.");
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                if (attempt >= 3)
                {
                    Log.Warning(ex, "[EditorHosts] Writing the editor pipe's token file '{File}' failed; editor plugins do not connect until it is written. Trying again in the background.", file);
                    Volatile.Write(ref _tokenRetry, Task.Run(() => RetryTokenAsync(file, ct)));
                    return;
                }
            }
            try
            {
                await Task.Delay(TimeSpan.FromMilliseconds(200), ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    private async Task RetryTokenAsync(string file, CancellationToken ct)
    {
        var delay = TimeSpan.FromSeconds(2);
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(delay, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            try
            {
                Volatile.Write(ref _pipeToken, EditorPipeToken.Write(file));
                Write($"Wrote the editor pipe's token file '{file}' at last; editor plugins connect again.");
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                Log.Debug(ex, "[EditorHosts] Writing the editor pipe's token file '{File}' failed again.", file);
            }
            delay = TimeSpan.FromSeconds(Math.Min(delay.TotalSeconds * 2, 60));
        }
    }

    private async Task ConnectWslAsync(WslEditorEndpoint endpoint)
    {
        if (_stop.IsCancellationRequested) return;
        Stream? stream;
        try
        {
            stream = await endpoint.ConnectAsync(WslConnectWindow, _stop.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        if (stream == null)
        {
            Write($"The WSL editor in {Path.GetFileName(endpoint.FilePath)} did not answer on port {endpoint.Port}; it is tried again when its file changes.");
            return;
        }
        EditorPathMapper paths;
        try
        {
            paths = EditorPathMapper.Wsl(endpoint.Distro);
        }
        catch (ArgumentException)
        {
            await stream.DisposeAsync().ConfigureAwait(false);
            return;
        }
        // Not the pipe token: a WSL connection is authenticated by the token of its own discovery file.
        await StartSessionAsync(stream, paths, endpoint.Token, endpoint, pipeToken: null).ConfigureAwait(false);
    }

    private async Task StartSessionAsync(Stream stream, EditorPathMapper paths, string? token, WslEditorEndpoint? wsl, string? pipeToken)
    {
        EditorSession session;
        try
        {
            // Begun below, once subscribed: an editor/attach the plugin sends right after its hello reaches RequestAttach.
            session = await EditorSession.StartAsync(stream, paths, token, App, _locator, Write, _stop.Token, pipeToken: pipeToken, begin: false).ConfigureAwait(false);
            // The user's per-workspace answers to the host's questions live in the workspace's record.
            session.WorkspaceChoices = _workspaceChoices;
        }
        catch (IOException ex)
        {
            // A connection that closes before answering hello: a plugin's "is the app there?" probe, or Test-Path.
            Log.Debug("[EditorHosts] A connection closed before its handshake: {Message}", ex.Message);
            await stream.DisposeAsync().ConfigureAwait(false);
            if (wsl != null) _wsl?.Forget(wsl.FilePath, wsl);
            return;
        }
        catch (Exception ex)
        {
            Log.Warning("[EditorHosts] An editor connected but the handshake failed: {Message}", ex.Message);
            await stream.DisposeAsync().ConfigureAwait(false);
            if (wsl != null) _wsl?.Forget(wsl.FilePath, wsl);
            return;
        }

        lock (_gate)
        {
            if (_stop.IsCancellationRequested)
            {
                _ = session.CloseAsync();
                return;
            }
            _sessions.Add(session);
            _served.Add(session.HandsPipeName);
        }
        void Forget(EditorSession ended)
        {
            lock (_gate) _sessions.Remove(ended);
            if (wsl != null) _wsl?.Forget(wsl.FilePath, wsl);
        }
        session.Ended += Forget;
        bool attachedByCommand = false;
        session.AttachRequested += s =>
        {
            attachedByCommand = true;
            RequestAttach(s, BrainControlProtocol.ReasonCommand);
        };
        // The app asks this editor to open a folder (Open repository root): its reconnect on that folder is expected.
        int editorPid = session.Hello.Identity.Pid;
        session.Editor.FolderOpenRequested += folder =>
        {
            _reopens.Expect(editorPid, folder);
            ReopenExpected?.Invoke(session.HandsPipeName);
        };
        // Subscribed: the plugin's notifications from its hello on now arrive, in order (an editor/attach sent right after
        // the hello among them), and a disconnect that came meanwhile ends the session after them.
        session.Begin();
        // Ended already (the plugin left right after hello): Ended has been raised, or is about to be, and forgetting
        // twice is harmless. Nothing to attach to.
        if (session.HasEnded)
        {
            Forget(session);
            return;
        }
        string reason = session.Hello.Reason == EditorProtocol.ReasonCommand ? BrainControlProtocol.ReasonCommand
            // The editor the app asked to open this folder, back on it: the user chose it there already.
            : _reopens.Take(editorPid, FirstRoot(session)) ? HostAttachPolicy.FolderOpenedReason
            : BrainControlProtocol.ReasonStartup;
        // A command run as the editor connected has asked already, with the stronger reason.
        if (!attachedByCommand) RequestAttach(session, reason);
    }

    private static string? FirstRoot(EditorSession session) =>
        session.Hello.Workspace.Roots.Count > 0 ? session.Hello.Workspace.Roots[0] : null;

    private void RequestAttach(EditorSession session, string reason)
    {
        var workspace = session.Hello.Workspace;
        string? root = FirstRoot(session);
        try
        {
            _attach?.Invoke(new BrainAttachRequest(session.HandsPipeName, root, workspace.Name, reason));
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "[EditorHosts] Handing the {Editor} session to the attach rules failed.", session.Hello.Identity.HostName);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_stop.IsCancellationRequested) return;
        _stop.Cancel();
        _wsl?.Dispose();
        EditorSession[] sessions;
        lock (_gate)
        {
            sessions = _sessions.ToArray();
            _sessions.Clear();
        }
        foreach (var session in sessions)
        {
            try
            {
                await session.CloseAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Log.Debug(ex, "[EditorHosts] Closing an editor session failed.");
            }
        }
        if (_acceptLoop != null)
        {
            try { await _acceptLoop.ConfigureAwait(false); } catch { /* logged in the loop */ }
        }
        // Read after the accept loop ended: it is the only one that starts the retry. Cancelled with _stop; a write it is
        // in the middle of (up to about a second) ends before this app counts as closed.
        if (Volatile.Read(ref _tokenRetry) is { } retry)
        {
            try { await retry.ConfigureAwait(false); } catch { /* logged in the retry */ }
        }
        // The token file stays after the app closes: while it exists, plugins refuse a pipe that cannot show its token,
        // so a program that takes the pipe name while no app runs is refused too. The next start writes a new token.
        // _stop is not disposed: a WSL connect or a handshake still finishing reads it.
    }
}

/// <summary>
/// Folders the app asked an editor to open (<see cref="RemoteEditorHost.OpenFolderAsync"/>, Open repository root), by
/// the editor's process: that editor's next startup hello on the folder, within <see cref="Window"/>, connects without
/// asking again (<see cref="HostAttachReason.FolderOpened"/>). Each expectation is used once.
/// </summary>
internal sealed class ExpectedReopens
{
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(2);

    private readonly Func<DateTime> _now;
    private readonly object _gate = new();
    private readonly List<(int Pid, string Key, DateTime Until)> _expected = new();

    public ExpectedReopens(Func<DateTime>? now = null)
    {
        _now = now ?? (() => DateTime.UtcNow);
    }

    public void Expect(int pid, string? folder)
    {
        if (WorkspaceInfoPayload.ComputeWorkspaceKey(folder) is not { } key) return;
        lock (_gate)
        {
            DateTime now = _now();
            _expected.RemoveAll(e => e.Until <= now || (e.Pid == pid && e.Key == key));
            _expected.Add((pid, key, now + Window));
        }
    }

    /// <summary>True, once, when <paramref name="pid"/> was asked to open <paramref name="folder"/> less than <see cref="Window"/> ago.</summary>
    public bool Take(int pid, string? folder)
    {
        if (WorkspaceInfoPayload.ComputeWorkspaceKey(folder) is not { } key) return false;
        lock (_gate)
        {
            DateTime now = _now();
            _expected.RemoveAll(e => e.Until <= now);
            return _expected.RemoveAll(e => e.Pid == pid && e.Key == key) > 0;
        }
    }
}
