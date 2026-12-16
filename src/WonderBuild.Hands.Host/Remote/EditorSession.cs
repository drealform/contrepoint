using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using WonderBuild.Core.Ipc;
using WonderBuild.Hands.Host.Editor;
using WonderBuild.Hands.Host.Locator;
using WonderBuild.Hands.Host.Rpc;
using WonderBuild.Hands.Host.Workspace;

namespace WonderBuild.Hands.Host.Remote;

/// <summary>What the plugin said about itself in <c>editor/hello</c>.</summary>
public sealed record EditorHello(
    int ProtocolVersion,
    EditorIdentity Identity,
    EditorWorkspace Workspace,
    HostCapabilities Capabilities,
    bool CanReveal,
    string Reason,
    string? TitleMarker,
    EditorKeys? Keys = null);

/// <summary>What the app tells the plugin about itself in <c>editor/hello</c>.</summary>
public sealed record EditorAppInfo(string AppVersion, int AppPid);

/// <summary>
/// One connected editor plugin, served by a Hands host inside the app (docs/editor-protocol.md, Session start): the
/// handshake, a <see cref="RemoteEditorHost"/>, the Hands methods on top of it, and a Hands pipe of its own that the
/// app's Hands client connects to as it connects to any editor. Ends when the plugin disconnects: a connected app is
/// then told the editor is leaving (<c>window/hostDetaching</c>), as when an editor window closes.
/// </summary>
public sealed class EditorSession
{
    private static readonly TimeSpan HelloTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan DetachTimeout = TimeSpan.FromSeconds(2);
    private static int _sessions;

    private readonly JsonRpcPeer _peer;
    private readonly Action<string> _log;
    private readonly CancellationTokenSource _stop = new();
    private HandsCommands? _commands;
    private HandsPipeServer? _server;
    private int _ended;

    private EditorSession(JsonRpcPeer peer, EditorHello hello, RemoteEditorHost editor, string pipeName, Action<string> log)
    {
        _peer = peer;
        Hello = hello;
        Editor = editor;
        HandsPipeName = pipeName;
        _log = log;
    }

    public EditorHello Hello { get; }

    public RemoteEditorHost Editor { get; }

    /// <summary>The Hands pipe this session serves; the app's Hands client connects to it.</summary>
    public string HandsPipeName { get; }

    /// <summary>The user ran a Contrepoint command in the editor: the app should connect to this session (reason "command").</summary>
    public event Action<EditorSession>? AttachRequested;

    /// <summary>The plugin disconnected or the session was disposed. Raised once.</summary>
    public event Action<EditorSession>? Ended;

    /// <summary>
    /// The session has ended or is ending. A session can end before its owner subscribes to <see cref="Ended"/> (the
    /// plugin leaves right after hello): an owner checks this after subscribing.
    /// </summary>
    public bool HasEnded => Volatile.Read(ref _ended) != 0;

    /// <summary>
    /// Runs the handshake on a connected stream and starts serving: <paramref name="token"/> (WSL) goes first, then
    /// <c>editor/hello</c>. Throws when the plugin does not answer in time or answers nonsense; the stream is then closed.
    /// </summary>
    public static async Task<EditorSession> StartAsync(
        Stream stream,
        EditorPathMapper paths,
        string? token,
        EditorAppInfo app,
        CoreLocator locator,
        Action<string>? log,
        CancellationToken cancellationToken,
        string? pipeName = null)
    {
        var write = log ?? (_ => { });
        var peer = new JsonRpcPeer(stream, write);
        try
        {
            peer.Start();
            if (token != null) await peer.NotifyAsync(EditorProtocol.Auth, new { token }).ConfigureAwait(false);
            var answer = await peer.RequestAsync(EditorProtocol.Hello,
                new { appVersion = app.AppVersion, protocolVersion = EditorProtocol.Version, appPid = app.AppPid },
                HelloTimeout, cancellationToken).ConfigureAwait(false);
            var hello = ReadHello(answer, paths);
            if (hello.ProtocolVersion != EditorProtocol.Version)
            {
                write($"The {hello.Identity.HostName} plugin speaks editor protocol {hello.ProtocolVersion}; the app speaks {EditorProtocol.Version}.");
            }

            var editor = new RemoteEditorHost(peer, hello.Identity, paths, hello.CanReveal, write);
            string name = pipeName ?? $"{PipeNames.Default}-{hello.Identity.HostKind}-{app.AppPid}-{Interlocked.Increment(ref _sessions)}";
            var session = new EditorSession(peer, hello, editor, name, write);
            session.Serve(locator);
            return session;
        }
        catch
        {
            peer.Dispose();
            throw;
        }
    }

