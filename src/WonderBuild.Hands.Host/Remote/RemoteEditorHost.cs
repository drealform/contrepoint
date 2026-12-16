using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using WonderBuild.Hands.Host.Editor;
using WonderBuild.Hands.Host.Rpc;
using WonderBuild.Hands.Host.Workspace;

namespace WonderBuild.Hands.Host.Remote;

/// <summary>
/// An <see cref="IEditorHost"/> whose calls go to an editor plugin over the editor protocol (docs/editor-protocol.md):
/// each member is one request, and the plugin's notifications raise the events. Paths are mapped both ways by
/// <see cref="EditorPathMapper"/>. A method the plugin lacks (-32601) reads as "not offered" where the contract allows.
/// </summary>
public sealed class RemoteEditorHost : IEditorHost, IDocumentWatchScope, IEditorReveal
{
    private static readonly TimeSpan Quick = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan Language = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan User = TimeSpan.FromMinutes(30);

    private readonly JsonRpcPeer _peer;
    private readonly EditorPathMapper _paths;
    private readonly Action<string> _log;
    private readonly bool _canReveal;

    public RemoteEditorHost(JsonRpcPeer peer, EditorIdentity identity, EditorPathMapper paths, bool canReveal, Action<string>? log = null)
    {
        _peer = peer;
        Identity = identity;
        _paths = paths;
        _canReveal = canReveal;
        _log = log ?? (_ => { });
        _peer.Notified += OnNotified;
    }

    public EditorIdentity Identity { get; }

    public event Action<string, int>? ActiveDocumentChanged;
    public event Action? ProblemsChanged;
    public event Action<DocumentChange>? DocumentChanged;
    public event Action<string, string>? DocumentSaved;
    public event Action<string>? DocumentClosed;

    /// <summary>The plugin asked for the app window (<c>window/focusBrain</c>).</summary>
    public event Action? FocusBrainRequested;

    /// <summary>The user ran a Contrepoint command in the editor (<c>editor/attach</c>): the app should connect to it.</summary>
    public event Action? AttachRequested;

    public async Task<EditorWorkspace> GetWorkspaceAsync(CancellationToken cancellationToken)
    {
        var result = await RequestAsync(EditorProtocol.GetWorkspace, null, Quick, cancellationToken).ConfigureAwait(false);
        return ReadWorkspace(result, _paths);
    }

    public async Task<OpenDocument?> GetOpenDocumentAsync(string filePath, CancellationToken cancellationToken)
    {
        var result = await RequestAsync(EditorProtocol.GetOpenDocument, new { filePath = ToEditor(filePath) }, Quick, cancellationToken).ConfigureAwait(false);
        return ReadDocument(result);
    }

    public async Task<bool> IsOpenInEditorAsync(string filePath, CancellationToken cancellationToken) =>
        IsTrue(await RequestAsync(EditorProtocol.IsOpen, new { filePath = ToEditor(filePath) }, Quick, cancellationToken).ConfigureAwait(false));

    public async Task<ActiveEditor?> GetActiveEditorAsync(CancellationToken cancellationToken)
    {
        var result = await RequestAsync(EditorProtocol.GetActiveEditor, null, Quick, cancellationToken).ConfigureAwait(false);
        if (result.ValueKind != JsonValueKind.Object) return null;
        var document = ReadDocument(Property(result, "document"));
        if (document == null) return null;
        var cursor = ReadPosition(Property(result, "cursor"));
        return new ActiveEditor(document, cursor, String(result, "selectedText") ?? "", Int(result, "lineCount") ?? 0);
    }

    public async Task<OpenDocument> ShowDocumentAsync(string filePath, CancellationToken cancellationToken)
    {
        var result = await RequestAsync(EditorProtocol.ShowDocument, new { filePath = ToEditor(filePath) }, Quick, cancellationToken).ConfigureAwait(false);
        return ReadDocument(result) ?? throw new IOException($"The editor could not open {Path.GetFileName(filePath)}.");
    }

    public Task SelectAsync(string filePath, TextRange range, CancellationToken cancellationToken) =>
        RequestAsync(EditorProtocol.Select, new { filePath = ToEditor(filePath), range = WriteRange(range) }, Quick, cancellationToken);

    public async Task<IReadOnlyList<string>> GetDirtyFilesAsync(CancellationToken cancellationToken) =>
        ReadPaths(await RequestAsync(EditorProtocol.GetDirtyFiles, null, Quick, cancellationToken).ConfigureAwait(false)) ?? Array.Empty<string>();

