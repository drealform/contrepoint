using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using WonderBuild.Core.Ipc;
using WonderBuild.Hands.Host.Editing;
using WonderBuild.Hands.Host.Editor;
using WonderBuild.Hands.Host.Locator;
using WonderBuild.Hands.Host.Rpc;
using WonderBuild.Hands.Host.Symbols;
using WonderBuild.Hands.Host.Workspace;

namespace WonderBuild.Hands.Host;

/// <summary>
/// The Hands methods (docs/hands-protocol.md) on top of an <see cref="IEditorHost"/>. Methods this host does not
/// offer yet answer -32601, which the Brain reads as "this Hands predates the method". Notifications go out through
/// <see cref="Notify"/>, set once the pipe is served.
/// </summary>
public sealed class HandsCommands : IDisposable
{
    /// <summary>The protocol revision (HandsProtocol.Version in the Brain).</summary>
    public const int ProtocolVersion = 1;

    /// <summary>Brings the editor's own tab or pane forward (editors that implement <see cref="IEditorReveal"/>).</summary>
    public const string RevealMethod = "editor/reveal";

    private readonly IEditorHost _editor;
    private readonly CoreLocator _locator;
    private readonly WorkspaceFiles _files;
    private readonly HostCapabilities _capabilities;
    private readonly EditorKeys? _keys;
    private readonly EditCommands _edits;

    /// <summary>The change commands; tests shorten their waits.</summary>
    internal EditCommands Edits => _edits;
    private readonly SymbolMap _symbolMap;
    private readonly ReferenceExcerpts _references;
    private readonly ArchCallEdges _archCallEdges;
    private readonly Problems _problems;
    private readonly CommitDiff _commitDiff;
    private readonly DirtyFilesWatch _dirtyFiles;
    private readonly Action<string> _log;

    public HandsCommands(IEditorHost editor, CoreLocator locator, HostCapabilities capabilities, Action<string>? log = null, EditQueue? editQueue = null, SettleTiming? diagnosticsSettle = null, TimeSpan? problemsPushDebounce = null, HostClock? time = null, TimeSpan? dirtyFilesDebounce = null, EditorKeys? keys = null, ReferenceExcerptTiming? referenceTiming = null)
    {
        _editor = editor;
        _keys = keys;
        _locator = locator;
        _files = new WorkspaceFiles(editor);
        _capabilities = capabilities;
        var write = log ?? (_ => { });
        _log = write;
        _symbolMap = new SymbolMap(editor, locator, write);
        _references = new ReferenceExcerpts(editor, write, referenceTiming, outline: _symbolMap, projectsMissing: () => LanguageIndex?.Incomplete != null);
        _archCallEdges = new ArchCallEdges(editor, write, time);
        _problems = new Problems(editor, (method, payload) => { if (_capabilities.ProblemsPush) Notify(method, payload); }, diagnosticsSettle, problemsPushDebounce);
        _commitDiff = new CommitDiff(editor, write);
        _dirtyFiles = new DirtyFilesWatch(editor, (method, payload) => Notify(method, payload), dirtyFilesDebounce);
        // The tracker asks for the Brain window itself, only after a saved paste (MutationTracker.Complete).
        Tracker = new MutationTracker(editor, locator, (method, payload) => Notify(method, payload), write);
        _edits = new EditCommands(editor, locator, _files, Tracker, write, editQueue);
    }

    /// <summary>Sends a notification to the Brain (the pipe server's Notify once it runs).</summary>
    public Action<string, object?> Notify { get; set; } = (_, _) => { };

    /// <summary>Close Brain's wait for the Brain's answer (<c>window/closeAnswer</c>).</summary>
    public Brain.CloseRequest CloseRequests { get; } = new();

    /// <summary>The armed change, followed until the user makes it.</summary>
    public MutationTracker Tracker { get; }

    /// <summary>
    /// Hears what the app says about itself in each host/getInfo (null from an app that sends nothing: one older than
    /// the request's parameters), so the editor can offer to reopen an app older than this extension.
    /// </summary>
    public Action<HostInfoRequest?>? AppDescribed { get; set; }

    public void Dispose()
    {
        StopSymbolMapWarmup();
        Tracker.Dispose();
        _problems.Dispose();
        _dirtyFiles.Dispose();
        LanguageIndex?.Dispose();
    }

