using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using WonderBuild.Hands.Host.Editor;
using WonderBuild.Hands.Host.Remote;
using WonderBuild.Hands.Host.Workspace;

namespace WonderBuild.Hands.Host.Tests.Remote;

/// <summary>
/// The plugin side of the editor protocol in C#, for tests: answers the app's requests from a <see cref="FakeEditorHost"/>
/// and turns its events into notifications, as contrepoint.nvim does from Neovim. Paths go through
/// <see cref="ToPlugin"/>/<see cref="FromPlugin"/> so a test can play a WSL plugin.
/// </summary>
internal sealed class FakePlugin : IAsyncDisposable
{
    private readonly FakeEditorHost _editor;
    private readonly Stream _stream;
    private readonly StreamReader _reader;
    private readonly SemaphoreSlim _write = new(1, 1);
    private readonly Task _loop;

    public FakePlugin(FakeEditorHost editor, Stream stream, string? expectedToken = null)
    {
        _editor = editor;
        _stream = stream;
        ExpectedToken = expectedToken;
        _reader = new StreamReader(stream, new UTF8Encoding(false));
        _editor.ActiveDocumentChanged += (path, version) => Send(EditorProtocol.ActiveDocumentChanged, new JsonObject { ["filePath"] = ToPlugin(path), ["version"] = version });
        _editor.DocumentChanged += OnChanged;
        _editor.DocumentSaved += (path, text) => Send(EditorProtocol.DocumentSaved, new JsonObject { ["filePath"] = ToPlugin(path), ["text"] = text });
        _editor.DocumentClosed += path => Send(EditorProtocol.DocumentClosed, new JsonObject { ["filePath"] = ToPlugin(path) });
        _editor.ProblemsChanged += () => Send(EditorProtocol.ProblemsChanged, null);
        _loop = Task.Run(LoopAsync);
    }

    public string? ExpectedToken { get; }

    public Func<string, string> ToPlugin { get; init; } = p => p;

    public Func<string, string> FromPlugin { get; init; } = p => p;

    public string HostKind { get; init; } = "neovim";

    public string Reason { get; init; } = EditorProtocol.ReasonStartup;

    /// <summary>The files the app asked to watch, latest first.</summary>
    public ConcurrentQueue<string[]> WatchRequests { get; } = new();

    public ConcurrentQueue<string> Methods { get; } = new();

    /// <summary>Per showDocument and select request, whether it asked to leave the keyboard where it is.</summary>
    public ConcurrentQueue<(string Method, bool KeepFocus)> FocusRequests { get; } = new();

    public int Reveals;

    /// <summary>More hello capabilities (windowActivation, armedChange, showDiffs, choose), merged into the usual ones.</summary>
    public JsonObject? ExtraCapabilities { get; set; }

    /// <summary>The hello's <c>settings</c>; none when null.</summary>
    public JsonObject? Settings { get; set; }

    /// <summary>Files answered <c>{ notReady: true }</c> for symbols while this says so; asked with each request.</summary>
    public Func<string, bool>? SymbolsNotReady { get; set; }

    /// <summary>Notifications sent right after the hello answer, before anything else is read.</summary>
    public List<(string Method, JsonObject? Params)> AfterHello { get; } = new();

    /// <summary>Closes the connection right after the hello answer (and <see cref="AfterHello"/>).</summary>
    public bool DisconnectAfterHello { get; set; }

    /// <summary>Every getDocumentSymbols request, by path.</summary>
    public ConcurrentQueue<string> SymbolRequests { get; } = new();

    /// <summary>The params of each editor/reveal.</summary>
    public ConcurrentQueue<JsonObject> RevealParams { get; } = new();

    /// <summary>The params of each editor/showDiffs and editor/choose.</summary>
    public ConcurrentQueue<JsonObject> ShowDiffsParams { get; } = new();

    public ConcurrentQueue<JsonObject> ChooseParams { get; } = new();

