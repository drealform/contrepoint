using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using WonderBuild.Core.Ipc;
using WonderBuild.Hands.Host.Brain;
using WonderBuild.Hands.Host.Editor;
using WonderBuild.Hands.Host.Rpc;
using WonderBuild.Hands.Host.Workspace;

namespace WonderBuild.Hands.Host.Remote;

/// <summary>
/// The editor's side of one editor-protocol connection (docs/editor-protocol.md) for an editor written in .NET (Visual
/// Studio): answers the app's requests from an <see cref="IEditorHost"/> and sends its events as notifications, as
/// contrepoint.nvim does from Neovim. The Hands host then runs inside the app (<see cref="EditorSession"/>, its mirror),
/// not in the editor. Paths are the editor's own (native Windows paths); nothing is mapped here.
/// </summary>
public sealed class EditorPluginConnection : IDisposable
{
    /// <summary>How often at most an unwatched file's change, or a problems change, is reported (the protocol's 300 ms).</summary>
    public static readonly TimeSpan DefaultQuietInterval = TimeSpan.FromMilliseconds(300);

    private static readonly TimeSpan CloseAppTimeout = CloseRequest.AnswerTimeout + TimeSpan.FromSeconds(5);

    private static readonly StringComparer PathComparer =
        RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    private readonly IEditorHost _editor;
    private readonly HostCapabilities _capabilities;
    private readonly Func<IReadOnlyList<string>>? _knowledgeFiles;
    private readonly Func<bool, CancellationToken, Task<object>>? _reloadWindow;
    private readonly Func<CancellationToken, Task<IReadOnlyDictionary<string, object?>?>>? _settings;
    private readonly string? _pipeToken;
    private readonly Action<string> _log;
    private readonly TimeSpan _quiet;
    private readonly JsonRpcPeer _peer;
    private readonly TaskCompletionSource<EditorAppInfo> _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly object _gate = new();
    private readonly Dictionary<string, int> _quietChanges = new(PathComparer);
    private HashSet<string> _watched = new(PathComparer);
    private bool _problemsPending;

    /// <summary>The app's hello, answered but maybe not yet written: <see cref="Ready"/> completes once it is.</summary>
    private EditorAppInfo? _helloFrom;
    private int _disposed;

    private EditorPluginConnection(Stream stream, IEditorHost editor, HostCapabilities capabilities, string reason, Action<string> log, TimeSpan quiet,
        Func<IReadOnlyList<string>>? knowledgeFiles, Func<bool, CancellationToken, Task<object>>? reloadWindow,
        Func<CancellationToken, Task<IReadOnlyDictionary<string, object?>?>>? settings, string? pipeToken)
    {
        _editor = editor;
        // window/reload is offered exactly when it is answered.
        _capabilities = capabilities with { WindowReload = reloadWindow != null };
        _knowledgeFiles = knowledgeFiles;
        _reloadWindow = reloadWindow;
        _settings = settings;
        _pipeToken = pipeToken;
        Reason = reason;
        _log = log;
        _quiet = quiet;
        _peer = new JsonRpcPeer(stream, log, requests: CreateRouter());
        // Before anything is read: nothing is handled ahead of the app's hello with the pipe's token.
        if (_pipeToken != null) _peer.Admit = Admit;
        _peer.Closed += OnClosed;
        _peer.Answered += OnAnswered;
    }

    /// <summary>Why this connection was made: <see cref="EditorProtocol.ReasonStartup"/> or <see cref="EditorProtocol.ReasonCommand"/>.</summary>
    public string Reason { get; }

    /// <summary>Completes once the app's <c>editor/hello</c> was answered; fails when the connection ends first.</summary>
    public Task<EditorAppInfo> Ready => _ready.Task;

    /// <summary>The app, once it said hello.</summary>
    public EditorAppInfo? App => _ready.Task.Status == TaskStatus.RanToCompletion ? _ready.Task.Result : null;

    /// <summary>The workspace the hello announced: the app keeps it for this connection.</summary>
    public EditorWorkspace? AnnouncedWorkspace { get; private set; }

    public bool IsOpen => _peer.IsOpen;

    /// <summary>The connection ended. Raised once.</summary>
    public event Action<EditorPluginConnection>? Closed;