    /// <summary>
    /// A Brain connected: it gets the problem counts at once (when this editor pushes them); the unsaved files it reads
    /// itself, so only later changes to them are pushed.
    /// </summary>
    public async Task OnBrainConnectedAsync(CancellationToken ct)
    {
        try
        {
            await _dirtyFiles.ResetAsync(ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _log($"Reading the unsaved files failed: {ex.Message}");
        }
        if (_capabilities.ProblemsPush) await _problems.PushNowAsync(ct).ConfigureAwait(false);
    }

    /// <summary>
    /// The shape of the last symbol-map request per workspace folder (its scopes and exclusions), kept for the app's life:
    /// a background build after the editor reconnects (a window reload) outlines the same files, the scopes first.
    /// </summary>
    private static readonly ConcurrentDictionary<string, (IReadOnlyList<string>? Excludes, IReadOnlyList<string>? Scopes)> LastSymbolMapRequest = new(StringComparer.OrdinalIgnoreCase);

    private readonly object _warmupLock = new();
    private CancellationTokenSource? _warmup;

    /// <summary>
    /// Builds the workspace outline in the background, as a request builds it (the last request's scopes and exclusions
    /// in this workspace, if any), so the app's first task finds it cached: what VS Code Hands' startup warm-up did, now
    /// that the outline cache is in this host. One at a time; a symbol-map request stops it and outlines the rest itself,
    /// the files already built from the cache. Ends with <paramref name="ct"/> (the editor session). Never throws.
    /// </summary>
    public Task WarmSymbolMapAsync(CancellationToken ct)
    {
        CancellationTokenSource cts;
        lock (_warmupLock)
        {
            if (_warmup != null) return Task.CompletedTask;
            cts = _warmup = CancellationTokenSource.CreateLinkedTokenSource(ct);
        }
        return Task.Run(async () =>
        {
            try
            {
                var workspace = await _editor.GetWorkspaceAsync(cts.Token).ConfigureAwait(false);
                if (workspace.Roots.Count == 0) return;
                LastSymbolMapRequest.TryGetValue(workspace.Roots[0], out var last);
                _log("Building the workspace outline in the background.");
                await _symbolMap.BuildAsync(SymbolMap.DefaultMaxFiles, last.Excludes, last.Scopes, cts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cts.IsCancellationRequested)
            {
                _log("Background outline build stopped (a request took over, or the editor left).");
            }
            catch (Exception ex)
            {
                _log($"Background outline build failed: {ex.Message}");
            }
            finally
            {
                lock (_warmupLock)
                {
                    if (ReferenceEquals(_warmup, cts)) _warmup = null;
                }
                cts.Dispose();
            }
        });
    }

    private void StopSymbolMapWarmup()
    {
        CancellationTokenSource? running;
        lock (_warmupLock) running = _warmup;
        try
        {
            running?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // It finished meanwhile.
        }
    }

    public CommandRouter CreateRouter()
    {
        var router = CreateWorkspaceRouter();
        _edits.Register(router);
        if (_editor is IEditorReveal reveal)
        {
            // The app raised the window that holds the editor; the plugin brings its own tab or pane forward in it.
            router.Register(RevealMethod, async (p, ct) =>
            {
                int deadline = p.Get("deadlineMs") is { ValueKind: JsonValueKind.Number } d && d.TryGetInt32(out int ms) && ms is > 0 and <= 60_000 ? ms : 2_000;
                return await reveal.RevealAsync(deadline, ct).ConfigureAwait(false);
            });
        }
        if (_editor is IEditorWindowActivation activation) WindowActivationCommands.Register(router, activation);
        if (ReloadWindow is { } reload)
        {
            router.Register("window/reload", async (p, ct) => await reload(p.OptionalBool("discardUnsaved"), ct).ConfigureAwait(false));
        }
        return router;
    }

    private CommandRouter CreateWorkspaceRouter() => new CommandRouter()
        .Register("host/getInfo", GetHostInfoAsync)
        .Register("window/closeAnswer", p =>
        {
            CloseRequests.Receive(p.OptionalBool("closing"));
            return true;
        })
        .Register("workspace/getWorkspaceInfo", GetWorkspaceInfoAsync)
        .Register("workspace/getActiveFile", GetActiveFileAsync)
        .Register("workspace/readFile", ReadFileAsync)
        .Register("workspace/readFilesBatch", ReadFilesBatchAsync)
        .Register("workspace/grepSearch", GrepSearchAsync)
        .Register("workspace/listDirtyFiles", ListDirtyFilesAsync)
        .Register("workspace/saveAll", SaveAllAsync)
        .Register("editor/navigateAndSelect", NavigateAndSelectAsync)
        .Register("workspace/getSymbolMap", GetSymbolMapAsync)
        .Register("workspace/findReferenceExcerpts", FindReferenceExcerptsAsync)
        .Register("workspace/getSymbolCallEdges", GetSymbolCallEdgesAsync)
        .Register("workspace/getKnowledge", GetKnowledgeAsync)
        .Register("workspace/getDiagnostics", GetDiagnosticsAsync)
        .Register("workspace/getProblems", (p, ct) => Boxed(_problems.GetProblemsAsync(p.OptionalBool("includeWarnings"), ct)))
        .Register("workspace/restartLanguageServer", async (_, ct) =>
            _editor is IEditorRestartLanguageServer { CanRestartLanguageServer: true } restart && await restart.RestartLanguageServerAsync(ct).ConfigureAwait(false))
        .Register("scm/showCommitChanges", ShowCommitChangesAsync);

    private async Task<object?> GetDiagnosticsAsync(RpcParams p, CancellationToken ct)
    {
        var paths = new List<string>();
        foreach (string requested in p.RequireStringArray("filePaths")) paths.Add(await _files.RequireAllowedAsync(requested, ct).ConfigureAwait(false));
        return await _problems.GetDiagnosticsAsync(paths, ct).ConfigureAwait(false);
    }

    private async Task<object?> ShowCommitChangesAsync(RpcParams p, CancellationToken ct)
    {
        if (!_capabilities.DiffView) throw new RpcException(RpcException.MethodNotFound, "Method not found: scm/showCommitChanges");
        return await _commitDiff.ShowAsync(p, ct).ConfigureAwait(false);
    }

    private static async Task<object?> Boxed<T>(Task<T> task) => await task.ConfigureAwait(false);

    /// <summary>Told the agent-harness file that stands in as workspace knowledge (the editor may tell the user once).</summary>
    public Action<string>? HarnessKnowledgeUsed { get; set; }

    /// <summary>
    /// Knowledge files from the root of the repository the workspace folder is part of, when the user opted in
    /// (<see cref="RepositoryContext"/>); sent after the folder's own.
    /// </summary>
    public Func<CancellationToken, Task<IReadOnlyList<KnowledgeFile>>>? RepositoryKnowledge { get; set; }

    /// <summary>
    /// The language-index check (<see cref="LanguageIndexWatch"/>): a reference lookup that leaves symbols unresolved asks
    /// it to check again, and its answer carries the last status while projects are not loaded. Disposed with this.
    /// </summary>
    public LanguageIndexWatch? LanguageIndex { get; set; }

    /// <summary>The core knowledge files the user listed in the app for a workspace folder, relative to it.</summary>
    public Func<string, CancellationToken, Task<IReadOnlyList<string>>>? CoreKnowledgeFiles { get; set; }

    /// <summary>
    /// Restarts the editor window with a fresh Hands (<c>window/reload</c>); set only for automation windows, which hold
    /// no user work. Takes discardUnsaved; answers { scheduled, discarded }.
    /// </summary>
    public Func<bool, CancellationToken, Task<object>>? ReloadWindow { get; set; }

    private async Task<object?> GetSymbolMapAsync(RpcParams p, CancellationToken ct)
    {
        int maxFiles = p.Get("maxFiles") is { ValueKind: JsonValueKind.Number } m && m.TryGetInt32(out int n) && n > 0 ? n : SymbolMap.DefaultMaxFiles;
        // No maxListedFilesPerFolder (an older app, or not a positive number): the file-kind table's limit.
        int? foldOver = p.Get("maxListedFilesPerFolder") is { ValueKind: JsonValueKind.Number } f && f.TryGetInt32(out int fold) && fold > 0 ? fold : null;
        // The request takes over from a background build: what that built is reused from the cache.
        StopSymbolMapWarmup();
        var excludes = Strings(p, "customExcludes");
        var scopes = Strings(p, "scopePatterns");
        if ((await _editor.GetWorkspaceAsync(ct).ConfigureAwait(false)).Roots is { Count: > 0 } roots) LastSymbolMapRequest[roots[0]] = (excludes, scopes);
        // No activeReferenceRuleIds (or none): every rule of .contrepoint/references.json applies, as in VS Code Hands.
        return await Task.Run(() => _symbolMap.BuildAsync(maxFiles, excludes, scopes, Strings(p, "activeReferenceRuleIds"), foldOver, ct), ct).ConfigureAwait(false);
    }

    private async Task<object?> FindReferenceExcerptsAsync(RpcParams p, CancellationToken ct)
    {
        var symbols = p.RequireStringArray("symbols");
        int contextLines = RequireInt(p, "contextLines");
        int maxPerSymbol = RequireInt(p, "maxPerSymbol");
        var found = await _references.FindAsync(symbols, contextLines, maxPerSymbol, ct).ConfigureAwait(false);
        // A symbol the index does not know, or did not answer for in time, may mean projects stopped loading or are still
        // loading: the status the answer carries is checked again.
        if (LanguageIndex is not { } index) return found;
        if (found.UnresolvedSymbols.Count > 0 || found.NotCheckedSymbols is { Count: > 0 }) index.RecheckSoon();
        return index.Incomplete is { } incomplete ? found with { LanguageIndex = incomplete } : found;
    }

    private async Task<object?> GetSymbolCallEdgesAsync(RpcParams p, CancellationToken ct)
    {
        if (p.Get("targets") is not { ValueKind: JsonValueKind.Array } array)
        {
            throw RpcException.MissingParameter("targets");
        }

        var targets = new List<ArchCallEdgeTarget>();
        foreach (var item in array.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object) continue;
            string filePath = item.TryGetProperty("filePath", out var fp) && fp.ValueKind == JsonValueKind.String ? fp.GetString() ?? "" : "";
            string symbolPath = item.TryGetProperty("symbolPath", out var sp) && sp.ValueKind == JsonValueKind.String ? sp.GetString() ?? "" : "";
            if (!string.IsNullOrWhiteSpace(symbolPath))
            {
                targets.Add(new ArchCallEdgeTarget(filePath, symbolPath));
            }
        }

        int maxPerTarget = p.Get("maxReferencesPerTarget") is { ValueKind: JsonValueKind.Number } m && m.TryGetInt32(out int v) && v > 0
            ? v
            : 50;
        // An older Brain sends no budget: the default one bounds the work all the same.
        int budgetMs = p.Get("budgetMs") is { ValueKind: JsonValueKind.Number } b && b.TryGetInt32(out int ms) && ms > 0
            ? ms
            : ArchCallEdgesRequest.DefaultBudgetMs;

        return await _archCallEdges.ResolveAsync(targets, maxPerTarget, budgetMs, ct).ConfigureAwait(false);
    }

    private async Task<object?> GetKnowledgeAsync(RpcParams p, CancellationToken ct)
    {
        var workspace = await _editor.GetWorkspaceAsync(ct).ConfigureAwait(false);
        string? root = workspace.Roots.FirstOrDefault();
        var core = root != null && CoreKnowledgeFiles is { } listed ? await listed(root, ct).ConfigureAwait(false) : null;
        IEnumerable<KnowledgeFile> files = WorkspaceKnowledge.Read(root, _log, HarnessKnowledgeUsed, core);
        if (RepositoryKnowledge is { } repository) files = files.Concat(await repository(ct).ConfigureAwait(false));
        return new { files = files.Select(f => new { relativePath = f.RelativePath, content = f.Content }) };
    }

    private static IReadOnlyList<string>? Strings(RpcParams p, string name) =>
        p.Get(name) is { ValueKind: JsonValueKind.Array } array
            ? array.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String).Select(e => e.GetString()!).Where(s => s.Trim().Length > 0).ToList()
            : null;