    public async Task<bool> SaveAllAsync(CancellationToken cancellationToken) =>
        IsTrue(await RequestAsync(EditorProtocol.SaveAll, null, Quick, cancellationToken).ConfigureAwait(false));

    public async Task<int?> ApplyEditAsync(string filePath, TextRange range, string text, int expectedVersion, CancellationToken cancellationToken)
    {
        var result = await RequestAsync(EditorProtocol.ApplyEdit,
            new { filePath = ToEditor(filePath), range = WriteRange(range), text, expectedVersion }, Quick, cancellationToken).ConfigureAwait(false);
        return result.ValueKind == JsonValueKind.Number && result.TryGetInt32(out int version) ? version : null;
    }

    public async Task<bool> SaveDocumentAsync(string filePath, int? expectedVersion, CancellationToken cancellationToken) =>
        IsTrue(await RequestAsync(EditorProtocol.SaveDocument, new { filePath = ToEditor(filePath), expectedVersion }, Quick, cancellationToken).ConfigureAwait(false));

    public async Task<bool> ReloadFromDiskAsync(string filePath, int? expectedVersion, CancellationToken cancellationToken) =>
        IsTrue(await RequestAsync(EditorProtocol.ReloadFromDisk, new { filePath = ToEditor(filePath), expectedVersion }, Quick, cancellationToken).ConfigureAwait(false));

    public async Task<bool> ReplaceSelectionAsync(string text, CancellationToken cancellationToken) =>
        IsTrue(await RequestAsync(EditorProtocol.ReplaceSelection, new { text }, Quick, cancellationToken).ConfigureAwait(false));

    public Task SetHighlightAsync(string filePath, TextRange? range, HighlightKind kind, CancellationToken cancellationToken) =>
        RequestAsync(EditorProtocol.SetHighlight,
            new { filePath = ToEditor(filePath), range = range is { } r ? WriteRange(r) : null, kind = kind == HighlightKind.Delete ? "delete" : "change" },
            Quick, cancellationToken);

    public Task ClearHighlightsAsync(CancellationToken cancellationToken) =>
        RequestAsync(EditorProtocol.ClearHighlights, null, Quick, cancellationToken);

    public Task SetClipboardTextAsync(string text, CancellationToken cancellationToken) =>
        RequestAsync(EditorProtocol.SetClipboard, new { text }, Quick, cancellationToken);

    public Task ShowMessageAsync(string message, bool isWarning, CancellationToken cancellationToken) =>
        RequestAsync(EditorProtocol.ShowMessage, new { message, isWarning }, Quick, cancellationToken);

    public async Task<bool> ConfirmAsync(string question, string confirmLabel, string declineLabel, CancellationToken cancellationToken) =>
        IsTrue(await RequestAsync(EditorProtocol.Confirm, new { question, confirmLabel, declineLabel }, User, cancellationToken).ConfigureAwait(false));

    public async Task<bool> MoveToTrashAsync(string filePath, CancellationToken cancellationToken) =>
        IsTrue(await RequestAsync(EditorProtocol.MoveToTrash, new { filePath = ToEditor(filePath) }, Quick, cancellationToken).ConfigureAwait(false));

    public async Task<IReadOnlyList<DocumentSymbol>?> GetDocumentSymbolsAsync(string filePath, CancellationToken cancellationToken)
    {
        var result = await RequestOrNullAsync(EditorProtocol.GetDocumentSymbols, new { filePath = ToEditor(filePath) }, Language, cancellationToken).ConfigureAwait(false);
        return result.ValueKind == JsonValueKind.Array ? result.EnumerateArray().Select(ReadSymbol).Where(s => s != null).Select(s => s!).ToList() : null;
    }

    public async Task<IReadOnlyList<ReferenceSite>?> FindReferencesAsync(string symbol, int maxSites, CancellationToken cancellationToken) =>
        ReadSites(await RequestOrNullAsync(EditorProtocol.FindReferences, new { symbol, maxSites }, Language, cancellationToken).ConfigureAwait(false));

    public async Task<IReadOnlyList<ReferenceSite>?> FindReferencesInFileAsync(string filePath, string symbolPath, int maxSites, CancellationToken cancellationToken) =>
        ReadSites(await RequestOrNullAsync(EditorProtocol.FindReferencesInFile,
            new { filePath = ToEditor(filePath), symbolPath, maxSites }, Language, cancellationToken).ConfigureAwait(false));