    /// <summary>
    /// Starts serving a connected stream: the app sends <c>editor/hello</c> first, answered with
    /// <paramref name="reason"/>; the editor's events go out once it has.
    /// </summary>
    /// <param name="knowledgeFiles">More knowledge files from the editor's settings, relative to the workspace, sent in the hello.</param>
    /// <param name="reloadWindow">Restarts the editor window (<c>window/reload</c>; test windows only): takes discardUnsaved, answers { scheduled, discarded }.</param>
    /// <param name="settings">The editor's own settings, sent in the hello (<c>settings</c>, e.g. <c>defaultSolution</c>).</param>
    /// <param name="pipeToken">
    /// The token in the editor pipe's token file (<see cref="EditorPipeToken"/>; null: no check, as off Windows): the
    /// first line must then be the app's hello carrying it, else the connection closes unanswered and <see cref="Ready"/>
    /// fails with <see cref="EditorPipeTokenException"/>.
    /// </param>
    public static EditorPluginConnection Start(Stream stream, IEditorHost editor, HostCapabilities capabilities, string reason,
        Action<string>? log = null, TimeSpan? quietInterval = null,
        Func<IReadOnlyList<string>>? knowledgeFiles = null, Func<bool, CancellationToken, Task<object>>? reloadWindow = null,
        Func<CancellationToken, Task<IReadOnlyDictionary<string, object?>?>>? settings = null, string? pipeToken = null)
    {
        var connection = new EditorPluginConnection(stream, editor, capabilities, reason, log ?? (_ => { }), quietInterval ?? DefaultQuietInterval,
            knowledgeFiles, reloadWindow, settings, pipeToken);
        connection.Subscribe();
        connection._peer.Start();
        return connection;
    }

    /// <summary>Asks the app to come to the front (<c>window/focusBrain</c>); it does so when it works with this editor.</summary>
    public Task FocusAppAsync() => _peer.NotifyAsync(EditorProtocol.FocusBrain, new { });

    /// <summary>The user ran a Contrepoint command (<c>editor/attach</c>): the app connects to this editor, asking first when it is on another workspace.</summary>
    public Task AttachAsync() => _peer.NotifyAsync(EditorProtocol.Attach, new { reason = EditorProtocol.ReasonCommand });

    /// <summary>
    /// Asks the app to close (<c>window/closeBrain</c>). Null when the app does not work with this editor (nothing was
    /// asked) or is too old to be asked; a connection that drops before the answer counts as closing.
    /// </summary>
    public async Task<CloseOutcome?> CloseAppAsync(CancellationToken ct)
    {
        try
        {
            var answer = await _peer.RequestAsync(EditorProtocol.CloseApp, new { }, CloseAppTimeout, ct).ConfigureAwait(false);
            return JsonString(answer, "outcome") switch
            {
                EditorProtocol.CloseOutcomeClosing => CloseOutcome.Closing,
                EditorProtocol.CloseOutcomeCancelled => CloseOutcome.Cancelled,
                EditorProtocol.CloseOutcomeNoAnswer => CloseOutcome.NoAnswer,
                _ => null,
            };
        }
        catch (RpcException ex) when (ex.Code == RpcException.MethodNotFound)
        {
            _log("The app is too old to be closed from the editor.");
            return null;
        }
        catch (IOException)
        {
            // The app went before it answered: it closed.
            return CloseOutcome.Closing;
        }
        catch (TimeoutException)
        {
            return CloseOutcome.NoAnswer;
        }
    }

    /// <summary>How long a leave waits for its <c>editor/leaving</c> to be written before the connection closes anyway.</summary>
    public static readonly TimeSpan LeaveTimeout = TimeSpan.FromSeconds(1);