    private static int RequireInt(RpcParams p, string name) =>
        p.Get(name) is { ValueKind: JsonValueKind.Number } v && v.TryGetInt32(out int value) ? value : throw RpcException.MissingParameter(name);

    private async Task<object?> GetHostInfoAsync(RpcParams p, CancellationToken ct)
    {
        try
        {
            AppDescribed?.Invoke(ReadAppDescription(p));
        }
        catch (Exception ex)
        {
            _log($"Reading the app's description failed: {ex.Message}");
        }
        var id = _editor.Identity;
        var workspace = await _editor.GetWorkspaceAsync(ct).ConfigureAwait(false);
        return new HostInfoPayload(id.HostKind, id.HostName, id.HostVersion, id.HandsVersion, ProtocolVersion, id.Pid,
            workspace.Name, workspace.Roots, _capabilities, _keys);
    }

    /// <summary>The app's host/getInfo parameters (all optional); null when it sent none.</summary>
    internal static HostInfoRequest? ReadAppDescription(RpcParams p)
    {
        if (!p.IsObject) return null;
        int? Int(string name) => p.Get(name) is { ValueKind: JsonValueKind.Number } v && v.TryGetInt32(out int n) ? n : null;
        return new HostInfoRequest(p.OptionalString("appVersion"), Int("protocolVersion"), Int("appPid"));
    }