    public async Task<IReadOnlyList<EditorDiagnostic>> GetProblemsAsync(CancellationToken cancellationToken) =>
        ReadDiagnostics(await RequestOrNullAsync(EditorProtocol.GetProblems, null, Quick, cancellationToken).ConfigureAwait(false));

    public async Task<IReadOnlyList<EditorDiagnostic>> GetFileDiagnosticsAsync(string filePath, CancellationToken cancellationToken) =>
        ReadDiagnostics(await RequestOrNullAsync(EditorProtocol.GetFileDiagnostics, new { filePath = ToEditor(filePath) }, Language, cancellationToken).ConfigureAwait(false));

    public async Task<IReadOnlyList<string>?> FindDeclarationFilesAsync(string name, CancellationToken cancellationToken) =>
        ReadPaths(await RequestOrNullAsync(EditorProtocol.FindDeclarationFiles, new { name }, Language, cancellationToken).ConfigureAwait(false));

    public Task ShowDiffAsync(string leftPath, string rightPath, string title, string leftLabel, string rightLabel, CancellationToken cancellationToken) =>
        RequestAsync(EditorProtocol.ShowDiff,
            new { leftPath = ToEditor(leftPath), rightPath = ToEditor(rightPath), title, leftLabel, rightLabel }, Quick, cancellationToken);

    public void WatchDocuments(IReadOnlyCollection<string> filePaths)
    {
        var paths = filePaths.Select(ToEditor).ToArray();
        _ = SendQuietlyAsync(EditorProtocol.WatchDocuments, new { filePaths = paths });
    }

    public async Task<bool> RevealAsync(int deadlineMs, CancellationToken cancellationToken)
    {
        if (!_canReveal) return false;
        var result = await RequestOrNullAsync(EditorProtocol.Reveal, new { deadlineMs }, TimeSpan.FromMilliseconds(Math.Max(deadlineMs, 100)), cancellationToken).ConfigureAwait(false);
        return IsTrue(result);
    }

    private async Task SendQuietlyAsync(string method, object parameters)
    {
        try
        {
            await _peer.RequestAsync(method, parameters, Quick, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or RpcException or OperationCanceledException)
        {
            _log($"The editor did not take '{method}': {ex.Message}");
        }
    }

    private Task<JsonElement> RequestAsync(string method, object? parameters, TimeSpan timeout, CancellationToken cancellationToken) =>
        _peer.RequestAsync(method, parameters, timeout, cancellationToken);

    /// <summary>A request whose absence (-32601) means "not offered": answered as null.</summary>
    private async Task<JsonElement> RequestOrNullAsync(string method, object? parameters, TimeSpan timeout, CancellationToken cancellationToken)
    {
        try
        {
            return await _peer.RequestAsync(method, parameters, timeout, cancellationToken).ConfigureAwait(false);
        }
        catch (RpcException ex) when (ex.Code == RpcException.MethodNotFound)
        {
            return default;
        }
    }

    private void OnNotified(string method, JsonElement parameters)
    {
        switch (method)
        {
            case EditorProtocol.ActiveDocumentChanged:
                if (String(parameters, "filePath") is { Length: > 0 } active) ActiveDocumentChanged?.Invoke(ToApp(active), Int(parameters, "version") ?? 0);
                break;

            case EditorProtocol.DocumentChanged:
                if (String(parameters, "filePath") is { Length: > 0 } changed)
                {
                    var edits = Property(parameters, "edits") is { ValueKind: JsonValueKind.Array } list
                        ? list.EnumerateArray().Select(e => new TextEdit(ReadRange(Property(e, "range")), String(e, "text") ?? "")).ToList()
                        : new List<TextEdit>();
                    string text = String(parameters, "text") ?? "";
                    DocumentChanged?.Invoke(new DocumentChange(ToApp(changed), edits, Int(parameters, "version") ?? 0, () => text));
                }
                break;

            case EditorProtocol.DocumentSaved:
                if (String(parameters, "filePath") is { Length: > 0 } saved) DocumentSaved?.Invoke(ToApp(saved), String(parameters, "text") ?? "");
                break;

            case EditorProtocol.DocumentClosed:
                if (String(parameters, "filePath") is { Length: > 0 } closed) DocumentClosed?.Invoke(ToApp(closed));
                break;

            case EditorProtocol.ProblemsChanged:
                ProblemsChanged?.Invoke();
                break;

            case EditorProtocol.FocusBrain:
                FocusBrainRequested?.Invoke();
                break;

            case EditorProtocol.Attach:
                AttachRequested?.Invoke();
                break;

            default:
                _log($"Ignored the editor's '{method}'.");
                break;
        }
    }

    private string ToEditor(string path) => _paths.ToEditor(path);

    private string ToApp(string path) => _paths.ToApp(path);

    internal static EditorWorkspace ReadWorkspace(JsonElement result, EditorPathMapper paths)
    {
        if (result.ValueKind != JsonValueKind.Object) return EditorWorkspace.None;
        var roots = Property(result, "roots") is { ValueKind: JsonValueKind.Array } array
            ? array.EnumerateArray().Where(r => r.ValueKind == JsonValueKind.String && r.GetString()!.Length > 0).Select(r => paths.ToApp(r.GetString()!)).ToList()
            : new List<string>();
        return new EditorWorkspace(roots, String(result, "name"));
    }

    private OpenDocument? ReadDocument(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Object || String(value, "filePath") is not { Length: > 0 } path) return null;
        return new OpenDocument(ToApp(path), String(value, "text") ?? "", Int(value, "version") ?? 0,
            String(value, "languageId") ?? "plaintext", Property(value, "isDirty").ValueKind == JsonValueKind.True);
    }

