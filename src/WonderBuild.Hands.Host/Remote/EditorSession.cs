using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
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
    EditorKeys? Keys = null,
    IReadOnlyList<string>? KnowledgeFiles = null)
{
    private static readonly IReadOnlyDictionary<string, JsonElement> NoSettings = new Dictionary<string, JsonElement>(StringComparer.Ordinal);

    /// <summary>
    /// The editor's own settings (hello's <c>settings</c>), by name; empty when it sends none. Read once per session: a
    /// changed setting applies at the next connection.
    /// </summary>
    public IReadOnlyDictionary<string, JsonElement> Settings { get; init; } = NoSettings;

    /// <summary>What the plugin offers beyond the Hands capabilities (hello's <c>capabilities</c>).</summary>
    public EditorFeatures Features { get; init; } = EditorFeatures.None;

    /// <summary>The solution the editor's C# support opens (VS Code's <c>dotnet.defaultSolution</c>); null when it names none.</summary>
    public string? DefaultSolution =>
        Settings.TryGetValue("defaultSolution", out var value) && value.ValueKind == JsonValueKind.String && value.GetString()!.Trim() is { Length: > 0 } solution
            ? solution
            : null;

    /// <summary>
    /// Saving the armed change's file marks it applied (VS Code's <c>wb.advanceOnSave</c>); true unless the editor says
    /// false. When off, only a save sent with <c>advance</c> does.
    /// </summary>
    public bool AdvanceOnSave => !(Settings.TryGetValue("advanceOnSave", out var value) && value.ValueKind == JsonValueKind.False);

    /// <summary>
    /// The languages (VS Code's language ids) whose pastes the editor formats (VS Code's <c>editor.formatOnPaste</c>);
    /// empty when the editor says nothing.
    /// </summary>
    public IReadOnlyCollection<string> FormatOnPasteLanguages =>
        Settings.TryGetValue("formatOnPasteLanguages", out var value) && value.ValueKind == JsonValueKind.Array
            ? new HashSet<string>(value.EnumerateArray().Where(v => v.ValueKind == JsonValueKind.String).Select(v => v.GetString()!), StringComparer.OrdinalIgnoreCase)
            : (IReadOnlyCollection<string>)Array.Empty<string>();
}

/// <summary>What a plugin offers beyond <see cref="IEditorHost"/> and the Hands capabilities, from hello's <c>capabilities</c>.</summary>
public sealed record EditorFeatures(bool WindowActivation = false, bool ArmedChange = false, bool ShowDiffs = false, bool Choose = false, bool OpenFolder = false,
    bool CloseDocument = false)
{
    public static EditorFeatures None { get; } = new();
}

/// <summary>
/// One connected editor plugin, served by a Hands host inside the app (docs/editor-protocol.md, Session start): the
/// handshake, a <see cref="RemoteEditorHost"/>, the Hands methods on top of it, and a Hands pipe of its own that the
/// app's Hands client connects to as it connects to any editor. Ends when the plugin disconnects: when it said it was
/// leaving first (<c>editor/leaving</c>), a connected app is told the editor left (<c>window/hostDetaching</c>), as when
/// an editor window closes; otherwise (a crash, a killed editor, an older plugin) the app's connection just drops, which
/// the app takes as lost.
/// </summary>
public sealed class EditorSession
{
    private static readonly TimeSpan HelloTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan DetachTimeout = TimeSpan.FromSeconds(2);
    private static int _sessions;

    private readonly JsonRpcPeer _peer;
    private readonly Action<string> _log;
    private readonly CancellationTokenSource _stop = new();
    // Written once by Serve, read on the peer's and the pipe's threads: Volatile.
    private HandsCommands? _commands;
    private HandsPipeServer? _server;
    private IWorkspaceChoiceStore? _workspaceChoices;
    private int _ended;
    // The plugin sent editor/leaving: its disconnect is on purpose. Written on the peer's read loop, before Closed.
    private volatile string? _leavingReason;

    // editor/attached and editor/detached go out one after another, in the order the app came and went.
    private readonly object _attachGate = new();
    private Task _attachNotices = Task.CompletedTask;

    private EditorSession(JsonRpcPeer peer, EditorHello hello, RemoteEditorHost editor, string pipeName, Action<string> log)
    {
        _peer = peer;
        Hello = hello;
        Editor = editor;
        HandsPipeName = pipeName;
        _log = log;
        _peer.Notified += OnPluginNotified;
    }

    /// <summary>The plugin said why it closes its connection (<c>editor/leaving</c>); null when it has not.</summary>
    public string? LeavingReason => _leavingReason;

