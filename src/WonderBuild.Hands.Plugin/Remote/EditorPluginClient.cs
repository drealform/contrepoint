using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;
using WonderBuild.Core.Ipc;
using WonderBuild.Hands.Host.Editor;
using WonderBuild.Hands.Host.Rpc;

namespace WonderBuild.Hands.Host.Remote;

/// <summary>
/// Keeps an editor written in .NET (Visual Studio) connected to the app's editor pipe (docs/editor-protocol.md,
/// Transport: native), so the Hands host runs in the app: one <see cref="EditorPluginConnection"/> at a time. Once
/// started it tries the pipe every so often while not connected, as an editor window that serves its own Hands pipe is
/// always there to be found; a user's command connects at once and may wait for an app it just started. On Windows a
/// pipe that another user created is never used: the editor's text would go to that user's program. It is told by the
/// pipe's owner (<see cref="CurrentUserPipe"/>) and by the app's token (<see cref="EditorPipeToken"/>): only a hello that
/// carries the token of the pipe's token file is answered, and without a token file it can read nothing is answered (the
/// user hears once, through <see cref="AppTooOld"/>); it keeps trying, so an app that writes its token is found. A
/// refusal is logged and told only when the next attempt, at least <see cref="TokenRefusalGrace"/> later, meets it again:
/// a plugin that connects while the app is still writing its token reads the old one, or none, and is answered next time.
/// </summary>
public sealed class EditorPluginClient : IDisposable
{
    /// <summary>How often the pipe is tried while not connected.</summary>
    public static readonly TimeSpan DefaultRetryInterval = TimeSpan.FromSeconds(2);

    private static readonly TimeSpan HelloTimeout = TimeSpan.FromSeconds(10);
    private const int ConnectTimeoutMs = 500;

    private readonly IEditorHost _editor;
    private readonly HostCapabilities _capabilities;
    private readonly Action<string> _log;
    private readonly TimeSpan _retryInterval;
    private readonly Func<CancellationToken, Task<Stream?>> _connect;
    private readonly SemaphoreSlim _connecting = new(1, 1);
    private readonly CancellationTokenSource _stop = new();
    private EditorPluginConnection? _connection;
    private Task? _loop;
    private int _disposed;
    // The last refusal logged for the pipe's token: logged once, not on every retry.
    private string? _lastTokenRefusal;
    // 1 once the user heard AppTooOld: told once until a connection succeeds.
    private int _toldAppTooOld;
    // The refusal the last attempt met, and when it was first met: kept quiet until it lasts TokenRefusalGrace.
    private readonly object _refusalGate = new();
    private (string Line, DateTime Since)? _pendingRefusal;

    /// <param name="connect">Tests only: opens the stream to the app, or null when nothing answers.</param>
    /// <param name="profileRoot">The app's profile (null: the default one), where the pipe's token file is (<see cref="EditorPipeToken.FileFor"/>).</param>
    public EditorPluginClient(string pipeName, IEditorHost editor, HostCapabilities capabilities, Action<string>? log = null,
        TimeSpan? retryInterval = null, Func<CancellationToken, Task<Stream?>>? connect = null, string? profileRoot = null)
    {
        PipeName = pipeName;
        PipeTokenFile = RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? EditorPipeToken.FileFor(profileRoot, pipeName) : null;
        _editor = editor;
        _capabilities = capabilities;
        _log = log ?? (_ => { });
        _retryInterval = retryInterval ?? DefaultRetryInterval;
        _connect = connect ?? (ct => ConnectPipeAsync(pipeName, ct));
    }

    /// <summary>The app's editor pipe.</summary>
    public string PipeName { get; }

    /// <summary>
    /// How long a refusal for the pipe's token is kept quiet: logged, and told through <see cref="AppTooOld"/>, only when
    /// attempts meet it again this long after the first (the background loop's next try, 2 s later, does). On Windows a
    /// plugin can connect to the app's pipe before the app has written its token, and read the old token or none.
    /// </summary>
    internal TimeSpan TokenRefusalGrace { get; set; } = TimeSpan.FromSeconds(1.5);

    /// <summary>Windows: the pipe's token file, read for each connection (null elsewhere).</summary>
    public string? PipeTokenFile { get; }

    /// <summary>More knowledge files from the editor's settings, relative to the workspace; read for each connection's hello.</summary>
    public Func<IReadOnlyList<string>>? KnowledgeFiles { get; set; }