    /// <summary>
    /// Ends the connection on purpose: <c>editor/leaving</c> <c>{ reason }</c> first (an <see cref="EditorProtocol"/>
    /// <c>Leaving*</c> reason), so the app knows the editor left and was not lost, then the connection closes. Best effort:
    /// a notice not written within <see cref="LeaveTimeout"/>, or a connection whose hello is not answered yet, just
    /// closes, which the app takes as a lost connection.
    /// </summary>
    public async Task LeaveAsync(string reason)
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        if (Live)
        {
            try
            {
                var sent = _peer.NotifyAsync(EditorProtocol.Leaving, new { reason });
                if (await Task.WhenAny(sent, Task.Delay(LeaveTimeout)).ConfigureAwait(false) == sent) await sent.ConfigureAwait(false);
                else _ = sent.ContinueWith(t => _ = t.Exception, TaskScheduler.Default);
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException)
            {
                // Gone already: it closes below all the same.
            }
        }
        Dispose();
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        Unsubscribe();
        _peer.Dispose();
    }

    /// <summary>The hello's answer is out: from now on the app has a session, so events and commands may follow.</summary>
    private void OnAnswered(string method)
    {
        if (method == EditorProtocol.Hello && Volatile.Read(ref _helloFrom) is { } app) _ready.TrySetResult(app);
    }

    private void OnClosed()
    {
        Unsubscribe();
        _ready.TrySetException(new IOException("The app disconnected before its hello."));
        _ = _ready.Task.Exception; // observed: nobody may be waiting
        try
        {
            Closed?.Invoke(this);
        }
        catch (Exception ex)
        {
            _log($"Handling the app's disconnect failed: {ex.Message}");
        }
    }

    // --- Requests (app -> editor) ---

    private CommandRouter CreateRouter()
    {
        var router = CreateEditorRouter();
        if (_reloadWindow is { } reload)
        {
            router.Register(EditorProtocol.ReloadWindow, async (p, ct) => await reload(p.OptionalBool("discardUnsaved"), ct).ConfigureAwait(false));
        }
        if (_editor is IEditorChoice chooser)
        {
            // editor/choose is offered (hello) exactly when it is answered.
            router.Register(EditorProtocol.Choose, async (p, ct) =>
                await chooser.ChooseAsync(p.RequireString("question"), p.RequireStringArray("options"), ct).ConfigureAwait(false));
        }
        if (_editor is IEditorOpenFolder { CanOpenFolder: true } opener)
        {
            // editor/openFolder likewise: offered exactly when it is answered.
            router.Register(EditorProtocol.OpenFolder, async (p, ct) =>
                await opener.OpenFolderAsync(p.RequireString("path"), ct).ConfigureAwait(false));
        }
        if (_editor is IEditorCloseDocument { CanCloseDocument: true } closer)
        {
            // editor/closeDocument likewise. Only the unmodified close exists: anything else is refused, never a close.
            router.Register(EditorProtocol.CloseDocument, async (p, ct) =>
            {
                if (!p.OptionalBool("onlyIfUnmodified")) throw RpcException.MissingParameter("onlyIfUnmodified");
                var outcome = await closer.CloseDocumentIfUnmodifiedAsync(p.RequireString("filePath"), ct).ConfigureAwait(false);
                return outcome switch
                {
                    CloseDocumentOutcome.Closed => new { closed = true },
                    CloseDocumentOutcome.Unsaved => new { closed = false, reason = EditorProtocol.CloseReasonUnsaved },
                    CloseDocumentOutcome.NotOpen => new { closed = false, reason = EditorProtocol.CloseReasonNotOpen },
                    _ => (object)new { closed = false },
                };
            });
        }
        return router;
    }

    private CommandRouter CreateEditorRouter() => new CommandRouter()
        .Register(EditorProtocol.Hello, HelloAsync)
        .Register(EditorProtocol.GetWorkspace, async (_, ct) => Workspace(await _editor.GetWorkspaceAsync(ct).ConfigureAwait(false)))
        .Register(EditorProtocol.GetOpenDocument, async (p, ct) => Document(await _editor.GetOpenDocumentAsync(p.RequireString("filePath"), ct).ConfigureAwait(false)))
        .Register(EditorProtocol.IsOpen, async (p, ct) => await _editor.IsOpenInEditorAsync(p.RequireString("filePath"), ct).ConfigureAwait(false))
        .Register(EditorProtocol.GetActiveEditor, async (_, ct) =>
        {
            var active = await _editor.GetActiveEditorAsync(ct).ConfigureAwait(false);
            return active == null ? null : new
            {
                document = Document(active.Document),
                cursor = Position(active.Cursor),
                selectedText = active.SelectedText,
                lineCount = active.LineCount,
            };
        })
        .Register(EditorProtocol.ShowDocument, async (p, ct) => Document(await _editor.ShowDocumentAsync(p.RequireString("filePath"), ct).ConfigureAwait(false)))
        .Register(EditorProtocol.Select, async (p, ct) =>
        {
            await _editor.SelectAsync(p.RequireString("filePath"), RequireRange(p, "range"), ct).ConfigureAwait(false);
            return null;
        })
        .Register(EditorProtocol.GetDirtyFiles, async (_, ct) => await _editor.GetDirtyFilesAsync(ct).ConfigureAwait(false))
        .Register(EditorProtocol.SaveAll, async (_, ct) => await _editor.SaveAllAsync(ct).ConfigureAwait(false))
        .Register(EditorProtocol.ApplyEdit, async (p, ct) =>
            await _editor.ApplyEditAsync(p.RequireString("filePath"), RequireRange(p, "range"), p.OptionalString("text") ?? "",
                Int(p, "expectedVersion") ?? throw RpcException.MissingParameter("expectedVersion"), ct).ConfigureAwait(false))
        .Register(EditorProtocol.SaveDocument, async (p, ct) =>
            await _editor.SaveDocumentAsync(p.RequireString("filePath"), Int(p, "expectedVersion"), ct).ConfigureAwait(false))
        .Register(EditorProtocol.ReloadFromDisk, async (p, ct) =>
            await _editor.ReloadFromDiskAsync(p.RequireString("filePath"), Int(p, "expectedVersion"), ct).ConfigureAwait(false))
        .Register(EditorProtocol.ReplaceSelection, async (p, ct) => await _editor.ReplaceSelectionAsync(p.OptionalString("text") ?? "", ct).ConfigureAwait(false))
        .Register(EditorProtocol.SetHighlight, async (p, ct) =>
        {
            TextRange? range = p.Get("range") is { ValueKind: JsonValueKind.Object } r ? ReadRange(r) : null;
            var kind = p.OptionalString("kind") == "delete" ? HighlightKind.Delete : HighlightKind.Change;
            await _editor.SetHighlightAsync(p.RequireString("filePath"), range, kind, ct).ConfigureAwait(false);
            return null;
        })
        .Register(EditorProtocol.ClearHighlights, async (_, ct) =>
        {
            await _editor.ClearHighlightsAsync(ct).ConfigureAwait(false);
            return null;
        })
        .Register(EditorProtocol.SetClipboard, async (p, ct) =>
        {
            await _editor.SetClipboardTextAsync(p.OptionalString("text") ?? "", ct).ConfigureAwait(false);
            return null;
        })
        .Register(EditorProtocol.ShowMessage, async (p, ct) =>
        {
            await _editor.ShowMessageAsync(p.OptionalString("message") ?? "", p.OptionalBool("isWarning"), ct).ConfigureAwait(false);
            return null;
        })
        .Register(EditorProtocol.Confirm, async (p, ct) =>
            await _editor.ConfirmAsync(p.RequireString("question"), p.OptionalString("confirmLabel") ?? "OK", p.OptionalString("declineLabel") ?? "Cancel", ct).ConfigureAwait(false))
        .Register(EditorProtocol.MoveToTrash, async (p, ct) => await _editor.MoveToTrashAsync(p.RequireString("filePath"), ct).ConfigureAwait(false))
        .Register(EditorProtocol.GetDocumentSymbols, async (p, ct) =>
        {
            var symbols = await _editor.GetDocumentSymbolsAsync(p.RequireString("filePath"), ct).ConfigureAwait(false);
            return symbols?.Select(Symbol).ToList();
        })
        .Register(EditorProtocol.FindReferences, async (p, ct) =>
            Sites(await _editor.FindReferencesAsync(p.RequireString("symbol"), Int(p, "maxSites") ?? 50, ct).ConfigureAwait(false)))
        .Register(EditorProtocol.FindReferencesInFile, async (p, ct) =>
            Sites(await _editor.FindReferencesInFileAsync(p.RequireString("filePath"), p.RequireString("symbolPath"), Int(p, "maxSites") ?? 50, ct).ConfigureAwait(false)))
        .Register(EditorProtocol.GetProblems, async (_, ct) => Diagnostics(await _editor.GetProblemsAsync(ct).ConfigureAwait(false)))
        .Register(EditorProtocol.GetFileDiagnostics, async (p, ct) => Diagnostics(await _editor.GetFileDiagnosticsAsync(p.RequireString("filePath"), ct).ConfigureAwait(false)))
        .Register(EditorProtocol.FindDeclarationFiles, async (p, ct) => await _editor.FindDeclarationFilesAsync(p.RequireString("name"), ct).ConfigureAwait(false))
        .Register(EditorProtocol.ShowDiff, async (p, ct) =>
        {
            await _editor.ShowDiffAsync(p.RequireString("leftPath"), p.RequireString("rightPath"), p.OptionalString("title") ?? "",
                p.OptionalString("leftLabel") ?? "", p.OptionalString("rightLabel") ?? "", ct).ConfigureAwait(false);
            return null;
        })
        .Register(EditorProtocol.WatchDocuments, p =>
        {
            // An empty list watches none (RequireStringArray would refuse it).
            var paths = p.Get("filePaths") is { ValueKind: JsonValueKind.Array } list
                ? list.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String).Select(e => e.GetString()!).Where(f => f.Length > 0)
                : Enumerable.Empty<string>();
            var watched = new HashSet<string>(paths, PathComparer);
            lock (_gate) _watched = watched;
            return null;
        });

    /// <summary>
    /// The peer's gate (<see cref="JsonRpcPeer.Admit"/>): before the app's hello with the pipe's token nothing is read,
    /// answered or handled, since whatever serves the pipe may be another user's program that took its name first. Any
    /// other first line (a request, a notification, a response, a line that is not JSON) closes the connection unanswered.
    /// </summary>
    private bool Admit(JsonElement? message)
    {
        string? method = null;
        bool request = false;
        string? given = null;
        if (message is { } m)
        {
            method = m.TryGetProperty("method", out var name) && name.ValueKind == JsonValueKind.String ? name.GetString() : null;
            request = m.TryGetProperty("id", out var id) && id.ValueKind is not JsonValueKind.Null;
            if (m.TryGetProperty("params", out var p) && p.ValueKind == JsonValueKind.Object
                && p.TryGetProperty(EditorPipeToken.HelloParam, out var token) && token.ValueKind == JsonValueKind.String)
            {
                given = token.GetString();
            }
        }
        bool hello = method == EditorProtocol.Hello && request;
        if (hello && EditorPipeToken.Matches(_pipeToken!, given)) return true;
        var refused = hello
            ? given == null
                ? new EditorPipeTokenException("its hello carries no token (an app older than this plugin)", appTooOld: true)
                : new EditorPipeTokenException("its hello does not carry the token of the app's token file")
            : new EditorPipeTokenException(message == null
                ? "its first line was not a JSON object"
                : $"it sent '{method ?? "an answer"}' before the app's hello");
        _ready.TrySetException(refused);
        _ = _ready.Task.Exception; // observed: nobody may be waiting
        return false;
    }

    private async Task<object?> HelloAsync(RpcParams p, CancellationToken ct)
    {
        int appProtocol = Int(p, "protocolVersion") ?? 0;
        var app = new EditorAppInfo(p.OptionalString("appVersion") ?? "", Int(p, "appPid") ?? 0);
        if (appProtocol != EditorProtocol.Version)
        {
            _log($"The app speaks editor protocol {appProtocol}; this editor speaks {EditorProtocol.Version}.");
        }
        var workspace = await _editor.GetWorkspaceAsync(ct).ConfigureAwait(false);
        var identity = _editor.Identity;
        var knowledgeFiles = _knowledgeFiles?.Invoke();
        var settings = await SettingsAsync(ct).ConfigureAwait(false);
        var answer = new
        {
            protocolVersion = EditorProtocol.Version,
            hostKind = identity.HostKind,
            hostName = identity.HostName,
            hostVersion = identity.HostVersion,
            pluginVersion = identity.HandsVersion,
            pid = identity.Pid,
            workspace = Workspace(workspace),
            capabilities = HelloCapabilities(),
            // The app raises the editor's own window by its process; there is no tab or pane to bring forward.
            reveal = false,
            reason = Reason,
            knowledgeFiles = knowledgeFiles is { Count: > 0 } ? knowledgeFiles : null,
            settings = settings is { Count: > 0 } ? settings : null,
        };
        AnnouncedWorkspace = workspace;
        // Ready (and the events) once the answer is written (OnAnswered): sent before it, the app would not know them.
        Volatile.Write(ref _helloFrom, app);
        return answer;
    }

    /// <summary>The editor's settings for the hello; none when they cannot be read (the hello goes without them).</summary>
    private async Task<IReadOnlyDictionary<string, object?>?> SettingsAsync(CancellationToken ct)
    {
        if (_settings == null) return null;
        try
        {
            return await _settings(ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _log($"Reading the editor's settings for the app failed: {ex.Message}");
            return null;
        }
    }

    /// <summary>The hello's capabilities: the Hands ones, plus <c>choose</c>, <c>openFolder</c> and <c>closeDocument</c> exactly when the editor can do them.</summary>
    private Dictionary<string, bool> HelloCapabilities()
    {
        var c = _capabilities;
        var caps = new Dictionary<string, bool>
        {
            ["decorations"] = c.Decorations,
            ["diffView"] = c.DiffView,
            ["reliableSaveSignal"] = c.ReliableSaveSignal,
            ["problemsPush"] = c.ProblemsPush,
            ["diagnosticsForUnopenedFiles"] = c.DiagnosticsForUnopenedFiles,
            ["windowReload"] = c.WindowReload,
            ["clipboardPaste"] = c.ClipboardPaste,
        };
        if (_editor is IEditorChoice) caps[EditorProtocol.CapabilityChoose] = true;
        if (_editor is IEditorOpenFolder { CanOpenFolder: true }) caps[EditorProtocol.CapabilityOpenFolder] = true;
        if (_editor is IEditorCloseDocument { CanCloseDocument: true }) caps[EditorProtocol.CapabilityCloseDocument] = true;
        return caps;
    }

    // --- Events (editor -> app) ---

    private void Subscribe()
    {
        _editor.ActiveDocumentChanged += OnActiveDocumentChanged;
        _editor.DocumentChanged += OnDocumentChanged;
        _editor.DocumentSaved += OnDocumentSaved;
        _editor.DocumentClosed += OnDocumentClosed;
        _editor.ProblemsChanged += OnProblemsChanged;
    }

    private void Unsubscribe()
    {
        _editor.ActiveDocumentChanged -= OnActiveDocumentChanged;
        _editor.DocumentChanged -= OnDocumentChanged;
        _editor.DocumentSaved -= OnDocumentSaved;
        _editor.DocumentClosed -= OnDocumentClosed;
        _editor.ProblemsChanged -= OnProblemsChanged;
    }

    /// <summary>Events go out only once the app has its session (after hello): before it, it would not know them.</summary>
    private bool Live => _ready.Task.Status == TaskStatus.RanToCompletion && _peer.IsOpen;

    private void OnActiveDocumentChanged(string path, int version)
    {
        if (Live) Send(EditorProtocol.ActiveDocumentChanged, new { filePath = path, version });
    }

    private void OnDocumentChanged(DocumentChange change)
    {
        if (!Live) return;
        bool watched;
        lock (_gate)
        {
            watched = _watched.Contains(change.FilePath);
            // A quiet change still pending from before the file was watched would follow the full ones with an older
            // version and no text: dropped, the full ones say more.
            if (watched) _quietChanges.Remove(change.FilePath);
        }
        if (watched)
        {
            // In full, at once and in order: the app follows an armed change through these.
            Send(EditorProtocol.DocumentChanged, new
            {
                filePath = change.FilePath,
                version = change.VersionAfter,
                edits = change.Edits.Select(e => new { range = Range(e.Range), text = e.Text }).ToList(),
                text = change.TextAfter(),
            });
            return;
        }

        // Other files: at most every quiet interval, without edits or text, so the app re-reads the unsaved files.
        lock (_gate)
        {
            bool scheduled = _quietChanges.ContainsKey(change.FilePath);
            _quietChanges[change.FilePath] = change.VersionAfter;
            if (scheduled) return;
        }
        _ = SendQuietChangeAsync(change.FilePath);
    }

    private async Task SendQuietChangeAsync(string path)
    {
        await Task.Delay(_quiet).ConfigureAwait(false);
        int version;
        lock (_gate)
        {
            if (!_quietChanges.TryGetValue(path, out version)) return;
            _quietChanges.Remove(path);
            // Watched meanwhile: its changes now go out in full, and the tracker must never read this one's empty text.
            if (_watched.Contains(path)) return;
        }
        if (Live) Send(EditorProtocol.DocumentChanged, new { filePath = path, version });
    }

    private void OnDocumentSaved(string path, string text)
    {
        if (Live) Send(EditorProtocol.DocumentSaved, new { filePath = path, text });
    }

    private void OnDocumentClosed(string path)
    {
        if (Live) Send(EditorProtocol.DocumentClosed, new { filePath = path });
    }

    private void OnProblemsChanged()
    {
        if (!Live) return;
        lock (_gate)
        {
            if (_problemsPending) return;
            _problemsPending = true;
        }
        _ = SendProblemsChangedAsync();
    }

    private async Task SendProblemsChangedAsync()
    {
        await Task.Delay(_quiet).ConfigureAwait(false);
        lock (_gate) _problemsPending = false;
        if (Live) Send(EditorProtocol.ProblemsChanged, new { });
    }

    /// <summary>
    /// Sends a notification; a failure is the connection's end, which <see cref="Closed"/> reports. Called in event order:
    /// the message is serialized and queued for the write lock before this returns, so notifications keep their order.
    /// </summary>
    private void Send(string method, object parameters)
    {
        Task sent;
        try
        {
            sent = _peer.NotifyAsync(method, parameters);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            return;
        }
        _ = sent.ContinueWith(t => _ = t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    // --- Shapes (docs/editor-protocol.md) ---

    private static object Workspace(EditorWorkspace workspace) => new { roots = workspace.Roots, name = workspace.Name };

    private static object? Document(OpenDocument? doc) => doc == null ? null : new
    {
        filePath = doc.FilePath,
        text = doc.Text,
        version = doc.Version,
        languageId = doc.LanguageId,
        isDirty = doc.IsDirty,
    };

    private static object Position(TextPosition p) => new { line = p.Line, character = p.Character };

    private static object Range(TextRange r) => new { start = Position(r.Start), end = Position(r.End) };

    /// <summary>
    /// The symbol and its children down to <see cref="CommandRouter.MaxSymbolLevels"/> levels (a symbol at that level
    /// keeps none), as the host cuts them anyway: the recursion here and the message's JSON depth stay bounded.
    /// </summary>
    private static object Symbol(DocumentSymbol s) => SymbolAt(s, 1);

    private static object SymbolAt(DocumentSymbol s, int level) => new
    {
        name = s.Name,
        detail = s.Detail,
        kind = s.Kind,
        range = Range(s.Range),
        selectionRange = Range(s.SelectionRange),
        children = level >= CommandRouter.MaxSymbolLevels || s.Children == null
            ? new List<object>()
            : s.Children.Select(c => SymbolAt(c, level + 1)).ToList(),
    };

    private static object? Sites(IReadOnlyList<ReferenceSite>? sites) =>
        sites?.Select(s => new { filePath = s.FilePath, line = s.Line }).ToList();

    private static object Diagnostics(IReadOnlyList<EditorDiagnostic> list) =>
        list.Select(d => new
        {
            filePath = d.FilePath,
            line = d.Line,
            column = d.Column,
            severity = d.Severity switch
            {
                DiagnosticSeverity.Error => "error",
                DiagnosticSeverity.Warning => "warning",
                _ => "information",
            },
            code = d.Code,
            message = d.Message,
        }).ToList();

    private static int? Int(RpcParams p, string name) =>
        p.Get(name) is { ValueKind: JsonValueKind.Number } n && n.TryGetInt32(out int i) ? i : null;

    private static TextRange RequireRange(RpcParams p, string name) =>
        p.Get(name) is { ValueKind: JsonValueKind.Object } r ? ReadRange(r) : throw RpcException.MissingParameter(name);

    private static TextRange ReadRange(JsonElement value) =>
        new(ReadPosition(JsonProperty(value, "start")), ReadPosition(JsonProperty(value, "end")));

    private static TextPosition ReadPosition(JsonElement value) =>
        new(JsonInt(value, "line") ?? 0, JsonInt(value, "character") ?? 0);

    private static JsonElement JsonProperty(JsonElement value, string name) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(name, out var property) ? property : default;

    private static string? JsonString(JsonElement value, string name) =>
        JsonProperty(value, name) is { ValueKind: JsonValueKind.String } s ? s.GetString() : null;

    private static int? JsonInt(JsonElement value, string name) =>
        JsonProperty(value, name) is { ValueKind: JsonValueKind.Number } n && n.TryGetInt32(out int i) ? i : null;
}