    private void Serve(CoreLocator locator)
    {
        var commands = new HandsCommands(Editor, locator, Hello.Capabilities, _log, keys: Hello.Keys);
        var server = new HandsPipeServer(HandsPipeName, commands.CreateRouter(), _log);
        commands.Notify = server.Notify;
        server.Connected += () => _ = commands.OnBrainConnectedAsync(_stop.Token);
        Editor.ActiveDocumentChanged += (path, version) =>
        {
            if (!CommitDiff.IsTemporaryFile(path)) server.Notify("workspace/activeFileChanged", new { filePath = path, version });
        };
        Editor.FocusBrainRequested += () => server.Notify(Editing.MutationTracker.FocusBrain, new { });
        Editor.AttachRequested += () => AttachRequested?.Invoke(this);
        _commands = commands;
        _server = server;
        _peer.Closed += () => _ = EndAsync();
        server.Start();
        _log($"{Hello.Identity.HostName} {Hello.Identity.HostVersion} (plugin {Hello.Identity.HandsVersion}) connected; serving Hands pipe '{HandsPipeName}'.");
        // Closed before the handler was attached: end now.
        if (!_peer.IsOpen) _ = EndAsync();
    }

    /// <summary>Ends the session: the app is told the editor is leaving, the plugin's connection closes.</summary>
    public Task CloseAsync() => EndAsync();

    private async Task EndAsync()
    {
        if (Interlocked.Exchange(ref _ended, 1) != 0) return;
        _stop.Cancel();
        try
        {
            if (_server != null) await _server.DetachAsync(DetachTimeout).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _log($"Closing the Hands pipe '{HandsPipeName}' failed: {ex.Message}");
        }
        _commands?.Dispose();
        _peer.Dispose();
        _log($"{Hello.Identity.HostName} disconnected; Hands pipe '{HandsPipeName}' closed.");
        try
        {
            Ended?.Invoke(this);
        }
        catch (Exception ex)
        {
            _log($"Handling the end of an editor session failed: {ex.Message}");
        }
    }

    internal static EditorHello ReadHello(JsonElement answer, EditorPathMapper paths)
    {
        if (answer.ValueKind != JsonValueKind.Object) throw new InvalidDataException("The editor's hello is not a JSON object.");
        string hostKind = RemoteEditorHost.String(answer, "hostKind") is { Length: > 0 } kind
            ? kind
            : throw new InvalidDataException("The editor's hello names no hostKind.");
        if (!BrainControlServerNames.IsBare(hostKind)) throw new InvalidDataException("The editor's hostKind may hold only letters, digits, '.', '_' and '-'.");

        // A pid from inside WSL means nothing to Windows: the window is then found by its title.
        int pid = paths == EditorPathMapper.Native ? RemoteEditorHost.Int(answer, "pid") ?? 0 : 0;
        var identity = new EditorIdentity(
            hostKind,
            RemoteEditorHost.String(answer, "hostName") ?? hostKind,
            RemoteEditorHost.String(answer, "hostVersion") ?? "",
            RemoteEditorHost.String(answer, "pluginVersion") ?? "",
            pid);
        var workspace = RemoteEditorHost.ReadWorkspace(RemoteEditorHost.Property(answer, "workspace"), paths);
        var caps = RemoteEditorHost.Property(answer, "capabilities");
        bool Cap(string name) => RemoteEditorHost.Property(caps, name).ValueKind == JsonValueKind.True;
        var capabilities = new HostCapabilities(
            Decorations: Cap("decorations"),
            DiffView: Cap("diffView"),
            ReliableSaveSignal: Cap("reliableSaveSignal"),
            ProblemsPush: Cap("problemsPush"),
            DiagnosticsForUnopenedFiles: Cap("diagnosticsForUnopenedFiles"),
            // Only automation windows of the editors that restart themselves offer it.
            WindowReload: false,
            ClipboardPaste: Cap("clipboardPaste"));
        string reason = RemoteEditorHost.String(answer, "reason") == EditorProtocol.ReasonCommand ? EditorProtocol.ReasonCommand : EditorProtocol.ReasonStartup;
        return new EditorHello(
            RemoteEditorHost.Int(answer, "protocolVersion") ?? 0,
            identity,
            workspace,
            capabilities,
            RemoteEditorHost.Property(answer, "reveal").ValueKind == JsonValueKind.True,
            reason,
            RemoteEditorHost.String(answer, "titleMarker"),
            ReadKeys(RemoteEditorHost.Property(answer, "keys")));
    }

    /// <summary>The editor's keys for the app's hints; null for anything but an object, and a key of the wrong kind left out.</summary>
    internal static EditorKeys? ReadKeys(JsonElement keys) =>
        keys.ValueKind == JsonValueKind.Object
            ? EditorKeys.From(RemoteEditorHost.String(keys, "paste"), RemoteEditorHost.String(keys, "save"), RemoteEditorHost.String(keys, "delete"))
            : null;
}

/// <summary>The rule for names that end up in a pipe name (as the control pipe's <c>brain/attach</c> checks them).</summary>
internal static class BrainControlServerNames
{
    public static bool IsBare(string name) =>
        name.Length > 0 && name.All(c => c is (>= 'a' and <= 'z') or (>= 'A' and <= 'Z') or (>= '0' and <= '9') or '.' or '_' or '-');
}