    /// <summary>
    /// The editor's own settings for each connection's hello (<c>settings</c>, docs/editor-protocol.md), e.g.
    /// <c>defaultSolution</c>: the solution the editor has open. Null or empty sends none.
    /// </summary>
    public Func<CancellationToken, Task<IReadOnlyDictionary<string, object?>?>>? Settings { get; set; }

    /// <summary>Restarts the editor window (<c>window/reload</c>); set only in test windows, which hold no user work.</summary>
    public Func<bool, CancellationToken, Task<object>>? ReloadWindow { get; set; }

    /// <summary>The open connection whose hello is done, or null.</summary>
    public EditorPluginConnection? Connection =>
        Volatile.Read(ref _connection) is { IsOpen: true, App: not null } connection ? connection : null;

    /// <summary>A connection's hello is done: the app has a session for this editor.</summary>
    public event Action<EditorPluginConnection>? Connected;

    /// <summary>
    /// Windows: something serves the pipe but no token proves it the app's (no token file, one that cannot be read, or a
    /// hello without a token): an app older than the plugin, or not started for this profile. Raised once until a
    /// connection succeeds, with <see cref="EditorPipeToken.UpdateOrRestartMessage"/>, for the editor to show its user.
    /// </summary>
    public event Action<string>? AppTooOld;

    /// <summary>
    /// Starts trying the pipe in the background (reason <c>startup</c>) whenever not connected and the editor has a
    /// workspace: the app learns it in the hello, so an editor with none waits until it opens one.
    /// </summary>
    public void Start() => _loop ??= Task.Run(LoopAsync);

    /// <summary>
    /// Connects now, with <paramref name="reason"/>: tries the pipe until a connection's hello is done or
    /// <paramref name="wait"/> has passed (one attempt for <see cref="TimeSpan.Zero"/>). When connected already, a
    /// command sends <c>editor/attach</c> instead, so the app comes to this editor as a new command connection would
    /// make it. Null when no app answered.
    /// </summary>
    public async Task<EditorPluginConnection?> ConnectAsync(string reason, TimeSpan wait, CancellationToken ct)
    {
        if (Connection is { } current && await AttachIfCommandAsync(current, reason).ConfigureAwait(false)) return current;
        var deadline = DateTime.UtcNow + wait;
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _stop.Token);
        while (true)
        {
            await _connecting.WaitAsync(linked.Token).ConfigureAwait(false);
            try
            {
                // The background loop may have connected meanwhile (reason startup): a command still asks for the app.
                if (Connection is { } meanwhile && await AttachIfCommandAsync(meanwhile, reason).ConfigureAwait(false)) return meanwhile;
                if (await TryOnceAsync(reason, linked.Token).ConfigureAwait(false) is { } made) return made;
            }
            finally
            {
                _connecting.Release();
            }
            if (DateTime.UtcNow >= deadline) return null;
            await Task.Delay(TimeSpan.FromMilliseconds(500), linked.Token).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// A command on a connection: <c>editor/attach</c>. False when the connection dropped just now (the attach could
    /// not be written, or the peer had closed, which drops it unsent): the caller then connects again.
    /// </summary>
    private async Task<bool> AttachIfCommandAsync(EditorPluginConnection connection, string reason)
    {
        if (reason != EditorProtocol.ReasonCommand) return true;
        try
        {
            await connection.AttachAsync().ConfigureAwait(false);
            return connection.IsOpen;
        }
        catch (IOException ex)
        {
            _log($"The app's connection dropped before the command reached it ({ex.Message}); connecting again.");
            return false;
        }
    }

    /// <summary>
    /// The editor's workspace changed (a solution or folder opened or closed). The app learnt this connection's in the
    /// hello and keeps it, so:
    /// <list type="bullet">
    /// <item>No folder any more (the solution closed): the connection ends, as when a VS Code window closes its folder.
    /// The app waits; nothing reconnects until a folder opens.</item>
    /// <item>Another folder: a new connection (reason <c>startup</c>; the app asks before it switches, as after any lost
    /// connection).</item>
    /// <item>A folder while not connected: connects now (reason <c>startup</c>) instead of at the background loop's
    /// next try.</item>
    /// </list>
    /// True when it connected again.
    /// </summary>
    public async Task<bool> FollowWorkspaceAsync(CancellationToken ct)
    {
        bool connected = await FollowWorkspaceOnceAsync(ct).ConfigureAwait(false);
        // A hello the background loop answered just before the change announced the old folder, and the connection made
        // meanwhile was taken as it is: followed once more, so the app learns the folder the editor has now.
        if (Connection is { AnnouncedWorkspace: { } announced }
            && !SameRoots(await _editor.GetWorkspaceAsync(ct).ConfigureAwait(false), announced))
        {
            connected = await FollowWorkspaceOnceAsync(ct).ConfigureAwait(false);
        }
        return connected;
    }

    private async Task<bool> FollowWorkspaceOnceAsync(CancellationToken ct)
    {
        var workspace = await _editor.GetWorkspaceAsync(ct).ConfigureAwait(false);
        if (Connection is not { AnnouncedWorkspace: { } announced } current)
        {
            if (workspace.Roots.Count == 0) return false;
            return await ConnectAsync(EditorProtocol.ReasonStartup, TimeSpan.Zero, ct).ConfigureAwait(false) != null;
        }
        if (SameRoots(workspace, announced)) return false;
        Interlocked.CompareExchange(ref _connection, null, current);
        // On purpose: the app hears the editor left (editor/leaving), not that it was lost.
        await current.LeaveAsync(EditorProtocol.LeavingFolderClosed).ConfigureAwait(false);
        if (workspace.Roots.Count == 0)
        {
            _log($"The workspace closed (was {announced.Roots.FirstOrDefault() ?? "none"}); left the app.");
            return false;
        }
        _log($"The workspace is now {workspace.Roots[0]} (was {announced.Roots.FirstOrDefault() ?? "none"}); reconnecting to the app.");
        return await ConnectAsync(EditorProtocol.ReasonStartup, TimeSpan.Zero, ct).ConfigureAwait(false) != null;
    }

    private static bool SameRoots(EditorWorkspace a, EditorWorkspace b) =>
        a.Roots.Count == b.Roots.Count && a.Roots.Zip(b.Roots, (x, y) => string.Equals(x, y, StringComparison.OrdinalIgnoreCase)).All(same => same);

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _stop.Cancel();
        Interlocked.Exchange(ref _connection, null)?.Dispose();
    }