    private DocumentSymbol? ReadSymbol(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Object || String(value, "name") is not { } name) return null;
        var children = Property(value, "children") is { ValueKind: JsonValueKind.Array } list
            ? list.EnumerateArray().Select(ReadSymbol).Where(s => s != null).Select(s => s!).ToList()
            : new List<DocumentSymbol>();
        var range = ReadRange(Property(value, "range"));
        var selection = Property(value, "selectionRange").ValueKind == JsonValueKind.Object ? ReadRange(Property(value, "selectionRange")) : range;
        return new DocumentSymbol(name, String(value, "detail") ?? "", Int(value, "kind") ?? 0, range, selection, children);
    }

    private IReadOnlyList<ReferenceSite>? ReadSites(JsonElement result)
    {
        if (result.ValueKind != JsonValueKind.Array) return null;
        return result.EnumerateArray()
            .Where(s => String(s, "filePath") is { Length: > 0 })
            .Select(s => new ReferenceSite(ToApp(String(s, "filePath")!), Int(s, "line") ?? 0))
            .ToList();
    }

    private IReadOnlyList<EditorDiagnostic> ReadDiagnostics(JsonElement result)
    {
        if (result.ValueKind != JsonValueKind.Array) return Array.Empty<EditorDiagnostic>();
        return result.EnumerateArray()
            .Where(d => String(d, "filePath") is { Length: > 0 })
            .Select(d => new EditorDiagnostic(ToApp(String(d, "filePath")!), Int(d, "line") ?? 0, Int(d, "column") ?? 0,
                ReadSeverity(String(d, "severity")), String(d, "code"), String(d, "message") ?? ""))
            .ToList();
    }

    private IReadOnlyList<string>? ReadPaths(JsonElement result) =>
        result.ValueKind == JsonValueKind.Array
            ? result.EnumerateArray().Where(p => p.ValueKind == JsonValueKind.String && p.GetString()!.Length > 0).Select(p => ToApp(p.GetString()!)).ToList()
            : null;

    private static DiagnosticSeverity ReadSeverity(string? severity) => severity?.ToLowerInvariant() switch
    {
        "error" => DiagnosticSeverity.Error,
        "warning" => DiagnosticSeverity.Warning,
        _ => DiagnosticSeverity.Information,
    };

    private static object WriteRange(TextRange range) => new
    {
        start = new { line = range.Start.Line, character = range.Start.Character },
        end = new { line = range.End.Line, character = range.End.Character },
    };

    private static TextRange ReadRange(JsonElement value) =>
        new(ReadPosition(Property(value, "start")), ReadPosition(Property(value, "end")));

    private static TextPosition ReadPosition(JsonElement value) =>
        new(Int(value, "line") ?? 0, Int(value, "character") ?? 0);

    private static bool IsTrue(JsonElement value) => value.ValueKind == JsonValueKind.True;

    internal static JsonElement Property(JsonElement value, string name) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(name, out var property) ? property : default;

    internal static string? String(JsonElement value, string name) =>
        Property(value, name) is { ValueKind: JsonValueKind.String } s ? s.GetString() : null;

    internal static int? Int(JsonElement value, string name) =>
        Property(value, name) is { ValueKind: JsonValueKind.Number } n && n.TryGetInt32(out int i) ? i : null;
}