    /// <summary>What editor/choose answers.</summary>
    public int? ChooseAnswer { get; set; }

    /// <summary>The params of each editor/openFolder.</summary>
    public ConcurrentQueue<JsonObject> OpenFolderParams { get; } = new();

    /// <summary>What editor/openFolder answers; when <see cref="OpenFolderCloses"/>, the plugin closes the connection instead.</summary>
    public bool OpenFolderAnswer { get; set; } = true;

    public bool OpenFolderCloses { get; set; }

    /// <summary>The params of each editor/closeDocument.</summary>
    public ConcurrentQueue<JsonObject> CloseDocumentParams { get; } = new();

    /// <summary>What editor/closeDocument answers.</summary>
    public JsonObject CloseDocumentAnswer { get; set; } = new() { ["closed"] = true };

    /// <summary>The app's notifications to the plugin, with their params (null when sent without or as null).</summary>
    public ConcurrentQueue<(string Method, JsonNode? Params)> AppNotifications { get; } = new();

    /// <summary>Raised after each notification from the app is queued in <see cref="AppNotifications"/>.</summary>
    public event Action<string>? AppNotified;

    /// <summary>Raised once a getFileDiagnostics answer is made (its noSource decided), with the file's path.</summary>
    public event Action<string>? FileDiagnosticsAnswered;

    public bool AuthFailed { get; private set; }

    /// <summary>The params of the app's <c>editor/hello</c>, once it came.</summary>
    public JsonObject? HelloParams { get; private set; }