    /// <summary>
    /// The editor is closing: the app hears it leaves (<c>editor/leaving</c> <c>windowClosing</c>, at most
    /// <see cref="EditorPluginConnection.LeaveTimeout"/>), then everything stops as <see cref="Dispose"/> does.
    /// </summary>
    public async Task LeaveAsync(string reason)
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _stop.Cancel();
        if (Interlocked.Exchange(ref _connection, null) is { } connection) await connection.LeaveAsync(reason).ConfigureAwait(false);
    }

    private async Task LoopAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            if (Connection == null && await _connecting.WaitAsync(0).ConfigureAwait(false))
            {
                try
                {
                    if ((await _editor.GetWorkspaceAsync(_stop.Token).ConfigureAwait(false)).Roots.Count > 0)
                    {
                        await TryOnceAsync(EditorProtocol.ReasonStartup, _stop.Token).ConfigureAwait(false);
                    }
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch (Exception ex)
                {
                    _log($"Connecting to the app failed: {ex.Message}");
                }
                finally
                {
                    _connecting.Release();
                }
            }
            try
            {
                await Task.Delay(_retryInterval, _stop.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    /// <summary>One attempt: the pipe, then the app's hello. The connection, or null when no app answered.</summary>
    private async Task<EditorPluginConnection?> TryOnceAsync(string reason, CancellationToken ct)
    {
        var stream = await _connect(ct).ConfigureAwait(false);
        if (stream == null)
        {
            ForgetRefusal();
            return null;
        }
        // Read for each connection: the app writes a new token each time it starts. Without one nothing is answered.
        string? pipeToken = null;
        if (PipeTokenFile != null)
        {
            string? refusal = null;
            if (!Path.IsPathRooted(PipeTokenFile))
            {
                refusal = "the user's local app data folder is not known, so neither is the app's token file";
            }
            else
            {
                try
                {
                    pipeToken = EditorPipeToken.Read(PipeTokenFile);
                    if (pipeToken == null) refusal = $"there is no token file '{PipeTokenFile}'";
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    refusal = $"the token file '{PipeTokenFile}' cannot be read ({ex.Message})";
                }
            }
            if (refusal != null)
            {
                stream.Dispose();
                Refuse($"Not answering the editor pipe '{PipeName}': {refusal}.", appTooOld: true);
                return null;
            }
        }
        var connection = EditorPluginConnection.Start(stream, _editor, _capabilities, reason, _log,
            knowledgeFiles: KnowledgeFiles, reloadWindow: ReloadWindow, settings: Settings, pipeToken: pipeToken);
        try
        {
            var hello = connection.Ready;
            if (await Task.WhenAny(hello, Task.Delay(HelloTimeout, ct)).ConfigureAwait(false) != hello)
            {
                ct.ThrowIfCancellationRequested();
                throw new TimeoutException($"The app did not say hello within {HelloTimeout.TotalSeconds:0} s.");
            }
            var app = await hello.ConfigureAwait(false);
            Interlocked.Exchange(ref _connection, connection)?.Dispose();
            // Read after the exchange: a Dispose before it is seen here, one after it takes the connection from the field.
            if (Volatile.Read(ref _disposed) != 0)
            {
                Interlocked.CompareExchange(ref _connection, null, connection);
                connection.Dispose();
                return null;
            }
            connection.Closed += c =>
            {
                Interlocked.CompareExchange(ref _connection, null, c);
                // The peer's close leaves the pipe open: let it go.
                c.Dispose();
                _log($"The app disconnected from the editor pipe '{PipeName}'.");
            };
            ForgetRefusal();
            Volatile.Write(ref _lastTokenRefusal, null);
            Volatile.Write(ref _toldAppTooOld, 0);
            _log($"Connected to the app {app.AppVersion} (pid {app.AppPid}) on the editor pipe '{PipeName}' ({reason}).");
            if (!connection.IsOpen)
            {
                // Closed before its handler was attached: nothing else lets it go, and no one is told of a connection
                // that is already gone (Connected with no Disconnected to follow).
                Interlocked.CompareExchange(ref _connection, null, connection);
                connection.Dispose();
                return null;
            }
            try
            {
                Connected?.Invoke(connection);
            }
            catch (Exception ex)
            {
                _log($"Handling the app's connection failed: {ex.Message}");
            }
            // Closed since: its Closed handler (attached above) has let it go.
            return connection.IsOpen ? connection : null;
        }
        catch (Exception ex)
        {
            connection.Dispose();
            if (ex is OperationCanceledException) throw;
            if (ex is EditorPipeTokenException refused)
            {
                Refuse(refused.AppTooOld
                    ? $"Not connecting to the pipe '{PipeName}': {refused.Message}."
                    : $"Not connecting to the pipe '{PipeName}': {refused.Message}; it may be another user's program.", refused.AppTooOld);
                return null;
            }
            ForgetRefusal();
            _log($"The app on '{PipeName}' did not start a session: {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// A refusal for the pipe's token. Quiet the first time, and while attempts meet it for less than
    /// <see cref="TokenRefusalGrace"/>; then logged once until it changes or a connection succeeds (tries repeat every
    /// few seconds), and one that says the app is too old is told the user once (<see cref="AppTooOld"/>).
    /// </summary>
    private void Refuse(string line, bool appTooOld)
    {
        DateTime now = DateTime.UtcNow;
        lock (_refusalGate)
        {
            if (_pendingRefusal is not { } pending || pending.Line != line)
            {
                _pendingRefusal = (line, now);
                return;
            }
            if (now - pending.Since < TokenRefusalGrace) return;
        }
        if (Interlocked.Exchange(ref _lastTokenRefusal, line) != line) _log(line);
        if (!appTooOld || Interlocked.Exchange(ref _toldAppTooOld, 1) != 0) return;
        try
        {
            AppTooOld?.Invoke(EditorPipeToken.UpdateOrRestartMessage);
        }
        catch (Exception ex)
        {
            _log($"Telling the user about the app's token failed: {ex.Message}");
        }
    }

    /// <summary>An attempt that met no refusal: the next refusal starts quiet again.</summary>
    private void ForgetRefusal()
    {
        lock (_refusalGate) _pendingRefusal = null;
    }

    /// <summary>
    /// The app's pipe, or null when it does not answer (not running, or every instance busy) or, on Windows, when another
    /// user created it (the app's pipe belongs to its user, as PipeOptions.CurrentUserOnly checks on .NET).
    /// </summary>
    private async Task<Stream?> ConnectPipeAsync(string pipeName, CancellationToken ct)
    {
        // Anonymous: a pipe server of another user, met before the owner check below, cannot act as this user, nor learn
        // who connected. The app never impersonates its editors.
        var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous, TokenImpersonationLevel.Anonymous);
        try
        {
            await pipe.ConnectAsync(ConnectTimeoutMs, ct).ConfigureAwait(false);
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows) && !CurrentUserPipe.IsOwnedByCurrentUser(pipe.SafePipeHandle))
            {
                _log($"The pipe '{pipeName}' belongs to another user: not connecting to it.");
                pipe.Dispose();
                return null;
            }
            return pipe;
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException)
        {
            pipe.Dispose();
            return null;
        }
        catch
        {
            pipe.Dispose();
            throw;
        }
    }
}
