using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Threading;
using System.Threading.Tasks;
using Serilog;
using WonderBuild.Core;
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
    private readonly Lazy<CoreLocator> _locator = new(() =>
    {
        var locator = new CoreLocator();
        locator.Warm();
        return locator;
    });
    private Action<BrainAttachRequest>? _attach;
    private WslEditorDiscovery? _wsl;
    private Task? _acceptLoop;
    private string? _pipeName;

    /// <summary>The pipe plugins connect to (null before <see cref="Start"/>).</summary>
    public string? PipeName => _pipeName;

    /// <summary>
    /// Starts serving <paramref name="pipeName"/> and, when <paramref name="wslFolder"/> is given, watching that WSL
    /// discovery folder (<see cref="WslEditorDiscovery.FolderFor"/>).
    /// <paramref name="attach"/> is the attach rules' entry (the control pipe's <c>brain/attach</c>).
    /// </summary>
    public void Start(string pipeName, Action<BrainAttachRequest> attach, string? wslFolder)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pipeName);
        ArgumentNullException.ThrowIfNull(attach);
        if (_acceptLoop != null) return;
        _attach = attach;
        _pipeName = pipeName;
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

            _ = StartSessionAsync(server, EditorPathMapper.Native, token: null, wsl: null);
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
        await StartSessionAsync(stream, paths, endpoint.Token, endpoint).ConfigureAwait(false);
    }

    private async Task StartSessionAsync(Stream stream, EditorPathMapper paths, string? token, WslEditorEndpoint? wsl)
    {
        EditorSession session;
        try
        {
            session = await EditorSession.StartAsync(stream, paths, token, App, _locator.Value, Write, _stop.Token).ConfigureAwait(false);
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
        }
        void Forget(EditorSession ended)
        {
            lock (_gate) _sessions.Remove(ended);
            if (wsl != null) _wsl?.Forget(wsl.FilePath, wsl);
        }
        session.Ended += Forget;
        session.AttachRequested += s => RequestAttach(s, BrainControlProtocol.ReasonCommand);
        // Ended before the handler was attached (the plugin left right after hello): Ended has been raised already, or is
        // about to be, and forgetting twice is harmless. Nothing to attach to.
        if (session.HasEnded)
        {
            Forget(session);
            return;
        }
        RequestAttach(session, session.Hello.Reason == EditorProtocol.ReasonCommand ? BrainControlProtocol.ReasonCommand : BrainControlProtocol.ReasonStartup);
    }

    private void RequestAttach(EditorSession session, string reason)
    {
        var workspace = session.Hello.Workspace;
        string? root = workspace.Roots.Count > 0 ? workspace.Roots[0] : null;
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
        // _stop is not disposed: a WSL connect or a handshake still finishing reads it.
    }
}