    /// <summary>A plugin on the far end of a loopback TCP connection: (plugin, the app's stream).</summary>
    public static async Task<(FakePlugin Plugin, Stream AppSide)> ConnectAsync(FakeEditorHost editor, string? token = null,
        Func<string, string>? toPlugin = null, Func<string, string>? fromPlugin = null, string reason = EditorProtocol.ReasonStartup)
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var accept = listener.AcceptTcpClientAsync();
        var app = new TcpClient();
        await app.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port);
        var plugin = await accept;
        listener.Stop();
        var fake = new FakePlugin(editor, plugin.GetStream(), token)
        {
            ToPlugin = toPlugin ?? (p => p),
            FromPlugin = fromPlugin ?? (p => p),
            Reason = reason,
        };
        return (fake, app.GetStream());
    }

    public void Notify(string method, JsonObject? parameters = null) => Send(method, parameters);

    public async ValueTask DisposeAsync()
    {
        _stream.Dispose();
        try { await _loop; } catch { /* closed */ }
    }

    private void OnChanged(DocumentChange change)
    {
        var edits = new JsonArray();
        foreach (var edit in change.Edits) edits.Add(new JsonObject { ["range"] = Range(edit.Range), ["text"] = edit.Text });
        Send(EditorProtocol.DocumentChanged, new JsonObject
        {
            ["filePath"] = ToPlugin(change.FilePath),
            ["version"] = change.VersionAfter,
            ["edits"] = edits,
            ["text"] = change.TextAfter(),
        });
    }

    private async Task LoopAsync()
    {
        bool authed = ExpectedToken == null;
        try
        {
            while (await _reader.ReadLineAsync() is { } line)
            {
                var message = JsonNode.Parse(line)!.AsObject();
                string method = message["method"]!.GetValue<string>();
                Methods.Enqueue(method);
                var p = message["params"] as JsonObject ?? new JsonObject();
                if (method == EditorProtocol.Auth)
                {
                    authed = p["token"]?.GetValue<string>() == ExpectedToken;
                    if (!authed)
                    {
                        AuthFailed = true;
                        _stream.Dispose();
                        return;
                    }
                    continue;
                }
                if (!authed)
                {
                    AuthFailed = true;
                    _stream.Dispose();
                    return;
                }
                if (message["id"] is not { } id)
                {
                    AppNotifications.Enqueue((method, message["params"]?.DeepClone()));
                    AppNotified?.Invoke(method);
                    continue;
                }
                JsonNode? result;
                try
                {
                    result = await AnswerAsync(method, p);
                }
                catch (NotSupportedException)
                {
                    await WriteAsync(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id.DeepClone(), ["error"] = new JsonObject { ["code"] = -32601, ["message"] = "Method not found" } });
                    continue;
                }
                await WriteAsync(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id.DeepClone(), ["result"] = result });
                if (method != EditorProtocol.Hello) continue;
                foreach (var (notification, parameters) in AfterHello)
                {
                    var sent = new JsonObject { ["jsonrpc"] = "2.0", ["method"] = notification };
                    if (parameters != null) sent["params"] = parameters.DeepClone();
                    await WriteAsync(sent);
                }
                if (DisconnectAfterHello)
                {
                    _stream.Dispose();
                    return;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            // Closed.
        }
    }

    private async Task<JsonNode?> AnswerAsync(string method, JsonObject p)
    {
        var ct = CancellationToken.None;
        string Path(string name = "filePath") => FromPlugin(p[name]!.GetValue<string>());
        if (method is EditorProtocol.ShowDocument or EditorProtocol.Select) FocusRequests.Enqueue((method, p["keepFocus"]?.GetValue<bool>() ?? false));
        switch (method)
        {
            case EditorProtocol.Hello:
                HelloParams = (JsonObject)p.DeepClone();
                var workspace = await _editor.GetWorkspaceAsync(ct);
                var capabilities = new JsonObject
                {
                    ["decorations"] = true, ["diffView"] = true, ["reliableSaveSignal"] = true, ["problemsPush"] = true,
                    ["diagnosticsForUnopenedFiles"] = false, ["windowReload"] = true, ["clipboardPaste"] = true,
                };
                foreach (var extra in ExtraCapabilities ?? new JsonObject()) capabilities[extra.Key] = extra.Value?.DeepClone();
                var hello = new JsonObject
                {
                    ["protocolVersion"] = EditorProtocol.Version,
                    ["hostKind"] = HostKind,
                    ["hostName"] = "Neovim",
                    ["hostVersion"] = "0.11.6",
                    ["pluginVersion"] = "0.1.0",
                    ["pid"] = 4321,
                    ["workspace"] = Workspace(workspace),
                    ["capabilities"] = capabilities,
                    ["reveal"] = true,
                    ["reason"] = Reason,
                    ["titleMarker"] = "[Contrepoint:fake]",
                    ["keys"] = new JsonObject { ["paste"] = "p", ["save"] = ":w" },
                };
                if (Settings != null) hello["settings"] = Settings.DeepClone();
                return hello;
            case EditorProtocol.GetWorkspace: return Workspace(await _editor.GetWorkspaceAsync(ct));
            case EditorProtocol.GetOpenDocument: return Document(await _editor.GetOpenDocumentAsync(Path(), ct));
            case EditorProtocol.IsOpen: return await _editor.IsOpenInEditorAsync(Path(), ct);
            case EditorProtocol.GetActiveEditor:
                var active = await _editor.GetActiveEditorAsync(ct);
                return active == null ? null : new JsonObject
                {
                    ["document"] = Document(active.Document),
                    ["cursor"] = Position(active.Cursor),
                    ["selectedText"] = active.SelectedText,
                    ["lineCount"] = active.LineCount,
                };
            case EditorProtocol.ShowDocument: return Document(await _editor.ShowDocumentAsync(Path(), ct));
            case EditorProtocol.Select: await _editor.SelectAsync(Path(), ReadRange(p["range"]!), ct); return null;
            case EditorProtocol.GetDirtyFiles: return Paths(await _editor.GetDirtyFilesAsync(ct));
            case EditorProtocol.SaveAll: return await _editor.SaveAllAsync(ct);
            case EditorProtocol.ApplyEdit:
                return await _editor.ApplyEditAsync(Path(), ReadRange(p["range"]!), p["text"]!.GetValue<string>(), p["expectedVersion"]!.GetValue<int>(), ct);
            case EditorProtocol.SaveDocument: return await _editor.SaveDocumentAsync(Path(), p["expectedVersion"]?.GetValue<int>(), ct);
            case EditorProtocol.ReloadFromDisk: return await _editor.ReloadFromDiskAsync(Path(), p["expectedVersion"]?.GetValue<int>(), ct);
            case EditorProtocol.ReplaceSelection: return await _editor.ReplaceSelectionAsync(p["text"]!.GetValue<string>(), ct);
            case EditorProtocol.SetHighlight:
                await _editor.SetHighlightAsync(Path(), p["range"] is JsonObject r ? ReadRange(r) : null,
                    p["kind"]?.GetValue<string>() == "delete" ? HighlightKind.Delete : HighlightKind.Change, ct);
                return null;
            case EditorProtocol.ClearHighlights: await _editor.ClearHighlightsAsync(ct); return null;
            case EditorProtocol.SetClipboard: await _editor.SetClipboardTextAsync(p["text"]!.GetValue<string>(), ct); return null;
            case EditorProtocol.ShowMessage: await _editor.ShowMessageAsync(p["message"]!.GetValue<string>(), p["isWarning"]?.GetValue<bool>() == true, ct); return null;
            case EditorProtocol.Confirm:
                return await _editor.ConfirmAsync(p["question"]!.GetValue<string>(), p["confirmLabel"]!.GetValue<string>(), p["declineLabel"]!.GetValue<string>(), ct);
            case EditorProtocol.MoveToTrash: return await _editor.MoveToTrashAsync(Path(), ct);
            case EditorProtocol.GetDocumentSymbols:
                SymbolRequests.Enqueue(Path());
                if (SymbolsNotReady?.Invoke(Path()) == true) return new JsonObject { ["notReady"] = true };
                var symbols = await _editor.GetDocumentSymbolsAsync(Path(), ct);
                return symbols == null ? null : new JsonArray(symbols.Select(Symbol).ToArray<JsonNode?>());
            case EditorProtocol.FindReferences: return Sites(await _editor.FindReferencesAsync(p["symbol"]!.GetValue<string>(), p["maxSites"]!.GetValue<int>(), ct));
            case EditorProtocol.FindReferencesInFile:
                return Sites(await _editor.FindReferencesInFileAsync(Path(), p["symbolPath"]!.GetValue<string>(), p["maxSites"]!.GetValue<int>(), ct));
            case EditorProtocol.GetProblems: return Diagnostics(await _editor.GetProblemsAsync(ct));
            case EditorProtocol.GetFileDiagnostics:
                var fileDiagnostics = Diagnostics(await _editor.GetFileDiagnosticsAsync(Path(), ct));
                JsonNode answer = _editor.NoSourceFiles.Contains(Path()) ? new JsonObject { ["diagnostics"] = fileDiagnostics, ["noSource"] = true } : fileDiagnostics;
                FileDiagnosticsAnswered?.Invoke(Path());
                return answer;
            case EditorProtocol.FindDeclarationFiles:
                var files = await _editor.FindDeclarationFilesAsync(p["name"]!.GetValue<string>(), ct);
                return files == null ? null : Paths(files);
            case EditorProtocol.ShowDiff:
                await _editor.ShowDiffAsync(Path("leftPath"), Path("rightPath"), p["title"]!.GetValue<string>(), p["leftLabel"]!.GetValue<string>(), p["rightLabel"]!.GetValue<string>(), ct);
                return null;
            case EditorProtocol.WatchDocuments:
                WatchRequests.Enqueue(p["filePaths"]!.AsArray().Select(f => f!.GetValue<string>()).ToArray());
                return null;
            case EditorProtocol.Reveal:
                Interlocked.Increment(ref Reveals);
                RevealParams.Enqueue((JsonObject)p.DeepClone());
                return true;
            case EditorProtocol.ShowDiffs:
                ShowDiffsParams.Enqueue((JsonObject)p.DeepClone());
                return null;
            case EditorProtocol.Choose:
                ChooseParams.Enqueue((JsonObject)p.DeepClone());
                return ChooseAnswer;
            case EditorProtocol.OpenFolder:
                OpenFolderParams.Enqueue((JsonObject)p.DeepClone());
                if (OpenFolderCloses)
                {
                    _stream.Dispose();
                    throw new ObjectDisposedException("the plugin switched folders");
                }
                return OpenFolderAnswer;
            case EditorProtocol.RestartLanguageServer:
                return true;
            case EditorProtocol.CloseDocument:
                CloseDocumentParams.Enqueue((JsonObject)p.DeepClone());
                return CloseDocumentAnswer.DeepClone();
            default:
                throw new NotSupportedException(method);
        }
    }

    private JsonObject Workspace(EditorWorkspace workspace) =>
        new() { ["roots"] = Paths(workspace.Roots), ["name"] = workspace.Name };

    private JsonObject? Document(OpenDocument? doc) => doc == null ? null : new JsonObject
    {
        ["filePath"] = ToPlugin(doc.FilePath),
        ["text"] = doc.Text,
        ["version"] = doc.Version,
        ["languageId"] = doc.LanguageId,
        ["isDirty"] = doc.IsDirty,
    };

    private JsonArray Paths(IEnumerable<string> paths) => new(paths.Select(p => (JsonNode?)JsonValue.Create(ToPlugin(p))).ToArray());

    private JsonArray? Sites(IReadOnlyList<ReferenceSite>? sites) =>
        sites == null ? null : new JsonArray(sites.Select(s => (JsonNode?)new JsonObject { ["filePath"] = ToPlugin(s.FilePath), ["line"] = s.Line }).ToArray());

    private JsonArray Diagnostics(IReadOnlyList<EditorDiagnostic> list) =>
        new(list.Select(d => (JsonNode?)new JsonObject
        {
            ["filePath"] = ToPlugin(d.FilePath),
            ["line"] = d.Line,
            ["column"] = d.Column,
            ["severity"] = d.Severity.ToString().ToLowerInvariant(),
            ["code"] = d.Code,
            ["message"] = d.Message,
        }).ToArray());

    private static JsonObject Symbol(DocumentSymbol s) => new()
    {
        ["name"] = s.Name,
        ["detail"] = s.Detail,
        ["kind"] = s.Kind,
        ["range"] = Range(s.Range),
        ["selectionRange"] = Range(s.SelectionRange),
        ["children"] = new JsonArray(s.Children.Select(c => (JsonNode?)Symbol(c)).ToArray()),
    };

    private static JsonObject Position(TextPosition p) => new() { ["line"] = p.Line, ["character"] = p.Character };

    private static JsonObject Range(TextRange r) => new() { ["start"] = Position(r.Start), ["end"] = Position(r.End) };

    private static TextRange ReadRange(JsonNode r) =>
        new(new TextPosition(r["start"]!["line"]!.GetValue<int>(), r["start"]!["character"]!.GetValue<int>()),
            new TextPosition(r["end"]!["line"]!.GetValue<int>(), r["end"]!["character"]!.GetValue<int>()));

    private void Send(string method, JsonObject? parameters)
    {
        var message = new JsonObject { ["jsonrpc"] = "2.0", ["method"] = method };
        if (parameters != null) message["params"] = parameters;
        _ = WriteAsync(message);
    }

    private async Task WriteAsync(JsonObject message)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(message.ToJsonString() + "\n");
        await _write.WaitAsync();
        try
        {
            await _stream.WriteAsync(bytes);
            await _stream.FlushAsync();
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            // Closed.
        }
        finally
        {
            _write.Release();
        }
    }
}
