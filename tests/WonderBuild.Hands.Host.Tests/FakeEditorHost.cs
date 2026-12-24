using System.Text;
using WonderBuild.Hands.Host.Editor;
using WonderBuild.Hands.Host.Workspace;

namespace WonderBuild.Hands.Host.Tests;

/// <summary>
/// An editor over a temporary workspace folder. Open documents hold their own text and version; edits, saves and
/// closes raise the editor events as a real editor would.
/// </summary>
internal class FakeEditorHost : IEditorHost, IDisposable
{
    private readonly Dictionary<string, OpenDocument> _open = new(StringComparer.OrdinalIgnoreCase);

    public FakeEditorHost()
    {
        Root = Path.Combine(Path.GetTempPath(), "wb-hands-host-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Root);
    }

    public string Root { get; }

    public string? ActivePath { get; private set; }

    public List<(string Path, TextRange Range)> Selections { get; } = new();

    public (string Path, TextRange Range, HighlightKind Kind)? Highlight { get; private set; }

    public string? Clipboard { get; private set; }

    public List<string> Messages { get; } = new();

    /// <summary>The messages shown as warnings (also in <see cref="Messages"/>); lock <see cref="Messages"/> to read it.</summary>
    public List<string> Warnings { get; } = new();

    /// <summary>The language server's symbols per file (full path); a file not listed has none.</summary>
    public Dictionary<string, IReadOnlyList<DocumentSymbol>> Symbols { get; } = new(StringComparer.OrdinalIgnoreCase);

    public bool SaveSucceeds { get; set; } = true;

    public bool ConfirmAnswer { get; set; } = true;

    public List<string> Trashed { get; } = new();

    /// <summary>Runs just before a save, reload or trash takes effect: the user typing in the gap after Hands checked.</summary>
    public Action<string>? BeforeEditorStep { get; set; }

    /// <summary>Runs when a file is shown, before ShowDocumentAsync returns.</summary>
    public Action<string>? OnShowDocument { get; set; }

    /// <summary>Runs when the host selects a range, with the file's path.</summary>
    public Action<string>? OnSelect { get; set; }

    public EditorIdentity Identity { get; } = new("fake", "Fake Editor", "1.0", "0.0.1", Environment.ProcessId);

    public event Action<string, int>? ActiveDocumentChanged;

    public event Action<DocumentChange>? DocumentChanged;

    public event Action<string, string>? DocumentSaved;

    public event Action<string>? DocumentClosed;

    public string PathOf(string relative) => Path.Combine(Root, relative.Replace('/', Path.DirectorySeparatorChar));

    public string Write(string relative, string text)
    {
        string path = PathOf(relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    /// <summary>Opens the file with unsaved text of its own.</summary>
    public void Open(string path, string text, int version = 7, bool dirty = true) =>
        _open[Key(path)] = new OpenDocument(path, text, version, LanguageIds.Of(path), dirty);

    public string TextOf(string path) => _open[Key(path)].Text;

    public bool IsDirty(string path) => _open.TryGetValue(Key(path), out var doc) && doc.IsDirty;

    /// <summary>The user types or pastes: replaces a range and raises DocumentChanged.</summary>
    public int UserEdit(string path, TextRange range, string text) => Edit(path, range, text);

    /// <summary>The user saves with Ctrl+S.</summary>
    public void UserSave(string path) => Assert.True(Save(path));

    public void UserClose(string path)
    {
        _open.Remove(Key(path));
        DocumentClosed?.Invoke(path);
    }

    public void RaiseActiveChanged(string path, int version) => ActiveDocumentChanged?.Invoke(path, version);

    /// <summary>More workspace folders after <see cref="Root"/> (a multi-root workspace).</summary>
    public List<string> ExtraRoots { get; } = new();

    /// <summary>The editor has no folder open (a solution closed); <see cref="GetWorkspaceAsync"/> then names no root.</summary>
    public bool NoFolder { get; set; }

    public Task<EditorWorkspace> GetWorkspaceAsync(CancellationToken cancellationToken) =>
        Task.FromResult(NoFolder
            ? new EditorWorkspace(new List<string>(), "")
            : new EditorWorkspace(new[] { Root }.Concat(ExtraRoots).ToList(), Path.GetFileName(Root)));

    /// <summary>Every GetOpenDocumentAsync request, by path as asked.</summary>
    public System.Collections.Concurrent.ConcurrentQueue<string> OpenDocumentRequests { get; } = new();

    public Task<OpenDocument?> GetOpenDocumentAsync(string filePath, CancellationToken cancellationToken)
    {
        OpenDocumentRequests.Enqueue(filePath);
        return Task.FromResult(_open.TryGetValue(Key(filePath), out var doc) ? doc : null);
    }

    public Task<bool> IsOpenInEditorAsync(string filePath, CancellationToken cancellationToken) =>
        Task.FromResult(_open.ContainsKey(Key(filePath)));

    public Task<ActiveEditor?> GetActiveEditorAsync(CancellationToken cancellationToken)
    {
        if (ActivePath == null || !_open.TryGetValue(Key(ActivePath), out var doc)) return Task.FromResult<ActiveEditor?>(null);
        return Task.FromResult<ActiveEditor?>(new ActiveEditor(doc, new TextPosition(1, 2), "", doc.Text.Split('\n').Length));
    }

    public Task<OpenDocument> ShowDocumentAsync(string filePath, CancellationToken cancellationToken)
    {
        string key = Key(filePath);
        if (!_open.ContainsKey(key)) _open[key] = new OpenDocument(filePath, File.ReadAllText(filePath), 1, LanguageIds.Of(filePath), false);
        ActivePath = filePath;
        OnShowDocument?.Invoke(filePath);
        return Task.FromResult(_open[key]);
    }

    public Task SelectAsync(string filePath, TextRange range, CancellationToken cancellationToken)
    {
        Selections.Add((filePath, range));
        OnSelect?.Invoke(filePath);
        return Task.CompletedTask;
    }

    /// <summary>Answers <see cref="GetDirtyFilesAsync"/> in place of the open documents: a slow or out-of-order editor.</summary>
    public Func<Task<IReadOnlyList<string>>>? DirtyFilesSource { get; set; }

    public Task<IReadOnlyList<string>> GetDirtyFilesAsync(CancellationToken cancellationToken) =>
        DirtyFilesSource?.Invoke() ?? Task.FromResult<IReadOnlyList<string>>(_open.Values.Where(d => d.IsDirty).Select(d => d.FilePath).ToList());

    public Task<bool> SaveAllAsync(CancellationToken cancellationToken)
    {
        if (!SaveSucceeds) return Task.FromResult(false);
        foreach (var doc in _open.Values.Where(d => d.IsDirty).ToList()) Save(doc.FilePath);
        return Task.FromResult(true);
    }

    public Task<int?> ApplyEditAsync(string filePath, TextRange range, string text, int expectedVersion, CancellationToken cancellationToken)
    {
        if (!_open.TryGetValue(Key(filePath), out var doc) || doc.Version != expectedVersion) return Task.FromResult<int?>(null);
        return Task.FromResult<int?>(Edit(filePath, range, text));
    }

    public Task<bool> SaveDocumentAsync(string filePath, int? expectedVersion, CancellationToken cancellationToken)
    {
        BeforeEditorStep?.Invoke(filePath);
        if (expectedVersion != null && (!_open.TryGetValue(Key(filePath), out var doc) || doc.Version != expectedVersion)) return Task.FromResult(false);
        return Task.FromResult(SaveSucceeds && Save(filePath));
    }

    public Task<bool> ReloadFromDiskAsync(string filePath, int? expectedVersion, CancellationToken cancellationToken)
    {
        BeforeEditorStep?.Invoke(filePath);
        string key = Key(filePath);
        if (!_open.TryGetValue(key, out var doc)) return Task.FromResult(false);
        if (expectedVersion != null && doc.Version != expectedVersion) return Task.FromResult(false);
        _open[key] = doc with { Text = File.ReadAllText(filePath), Version = doc.Version + 1, IsDirty = false };
        return Task.FromResult(true);
    }

    public Task<bool> ReplaceSelectionAsync(string text, CancellationToken cancellationToken)
    {
        if (ActivePath == null) return Task.FromResult(false);
        Edit(ActivePath, Selections.LastOrDefault(s => WorkspaceFiles.SamePath(s.Path, ActivePath)).Range, text);
        return Task.FromResult(true);
    }

    public Task SetHighlightAsync(string filePath, TextRange? range, HighlightKind kind, CancellationToken cancellationToken)
    {
        Highlight = range == null ? null : (filePath, range.Value, kind);
        return Task.CompletedTask;
    }

    /// <summary>When set, clearing the highlights fails with it (an editor that is closing).</summary>
    public Exception? ClearHighlightsFailure { get; set; }

    public Task ClearHighlightsAsync(CancellationToken cancellationToken)
    {
        if (ClearHighlightsFailure != null) return Task.FromException(ClearHighlightsFailure);
        Highlight = null;
        return Task.CompletedTask;
    }

    public Task SetClipboardTextAsync(string text, CancellationToken cancellationToken)
    {
        Clipboard = text;
        return Task.CompletedTask;
    }

    public Task ShowMessageAsync(string message, bool isWarning, CancellationToken cancellationToken)
    {
        lock (Messages)
        {
            Messages.Add(message);
            if (isWarning) Warnings.Add(message);
        }
        return Task.CompletedTask;
    }

    public Task<bool> ConfirmAsync(string question, string confirmLabel, string declineLabel, CancellationToken cancellationToken) =>
        Task.FromResult(ConfirmAnswer);

    public Task<bool> MoveToTrashAsync(string filePath, CancellationToken cancellationToken)
    {
        BeforeEditorStep?.Invoke(filePath);
        if (_open.TryGetValue(Key(filePath), out var doc) && doc.IsDirty) return Task.FromResult(false);
        _open.Remove(Key(filePath));
        File.Delete(filePath);
        lock (Trashed) Trashed.Add(filePath);
        return Task.FromResult(true);
    }

    /// <summary>Files whose symbol lookup fails with a non-IO error, as a language service can for one broken document.</summary>
    public HashSet<string> FailingSymbolFiles { get; } = new(StringComparer.OrdinalIgnoreCase);

    public Task<IReadOnlyList<DocumentSymbol>?> GetDocumentSymbolsAsync(string filePath, CancellationToken cancellationToken) =>
        FailingSymbolFiles.Contains(Path.GetFullPath(filePath))
            ? Task.FromException<IReadOnlyList<DocumentSymbol>?>(new InvalidOperationException($"No symbols for {filePath}"))
            : Task.FromResult<IReadOnlyList<DocumentSymbol>?>(Symbols.TryGetValue(Path.GetFullPath(filePath), out var symbols) ? symbols : null);

    /// <summary>The problems list, as the editor shows it.</summary>
    public List<EditorDiagnostic> ProblemList { get; } = new();

    /// <summary>Each file's diagnostics from its "compiler".</summary>
    public Dictionary<string, List<EditorDiagnostic>> FileDiagnostics { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Files no diagnostic source serves: a remote plugin answers <c>noSource</c> for them.</summary>
    public HashSet<string> NoSourceFiles { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Files that declare a name, by name.</summary>
    public Dictionary<string, List<string>> Declarations { get; } = new();

    public List<(string Left, string Right, string Title)> Diffs { get; } = new();

    public event Action? ProblemsChanged;

    public void RaiseProblemsChanged() => ProblemsChanged?.Invoke();

    /// <summary>Answers <see cref="GetProblemsAsync"/> in place of <see cref="ProblemList"/>: a slow or out-of-order editor.</summary>
    public Func<Task<IReadOnlyList<EditorDiagnostic>>>? ProblemsSource { get; set; }

    public Task<IReadOnlyList<EditorDiagnostic>> GetProblemsAsync(CancellationToken cancellationToken) =>
        ProblemsSource?.Invoke() ?? Task.FromResult<IReadOnlyList<EditorDiagnostic>>(ProblemList.ToList());

    public Task<IReadOnlyList<EditorDiagnostic>> GetFileDiagnosticsAsync(string filePath, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<EditorDiagnostic>>(FileDiagnostics.TryGetValue(filePath, out var list) ? list : new List<EditorDiagnostic>());

    public Task<IReadOnlyList<string>?> FindDeclarationFilesAsync(string name, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<string>?>(Declarations.TryGetValue(name, out var files) ? files : null);

    public Task ShowDiffAsync(string leftPath, string rightPath, string title, string leftLabel, string rightLabel, CancellationToken cancellationToken)
    {
        Diffs.Add((leftPath, rightPath, title));
        return Task.CompletedTask;
    }

    /// <summary>What the "language service" knows: references by symbol query.</summary>
    public Dictionary<string, List<ReferenceSite>> References { get; } = new();

    /// <summary>Runs before a symbol's reference lookup answers (the symbol): a language service still loading or catching up.</summary>
    public Action<string>? BeforeFindReferences { get; set; }

    public Task<IReadOnlyList<ReferenceSite>?> FindReferencesAsync(string symbol, int maxSites, CancellationToken cancellationToken)
    {
        BeforeFindReferences?.Invoke(symbol);
        return Task.FromResult<IReadOnlyList<ReferenceSite>?>(References.TryGetValue(symbol, out var sites) ? sites.Take(maxSites).ToList() : null);
    }

    private readonly Dictionary<string, List<ReferenceSite>> _fileReferences = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>What the "language service" knows about the symbol declared in this file (every overload's references).</summary>
    public void SetFileReferences(string filePath, string symbolPath, params ReferenceSite[] sites) =>
        _fileReferences[FileSymbolKey(filePath, symbolPath)] = sites.ToList();

    /// <summary>Every file-anchored reference query, in order: the file and symbol path asked for.</summary>
    public List<(string FilePath, string SymbolPath)> FileReferenceQueries { get; } = new();

    /// <summary>Files whose reference lookup fails, as a language service does for a stale or unreadable document.</summary>
    public HashSet<string> FailingReferenceFiles { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Awaited before a file-anchored reference lookup answers (file, symbol path, token): a slow language service.</summary>
    public Func<string, string, CancellationToken, Task>? BeforeFileReferences { get; set; }

    public async Task<IReadOnlyList<ReferenceSite>?> FindReferencesInFileAsync(string filePath, string symbolPath, int maxSites, CancellationToken cancellationToken)
    {
        FileReferenceQueries.Add((filePath, symbolPath));
        if (BeforeFileReferences != null) await BeforeFileReferences(filePath, symbolPath, cancellationToken);
        if (FailingReferenceFiles.Contains(Path.GetFullPath(filePath))) throw new IOException($"{filePath} changed on disk");
        // Like Roslyn: a file the solution does not hold has no declarations.
        if (!File.Exists(filePath)) return null;
        return _fileReferences.TryGetValue(FileSymbolKey(filePath, symbolPath), out var sites) ? sites.Take(maxSites).ToList() : null;
    }

    private static string FileSymbolKey(string filePath, string symbolPath) => Path.GetFullPath(filePath) + "|" + symbolPath;

    public void Dispose()
    {
        try { Directory.Delete(Root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private int Edit(string path, TextRange range, string text)
    {
        string key = Key(path);
        var doc = _open[key];
        int start = Offset(doc.Text, range.Start), end = Offset(doc.Text, range.End);
        string after = doc.Text.Substring(0, start) + text + doc.Text.Substring(end);
        var edited = doc with { Text = after, Version = doc.Version + 1, IsDirty = true };
        _open[key] = edited;
        DocumentChanged?.Invoke(new DocumentChange(doc.FilePath, new[] { new TextEdit(range, text.Replace("\r\n", "\n")) }, edited.Version, () => after));
        return edited.Version;
    }

    private bool Save(string path)
    {
        string key = Key(path);
        if (!_open.TryGetValue(key, out var doc)) return false;
        File.WriteAllText(doc.FilePath, doc.Text, new UTF8Encoding(false));
        _open[key] = doc with { IsDirty = false };
        DocumentSaved?.Invoke(doc.FilePath, doc.Text);
        return true;
    }

    private static int Offset(string text, TextPosition position)
    {
        int offset = 0;
        for (int line = 0; line < position.Line; line++)
        {
            int next = text.IndexOf('\n', offset);
            if (next < 0) return text.Length;
            offset = next + 1;
        }
        int lineEnd = text.IndexOf('\n', offset);
        int length = (lineEnd < 0 ? text.Length : lineEnd) - offset;
        if (length > 0 && text[offset + length - 1] == '\r') length--;
        return offset + Math.Min(position.Character, length);
    }

    private static string Key(string path) => WorkspaceFiles.Normalize(path);
}