    private void OnPluginNotified(string method, JsonElement parameters)
    {
        if (method != EditorProtocol.Leaving) return;
        string reason = parameters.ValueKind == JsonValueKind.Object && RemoteEditorHost.String(parameters, "reason") is { Length: > 0 } given
            ? given
            : EditorProtocol.LeavingDisconnect;
        _leavingReason = reason;
        _log($"{Hello.Identity.HostName} is leaving ({reason}).");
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
    /// <c>editor/hello</c>, with <paramref name="pipeToken"/> (the editor pipe's token file, <see cref="EditorPipeToken"/>)
    /// when given. Throws when the plugin does not answer in time or answers nonsense; the stream is then closed.
    /// </summary>
    public static async Task<EditorSession> StartAsync(
        Stream stream,
        EditorPathMapper paths,
        string? token,
        EditorAppInfo app,
        CoreLocator locator,
        Action<string>? log,
        CancellationToken cancellationToken,
        string? pipeName = null,
        string? pipeToken = null,
        bool begin = true)
    {
        var write = log ?? (_ => { });
        // The plugin's only request: close the app (from before the session serves, nothing is connected to close).
        // Set on this thread, read on the peer's: a box written and read with Volatile.
        var started = new StrongBox<EditorSession?>();
        var requests = new CommandRouter().Register(EditorProtocol.CloseApp, async (_, ct) =>
            Volatile.Read(ref started.Value) is { } s ? await s.CloseAppAsync(ct).ConfigureAwait(false) : CloseAnswer(EditorProtocol.CloseOutcomeNotAttached));
        // The plugin's notifications wait for the handlers: the editor host, the session and the Hands commands subscribe
        // only once the hello is answered, and the owner after this returns (Begin). An editor/attach or editor/leaving
        // sent right after the hello answer was dropped before.
        var peer = new JsonRpcPeer(stream, write, requests: requests) { HoldsNotifications = true };
        try
        {
            peer.Start();
            if (token != null) await peer.NotifyAsync(EditorProtocol.Auth, new { token }).ConfigureAwait(false);
            object helloParams = pipeToken == null
                ? new { appVersion = app.AppVersion, protocolVersion = EditorProtocol.Version, appPid = app.AppPid }
                : new { appVersion = app.AppVersion, protocolVersion = EditorProtocol.Version, appPid = app.AppPid, pipeToken };
            var answer = await peer.RequestAsync(EditorProtocol.Hello, helloParams, HelloTimeout, cancellationToken).ConfigureAwait(false);
            var hello = ReadHello(answer, paths);
            if (hello.ProtocolVersion != EditorProtocol.Version)
            {
                write($"The {hello.Identity.HostName} plugin speaks editor protocol {hello.ProtocolVersion}; the app speaks {EditorProtocol.Version}.");
            }

            var editor = new RemoteEditorHost(peer, hello.Identity, paths, hello.CanReveal, write, hello.Features);
            string name = pipeName ?? $"{PipeNames.Default}-{hello.Identity.HostKind}-{app.AppPid}-{Interlocked.Increment(ref _sessions)}";
            var session = new EditorSession(peer, hello, editor, name, write);
            session.Serve(locator, paths);
            Volatile.Write(ref started.Value, session);
            if (begin) session.Begin();
            return session;
        }
        catch
        {
            peer.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Where the user's per-workspace answers are kept (the app's workspace record); set by the app once the session
    /// runs, read when a question is asked. Null keeps them for this session only.
    /// </summary>
    public IWorkspaceChoiceStore? WorkspaceChoices
    {
        get => Volatile.Read(ref _workspaceChoices);
        set => Volatile.Write(ref _workspaceChoices, value);
    }

    private void Serve(CoreLocator locator, EditorPathMapper paths)
    {
        var commands = new HandsCommands(Editor, locator, Hello.Capabilities, _log, keys: Hello.Keys);
        HandsPipeServer? server = null;
        try
        {
            server = new HandsPipeServer(HandsPipeName, commands.CreateRouter(), _log);
            ServeWith(commands, server, paths);
        }
        catch
        {
            // Nothing serves: what was made for it goes now (the caller closes the plugin's connection).
            Interlocked.Exchange(ref _ended, 1);
            _stop.Cancel();
            server?.Dispose();
            commands.Dispose();
            throw;
        }
    }

    private void ServeWith(HandsCommands commands, HandsPipeServer server, EditorPathMapper paths)
    {
        // The plugin's own setting, as VS Code's wb.knowledgeFiles: read once, from the hello.
        if (Hello.KnowledgeFiles is { Count: > 0 } knowledgeFiles) commands.KnowledgeFiles = () => knowledgeFiles;
        // The editor's advance-on-save setting (hello's settings.advanceOnSave, true when absent).
        commands.Tracker.AdvanceOnSave = () => Hello.AdvanceOnSave;
        var formatOnPaste = Hello.FormatOnPasteLanguages;
        if (formatOnPaste.Count > 0) commands.Tracker.FormatsOnPaste = languageId => formatOnPaste.Contains(languageId);
        commands.Notify = server.Notify;
        server.Connected += () => _ = commands.OnBrainConnectedAsync(_stop.Token);
        // The plugin hears when the app's Hands client comes and goes (editor/attached, editor/detached).
        server.Connected += () => TellPlugin(EditorProtocol.Attached);
        server.Disconnected += () => TellPlugin(EditorProtocol.Detached);
        // The app attached: the outline starts building now, so its first task finds it ready (stopped with the session).
        server.Connected += () => _ = commands.WarmSymbolMapAsync(_stop.Token);
        // The plugin's solution setting, as the app names paths (a WSL plugin's Linux path mapped like every other).
        string? defaultSolution = DefaultSolutionFor(Hello.DefaultSolution, paths, _log);
        // VS Code Hands' per-window workspace rules: language-index check, repository-subfolder opt-in, harness notice.
        var workspaceRules = EditorWorkspaceRules.Attach(commands, Editor, () => WorkspaceChoices, () => defaultSolution,
            server.Notify, _log, _stop.Token, canChoose: Hello.Features.Choose);
        server.Connected += workspaceRules.OnAppConnected;
        Editor.ActiveDocumentChanged += (path, version) =>
        {
            if (!CommitDiff.IsTemporaryFile(path)) server.Notify("workspace/activeFileChanged", new { filePath = path, version });
        };
        Editor.FocusBrainRequested += () => server.Notify(Editing.MutationTracker.FocusBrain, new { });
        Editor.AttachRequested += () => AttachRequested?.Invoke(this);
        Volatile.Write(ref _commands, commands);
        Volatile.Write(ref _server, server);
        // Closed before this: raised at Begin, after the notifications read before it (editor/leaving among them).
        _peer.Closed += () => _ = EndAsync(appInitiated: false);
        server.Start();
        _log($"{Hello.Identity.HostName} {Hello.Identity.HostVersion} (plugin {Hello.Identity.HandsVersion}) connected; serving Hands pipe '{HandsPipeName}'.");
    }

    /// <summary>
    /// Hands the plugin's notifications to the session, in order, from those it sent right after the hello answer on;
    /// a disconnect that came meanwhile ends the session after them. <see cref="StartAsync"/> begins at once unless
    /// told not to: an owner that subscribes to <see cref="AttachRequested"/> and <see cref="Ended"/> first, then begins,
    /// hears an editor/attach sent at once. Later calls do nothing; a session that ends without it begins as it ends.
    /// </summary>
    public void Begin() => _peer.Release();

    /// <summary>
    /// The plugin's <c>window/closeBrain</c>: when the app is connected to this session, it is asked to close as an
    /// editor's Close asks it in the Hands protocol (<see cref="Brain.CloseRequest"/>), and the outcome goes back.
    /// </summary>
    private async Task<object?> CloseAppAsync(CancellationToken ct)
    {
        if (Volatile.Read(ref _server) is not { IsConnected: true } server || Volatile.Read(ref _commands) is not { } commands) return CloseAnswer(EditorProtocol.CloseOutcomeNotAttached);
        _log($"{Hello.Identity.HostName} asks the app to close.");
        var outcome = await commands.CloseRequests.AskAsync(
            () => server.Notify("window/closeBrain", new { }),
            () => server.IsConnected,
            Brain.CloseRequest.AnswerTimeout,
            ct).ConfigureAwait(false);
        return CloseAnswer(outcome switch
        {
            Brain.CloseOutcome.Closing => EditorProtocol.CloseOutcomeClosing,
            Brain.CloseOutcome.Cancelled => EditorProtocol.CloseOutcomeCancelled,
            _ => EditorProtocol.CloseOutcomeNoAnswer,
        });
    }

    private static object CloseAnswer(string outcome) => new { outcome };

    /// <summary>
    /// A notification without parameters (<c>{}</c>) to the plugin, after the ones queued before it; dropped once the plugin is gone.
    /// A plugin that does not know it ignores it.
    /// </summary>
    private void TellPlugin(string method)
    {
        lock (_attachGate)
        {
            _attachNotices = _attachNotices.ContinueWith(async _ =>
            {
                try
                {
                    await _peer.NotifyAsync(method, new { }).ConfigureAwait(false);
                }
                catch (IOException)
                {
                    // The plugin is gone (logged by the peer).
                }
            }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default).Unwrap();
        }
    }

    /// <summary>
    /// The plugin's <c>defaultSolution</c> as the app names it: a WSL plugin's Linux path mapped as its other paths are,
    /// a relative one kept (it is read against the workspace folder, already mapped). Null for a path the mapper cannot
    /// take, or one rooted otherwise from a plugin whose paths are not the app's (a Windows or UNC path from WSL would
    /// reach the app's file access as it is).
    /// </summary>
    internal static string? DefaultSolutionFor(string? setting, EditorPathMapper paths, Action<string> log)
    {
        if (setting == null || paths == EditorPathMapper.Native || setting == "disable") return setting;
        if (setting.StartsWith("/", StringComparison.Ordinal))
        {
            try
            {
                return paths.ToApp(setting);
            }
            catch (InvalidDataException ex)
            {
                log($"The editor's defaultSolution is ignored: {ex.Message}");
                return null;
            }
        }
        // A leading backslash too: a UNC path (\\server\share) is not rooted for .NET on Linux and macOS.
        if (Path.IsPathRooted(setting) || setting.Contains(':') || setting.StartsWith('\\'))
        {
            log($"The editor's defaultSolution '{setting}' is not a path of the {paths} editor; ignored.");
            return null;
        }
        return setting;
    }

    /// <summary>Ends the session (the app closes): the app is told the editor is leaving, the plugin's connection closes.</summary>
    public Task CloseAsync() => EndAsync(appInitiated: true);

    /// <param name="appInitiated">
    /// The app ends it (<see cref="CloseAsync"/>): the app is told, as always. Otherwise the plugin disconnected, and the
    /// app is told the editor left only when the plugin said so (<c>editor/leaving</c>); without it the app's connection
    /// just drops, which the app takes as a lost connection.
    /// </param>
    private async Task EndAsync(bool appInitiated)
    {
        if (Interlocked.Exchange(ref _ended, 1) != 0) return;
        _stop.Cancel();
        string? leaving = _leavingReason;
        bool detach = appInitiated || leaving != null;
        try
        {
            if (Volatile.Read(ref _server) is { } server)
            {
                if (detach)
                {
                    await server.DetachAsync(DetachTimeout).ConfigureAwait(false);
                }
                else
                {
                    // Dropped without notice, as a crashed editor window's pipe would.
                    server.Dispose();
                }
            }
        }
        catch (Exception ex)
        {
            _log($"Closing the Hands pipe '{HandsPipeName}' failed: {ex.Message}");
        }
        Volatile.Read(ref _commands)?.Dispose();
        _peer.Dispose();
        _log(appInitiated ? $"{Hello.Identity.HostName} session closed; Hands pipe '{HandsPipeName}' closed."
            : leaving != null ? $"{Hello.Identity.HostName} left ({leaving}); Hands pipe '{HandsPipeName}' closed."
            : $"{Hello.Identity.HostName} disconnected without saying it was leaving; Hands pipe '{HandsPipeName}' closed (the app sees a lost connection).");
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
            ReadKeys(RemoteEditorHost.Property(answer, "keys")),
            ReadKnowledgeFiles(RemoteEditorHost.Property(answer, "knowledgeFiles")))
        {
            Settings = ReadSettings(RemoteEditorHost.Property(answer, "settings")),
            Features = new EditorFeatures(
                WindowActivation: Cap(EditorProtocol.CapabilityWindowActivation),
                ArmedChange: Cap(EditorProtocol.CapabilityArmedChange),
                ShowDiffs: Cap(EditorProtocol.CapabilityShowDiffs),
                Choose: Cap(EditorProtocol.CapabilityChoose),
                OpenFolder: Cap(EditorProtocol.CapabilityOpenFolder),
                CloseDocument: Cap(EditorProtocol.CapabilityCloseDocument)),
        };
    }

    /// <summary>The editor's settings by name, each value as sent; empty for anything but an object.</summary>
    internal static IReadOnlyDictionary<string, JsonElement> ReadSettings(JsonElement settings)
    {
        var read = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        if (settings.ValueKind != JsonValueKind.Object) return read;
        foreach (var setting in settings.EnumerateObject()) read[setting.Name] = setting.Value.Clone();
        return read;
    }

    /// <summary>
    /// More knowledge files, relative to the workspace folder; null when the plugin sends none. A path that leads out of
    /// the folder is refused when the files are read (WorkspaceKnowledge).
    /// </summary>
    internal static IReadOnlyList<string>? ReadKnowledgeFiles(JsonElement files)
    {
        if (files.ValueKind != JsonValueKind.Array) return null;
        var list = files.EnumerateArray()
            .Where(f => f.ValueKind == JsonValueKind.String)
            .Select(f => f.GetString()!.Trim())
            .Where(f => f.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .ToList();
        return list.Count > 0 ? list : null;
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
