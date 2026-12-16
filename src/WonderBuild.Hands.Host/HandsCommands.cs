using System;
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
    private readonly SymbolMap _symbolMap;
    private readonly ReferenceExcerpts _references;
    private readonly ArchCallEdges _archCallEdges;
    private readonly Problems _problems;
    private readonly CommitDiff _commitDiff;
    private readonly DirtyFilesWatch _dirtyFiles;
    private readonly Action<string> _log;

    public HandsCommands(IEditorHost editor, CoreLocator locator, HostCapabilities capabilities, Action<string>? log = null, EditQueue? editQueue = null, SettleTiming? diagnosticsSettle = null, TimeSpan? problemsPushDebounce = null, HostClock? time = null, TimeSpan? dirtyFilesDebounce = null, EditorKeys? keys = null)
    {
        _editor = editor;
        _keys = keys;
        _locator = locator;
        _files = new WorkspaceFiles(editor);
        _capabilities = capabilities;
        var write = log ?? (_ => { });
        _log = write;
        _symbolMap = new SymbolMap(editor, locator, write);
        _references = new ReferenceExcerpts(editor, write);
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
        Tracker.Dispose();
        _problems.Dispose();
        _dirtyFiles.Dispose();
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

    /// <summary>Extra knowledge files from the editor's settings (VS Code's wb.knowledgeFiles), relative to the workspace.</summary>
    public Func<IReadOnlyList<string>>? KnowledgeFiles { get; set; }

    /// <summary>
    /// Restarts the editor window with a fresh Hands (<c>window/reload</c>); set only for automation windows, which hold
    /// no user work. Takes discardUnsaved; answers { scheduled, discarded }.
    /// </summary>
    public Func<bool, CancellationToken, Task<object>>? ReloadWindow { get; set; }

    // The reference-rules notice is logged once per editor connection, not on every symbol map.
    private int _referenceRulesNoted;

    private async Task<object?> GetSymbolMapAsync(RpcParams p, CancellationToken ct)
    {
        int maxFiles = p.Get("maxFiles") is { ValueKind: JsonValueKind.Number } m && m.TryGetInt32(out int n) && n > 0 ? n : SymbolMap.DefaultMaxFiles;
        if (p.Get("activeReferenceRuleIds") is { ValueKind: JsonValueKind.Array } rules && rules.GetArrayLength() > 0
            && Interlocked.Exchange(ref _referenceRulesNoted, 1) == 0)
        {
            _log("Reference rules (.contrepoint/references.json) are not applied by this Hands yet; outlines carry no reference hints.");
        }
        return await Task.Run(() => _symbolMap.BuildAsync(maxFiles, Strings(p, "customExcludes"), Strings(p, "scopePatterns"), ct), ct).ConfigureAwait(false);
    }

    private async Task<object?> FindReferenceExcerptsAsync(RpcParams p, CancellationToken ct)
    {
        var symbols = p.RequireStringArray("symbols");
        int contextLines = RequireInt(p, "contextLines");
        int maxPerSymbol = RequireInt(p, "maxPerSymbol");
        return await _references.FindAsync(symbols, contextLines, maxPerSymbol, ct).ConfigureAwait(false);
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
        var files = WorkspaceKnowledge.Read(workspace.Roots.FirstOrDefault(), _log, HarnessKnowledgeUsed, KnowledgeFiles?.Invoke());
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
            string path = await _files.RequireAllowedAsync(requested, ct).ConfigureAwait(false);
            try
            {
                var (text, _) = await _files.ReadLiveAsync(path, ct).ConfigureAwait(false);
                files.Add(new { filePath = requested, content = text });
            }
            catch (Exception ex) when (ex is RpcException or System.IO.IOException or UnauthorizedAccessException)
            {
                // A file that cannot be read is left out of a batch.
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
            var result = _locator.Call("locator/locateAndPlan", new
            {
                document = CoreLocator.Wire(document),
                symbols = Array.Empty<object>(),
                payload = new { mutationId = "peek", filePath = path, action, targetSymbol = symbol, anchor = anchor ?? "" },
                mode = "arm",
            });
            var plan = result.GetProperty("plan");
            return plan.GetProperty("ok").GetBoolean() && plan.TryGetProperty("locatedRange", out var range) && range.ValueKind == JsonValueKind.Object
                ? CoreLocator.ReadRange(range)
                : null;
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