    private async Task<object?> GetWorkspaceInfoAsync(RpcParams p, CancellationToken ct)
    {
        var workspace = await _editor.GetWorkspaceAsync(ct).ConfigureAwait(false);
        return workspace.Roots.Count == 0
            ? WorkspaceInfoPayload.Empty
            : new WorkspaceInfoPayload(true, workspace.Roots[0], workspace.Name);
    }

    private async Task<object?> GetActiveFileAsync(RpcParams p, CancellationToken ct)
    {
        var active = await _editor.GetActiveEditorAsync(ct).ConfigureAwait(false)
            ?? throw new RpcException(RpcException.InternalError, "No active editor found.");
        var doc = active.Document;
        return new
        {
            filePath = doc.FilePath,
            version = doc.Version,
            isDirty = doc.IsDirty,
            cursorLine = active.Cursor.Line,
            cursorCharacter = active.Cursor.Character,
            selectedText = active.SelectedText,
            totalLines = active.LineCount,
            content = doc.Text,
        };
    }

    private async Task<object?> ReadFileAsync(RpcParams p, CancellationToken ct)
    {
        string requested = p.RequireString("filePath");
        string path = await _files.RequireAllowedAsync(requested, ct).ConfigureAwait(false);
        var (text, version) = await _files.ReadLiveAsync(path, ct).ConfigureAwait(false);
        return new { filePath = requested, version, content = text };
    }

    private async Task<object?> ReadFilesBatchAsync(RpcParams p, CancellationToken ct)
    {
        var files = new List<object>();
        foreach (string requested in p.RequireStringArray("filePaths"))
        {
            try
            {
                string path = await _files.RequireAllowedAsync(requested, ct).ConfigureAwait(false);
                var (text, _) = await _files.ReadLiveAsync(path, ct).ConfigureAwait(false);
                files.Add(new { filePath = requested, content = text });
            }
            catch (Exception ex) when (ex is RpcException or System.IO.IOException or UnauthorizedAccessException)
            {
                // A file that is refused or cannot be read is left out of a batch; the others are still read.
            }
        }
        return new { files };
    }

    private async Task<object?> GrepSearchAsync(RpcParams p, CancellationToken ct)
    {
        var matches = await _files.GrepAsync(p.RequireString("query"), ct).ConfigureAwait(false);
        return new { matches = matches.Select(m => new { file = m.File, line = m.Line, text = m.Text }) };
    }

    private async Task<object?> ListDirtyFilesAsync(RpcParams p, CancellationToken ct) =>
        new DirtyFilesPayload(await _editor.GetDirtyFilesAsync(ct).ConfigureAwait(false));

    private async Task<object?> SaveAllAsync(RpcParams p, CancellationToken ct)
    {
        bool saved = await _editor.SaveAllAsync(ct).ConfigureAwait(false);
        var remaining = await _editor.GetDirtyFilesAsync(ct).ConfigureAwait(false);
        return new SaveAllResultPayload(saved && remaining.Count == 0, remaining);
    }

    /// <summary>
    /// Opens the file and selects where a change would go, as VS Code Hands does: for a change, where the locator
    /// places it; otherwise the anchor's text, else the symbol's name.
    /// </summary>
    private async Task<object?> NavigateAndSelectAsync(RpcParams p, CancellationToken ct)
    {
        string path = await _files.RequireAllowedAsync(p.RequireString("filePath"), ct).ConfigureAwait(false);
        string? anchor = p.OptionalString("searchAnchor")?.Trim();
        string? symbol = p.OptionalString("targetSymbol")?.Trim();
        string action = p.OptionalString("action")?.Trim() ?? "";

        var document = await _editor.ShowDocumentAsync(path, ct).ConfigureAwait(false);

        // "Locate" (the Architecture tab's Code / anchor links): a dotted symbol path ("Type.Member") through the
        // document's symbols; an empty path opens the file at the top.
        if (action == "Locate")
        {
            string symbolPath = !string.IsNullOrEmpty(symbol) ? symbol! : anchor ?? string.Empty;
            if (symbolPath.Length == 0)
            {
                await _editor.SelectAsync(path, TextRange.At(new TextPosition(0, 0)), ct).ConfigureAwait(false);
                return Navigated(0);
            }

            var symbols = await SymbolMap.DocumentSymbolsAsync(_editor, path, document.Text, ct).ConfigureAwait(false);
            if (FindSymbolByPath(symbols, symbolPath) is { } found)
            {
                await _editor.SelectAsync(path, found.SelectionRange, ct).ConfigureAwait(false);
                return Navigated(found.SelectionRange.Start.Line);
            }
            return new { success = false, reason = $"Opened {System.IO.Path.GetFileName(path)} but did not find '{symbolPath}' in it." };
        }

        if (action is "ReplaceFile" or "DeleteFile")
        {
            await _editor.SelectAsync(path, TextRange.At(new TextPosition(0, 0)), ct).ConfigureAwait(false);
            return Navigated(0);
        }

        if (action.Length > 0 && action != "CreateFile" && (!string.IsNullOrEmpty(anchor) || !string.IsNullOrEmpty(symbol)))
        {
            var located = await Task.Run(() => LocateForNavigation(document, path, action, anchor, symbol), ct).ConfigureAwait(false);
            if (located is { } range)
            {
                await _editor.SelectAsync(path, range, ct).ConfigureAwait(false);
                return Navigated(range.Start.Line);
            }
        }

        if (!string.IsNullOrEmpty(anchor) && await Task.Run(() => _locator.FindAnchor(document, anchor!), ct).ConfigureAwait(false) is { } span)
        {
            await _editor.SelectAsync(path, span, ct).ConfigureAwait(false);
            return Navigated(span.Start.Line);
        }

        if (!string.IsNullOrEmpty(symbol) && await Task.Run(() => _locator.FindAnchor(document, symbol!), ct).ConfigureAwait(false) is { } name)
        {
            await _editor.SelectAsync(path, TextRange.At(name.Start), ct).ConfigureAwait(false);
            return Navigated(name.Start.Line);
        }

        return new { success = false, reason = "Opened the file but found neither the anchor nor the symbol." };
    }

    /// <summary>Where the locator would place a change (Arm & Locate rules), or null when it cannot place it.</summary>
    private TextRange? LocateForNavigation(OpenDocument document, string path, string action, string? anchor, string? symbol)
    {
        try
        {
            var result = _locator.LocateAndPlan(document, null, new Core.LocateMutationPayload("peek", path, action, TargetSymbol: symbol, Anchor: anchor ?? ""), Core.PlanMode.Arm);
            return result.Plan is Core.EditPlan plan ? CoreLocator.ToTextRange(plan.LocatedRange) : null;
        }
        catch (RpcException)
        {
            return null; // fall through to the plain anchor search
        }
    }

    private static object Navigated(int zeroBasedLine) => new { success = true, navigatedLine = zeroBasedLine + 1 };

    /// <summary>The symbol at a dotted path ("RunChannels.BroadcastMapGenerated"); see <see cref="SymbolPathText.Find"/>.</summary>
    internal static DocumentSymbol? FindSymbolByPath(IReadOnlyList<DocumentSymbol>? symbols, string symbolPath) =>
        SymbolPathText.Find(symbols, symbolPath);
}
