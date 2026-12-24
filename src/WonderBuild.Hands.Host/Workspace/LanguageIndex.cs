using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using WonderBuild.Core.Ipc;
using WonderBuild.Hands.Host.Editor;
using WonderBuild.Hands.Host.Symbols;

namespace WonderBuild.Hands.Host.Workspace;

/// <summary>
/// Whether the editor's C# language server has loaded the workspace's projects, as VS Code Hands checks it
/// (languageIndex.ts). A per-file outline works even when no project is loaded, but workspace symbol and reference
/// search then find nothing, so a task plans without callers and tests and nobody is told. So one file per project is
/// probed: a type it declares (the editor's document symbols) must be found by the declaration search
/// (<see cref="IEditorHost.FindDeclarationFilesAsync"/>), in that file. Any cause of a project not loading is caught: an
/// outdated or missing SDK, a server not attached or still blocked on setup, a failed restore or a broken project file.
/// </summary>
public static class LanguageIndex
{
    public const string ChangedNotification = "workspace/languageIndexChanged";

    private const int MaxSolutions = 20;
    private const int MaxProjects = 500;
    private const int MaxSources = 50_000;

    /// <summary>Files tried per project: a file may hold no type (top-level statements, global usings).</summary>
    private const int CandidatesPerProject = 4;

    private static readonly HashSet<string> ExcludedFolders = new(StringComparer.OrdinalIgnoreCase) { "bin", "obj", "node_modules", ".git", ".vs" };
    private static readonly HashSet<int> TypeKinds = new() { SymbolKinds.Class, SymbolKinds.Struct, SymbolKinds.Interface, SymbolKinds.Enum };
    private static readonly Regex UnhelpfulFile = new(@"(^|[\\/])(AssemblyInfo|GlobalUsings)\.cs$|\.(g|designer|generated)\.cs$", RegexOptions.IgnoreCase);
    private static readonly Regex SlnxProject = new("<Project\\s+Path=\"([^\"]+\\.csproj)\"", RegexOptions.IgnoreCase);
    private static readonly Regex SlnProject = new("^Project\\(\"\\{[^}]+\\}\"\\)\\s*=\\s*\"[^\"]*\",\\s*\"([^\"]+\\.csproj)\"", RegexOptions.IgnoreCase | RegexOptions.Multiline);
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    private enum Probe { Loaded, NotLoaded, Unknown }

    /// <summary>
    /// Checks every C# project of the workspace once. Null when the workspace has no C# project. ProjectCount counts the
    /// projects a type could be probed in; a project without one is left out of both counts.
    /// </summary>
    /// <param name="defaultSolution">The editor's setting naming the solution its language server opens (VS Code's
    /// <c>dotnet.defaultSolution</c>): absolute, or relative to the first workspace folder; empty or "disable" for none.</param>
    public static async Task<LanguageIndexStatusPayload?> CheckCSharpAsync(IEditorHost editor, string? defaultSolution, CancellationToken ct)
    {
        var roots = (await editor.GetWorkspaceAsync(ct).ConfigureAwait(false)).Roots;
        if (roots.Count == 0) return null;
        var files = await Task.Run(() => ListFiles(roots, ct), ct).ConfigureAwait(false);

        var found = files.Where(f => f.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase)).Take(MaxProjects).ToList();
        if (found.Count == 0) return null;
        // INVARIANT: only the opened solution's projects are probed: the language server never loads the others, and they
        // would be reported as not loaded for good, making every task that needs usages stop and ask.
        var inSolution = SolutionProjects(roots[0], files, defaultSolution);
        var projects = inSolution != null ? found.Where(p => inSolution.Contains(Key(p))).ToList() : found;
        if (projects.Count == 0) return null;

        var projectDirs = projects.Select(p => Key(Path.GetDirectoryName(p)!)).ToList();
        var sources = GroupByProject(files.Where(f => f.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)).Take(MaxSources), projectDirs);

        int probed = 0;
        bool anyLoaded = false, anyFromEditor = false;
        var unloaded = new List<string>();
        foreach (string project in projects.OrderBy(p => p, StringComparer.Ordinal))
        {
            ct.ThrowIfCancellationRequested();
            var (result, fromEditor) = await ProbeAsync(editor, sources.TryGetValue(Key(Path.GetDirectoryName(project)!), out var list) ? list : new List<string>(), ct).ConfigureAwait(false);
            if (result == Probe.Unknown) continue;
            probed++;
            anyLoaded |= result == Probe.Loaded;
            anyFromEditor |= fromEditor;
            if (result == Probe.NotLoaded) unloaded.Add(RelativeToWorkspace(project, roots));
        }
        // INVARIANT: type names read with the host's own parser prove nothing about the editor until its search finds one
        // of them: an editor with no C# language service finds none, and every project would read as not loaded, making
        // each task that needs usages stop and ask. So that case probed nothing, and the check runs again.
        if (!anyFromEditor && !anyLoaded) probed = 0;
        return new LanguageIndexStatusPayload("csharp", probed, probed == 0 ? new List<string>() : unloaded);
    }

    /// <summary>The C# project paths a .slnx (<c>&lt;Project Path="..."&gt;</c>) or .sln (<c>Project(...) = "name", "path"</c>) lists, as written.</summary>
    public static IReadOnlyList<string> ParseSolutionProjects(string text)
    {
        var paths = new List<string>();
        foreach (Match match in SlnxProject.Matches(text)) paths.Add(match.Groups[1].Value);
        foreach (Match match in SlnProject.Matches(text)) paths.Add(match.Groups[1].Value);
        return paths;
    }

    /// <summary>One line naming the projects, for the editor's warning and the log.</summary>
    public static string Describe(LanguageIndexStatusPayload status)
    {
        var shown = status.UnloadedProjects.Take(5).Select(p => Path.GetFileNameWithoutExtension(p.Replace('\\', '/').Split('/').Last())).ToList();
        string more = status.UnloadedProjects.Count > shown.Count ? $" and {status.UnloadedProjects.Count - shown.Count} more" : "";
        return $"{status.UnloadedProjects.Count} of {status.ProjectCount} C# projects are not loaded in the editor: {string.Join(", ", shown)}{more}";
    }

    /// <summary>
    /// The projects of the solution the language server opens, as keys: the one <paramref name="configured"/> names, else
    /// the solutions at the workspace root, else those anywhere in it (all of them when there are several, so none of
    /// their projects is reported wrongly). Null without a solution: the server then loads every project it finds.
    /// </summary>
    private static HashSet<string>? SolutionProjects(string root, IReadOnlyList<string> files, string? configured)
    {
        string setting = configured?.Trim() ?? "";
        List<string> solutions;
        if (setting.Length > 0 && setting != "disable")
        {
            solutions = new List<string> { Path.IsPathRooted(setting) ? setting : Path.Combine(root, setting) };
        }
        else
        {
            var found = files.Where(f => f.EndsWith(".sln", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".slnx", StringComparison.OrdinalIgnoreCase)).Take(MaxSolutions).ToList();
            var atRoot = found.Where(f => Key(Path.GetDirectoryName(f)!) == Key(root)).ToList();
            solutions = atRoot.Count > 0 ? atRoot : found;
        }
        if (solutions.Count == 0) return null;

        var projects = new HashSet<string>(StringComparer.Ordinal);
        foreach (string solution in solutions)
        {
            string text;
            try
            {
                text = File.ReadAllText(solution, Utf8);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                return null; // an unreadable solution: probe every project rather than guess
            }
            string folder = Path.GetDirectoryName(solution)!;
            foreach (string relative in ParseSolutionProjects(text))
            {
                projects.Add(Key(Path.Combine(folder, relative.Replace('\\', '/'))));
            }
        }
        return projects.Count > 0 ? projects : null;
    }

    /// <summary>The source files keyed by the directory of the nearest project above them, at most a few each.</summary>
    private static Dictionary<string, List<string>> GroupByProject(IEnumerable<string> sources, IReadOnlyList<string> projectDirs)
    {
        var longestFirst = projectDirs.Distinct().OrderByDescending(d => d.Length).ToList();
        var byProject = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (string source in sources.OrderBy(s => s, StringComparer.Ordinal))
        {
            if (UnhelpfulFile.IsMatch(source)) continue;
            string file = Key(source);
            string? owner = longestFirst.FirstOrDefault(dir => file.StartsWith(dir + "/", StringComparison.Ordinal));
            if (owner == null) continue;
            if (!byProject.TryGetValue(owner, out var list)) byProject[owner] = list = new List<string>();
            if (list.Count < CandidatesPerProject) list.Add(source);
        }
        return byProject;
    }

    /// <summary>
    /// Whether the editor's workspace search finds the first type of one of the project's files in that file. The type
    /// name comes from the editor's own symbols; an editor that gives none by design (no provider: Visual Studio leaves
    /// outlines to the host) has it read with the host's C# parser, and its search still decides. FromEditor says which:
    /// an editor that answers "not ready" gets no parse, it is still loading.
    /// </summary>
    private static async Task<(Probe Result, bool FromEditor)> ProbeAsync(IEditorHost editor, IReadOnlyList<string> candidates, CancellationToken ct)
    {
        foreach (string file in candidates)
        {
            var symbols = await editor.GetDocumentSymbolsAsync(file, ct).ConfigureAwait(false);
            bool fromEditor = symbols != null;
            string? typeName = fromEditor ? FirstTypeName(SymbolMap.Capped(symbols)) : HostParsedTypeName(file);
            if (typeName == null) continue;
            var declaring = await editor.FindDeclarationFilesAsync(typeName, ct).ConfigureAwait(false);
            string target = Key(file);
            return (declaring != null && declaring.Any(f => Key(f) == target) ? Probe.Loaded : Probe.NotLoaded, fromEditor);
        }
        return (Probe.Unknown, false);
    }

    /// <summary>The first type the host's C# parser finds in the file on disk; null when it cannot be read or declares none.</summary>
    private static string? HostParsedTypeName(string file)
    {
        try { return FirstTypeName(SymbolMap.Capped(CSharpSymbols.Of(File.ReadAllText(file, Utf8)))); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>The first type declared in the file, looking through namespaces; generic arity and parameters are dropped.</summary>
    private static string? FirstTypeName(IReadOnlyList<DocumentSymbol>? symbols)
    {
        foreach (var symbol in symbols ?? Array.Empty<DocumentSymbol>())
        {
            if (TypeKinds.Contains(symbol.Kind))
            {
                string name = symbol.Name.Split('<', '(')[0].Trim();
                if (name.Length > 0) return name;
            }
            if (FirstTypeName(symbol.Children) is { } nested) return nested;
        }
        return null;
    }

    /// <summary>The workspace's files (absolute), as git lists them or else the disk holds them, build output and dependencies left out.</summary>
    internal static IReadOnlyList<string> ListFiles(IReadOnlyList<string> roots, CancellationToken ct)
    {
        var files = new List<string>();
        foreach (string root in roots)
        {
            ct.ThrowIfCancellationRequested();
            string rootFull = WorkspaceFiles.Normalize(root).TrimEnd('\\', '/');
            if (!Directory.Exists(rootFull)) continue;
            if (GitFileList.For(rootFull) is { } listed)
            {
                foreach (string relative in listed)
                {
                    string[] parts = relative.Split('/');
                    if (parts.Take(parts.Length - 1).Any(ExcludedFolders.Contains)) continue;
                    files.Add(Path.Combine(rootFull, relative.Replace('/', Path.DirectorySeparatorChar)));
                }
                continue;
            }
            Walk(rootFull, files, ct);
        }
        return files;
    }

    private static void Walk(string root, List<string> files, CancellationToken ct)
    {
        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            string folder = pending.Pop();
            try
            {
                files.AddRange(Directory.GetFiles(folder));
                foreach (string sub in Directory.GetDirectories(folder))
                {
                    if (!ExcludedFolders.Contains(Path.GetFileName(sub)) && !WorkspaceFiles.IsLinkedFolder(sub)) pending.Push(sub);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // A folder that cannot be listed holds nothing to probe.
            }
        }
    }

    /// <summary>The path inside the workspace folder that holds it, POSIX; the absolute POSIX path when none does.</summary>
    private static string RelativeToWorkspace(string path, IReadOnlyList<string> roots)
    {
        string posix = path.Replace('\\', '/');
        foreach (string root in roots)
        {
            string folder = root.Replace('\\', '/').TrimEnd('/');
            if (posix.StartsWith(folder + "/", StringComparison.OrdinalIgnoreCase)) return posix.Substring(folder.Length + 1);
        }
        return posix;
    }

    /// <summary>A path compared without case or separator differences ('/' separators, no trailing one, lower case).</summary>
    private static string Key(string path)
    {
        string full;
        try
        {
            full = Path.GetFullPath(path.Replace('/', Path.DirectorySeparatorChar));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            full = path;
        }
        return full.Replace('\\', '/').TrimEnd('/').ToLowerInvariant();
    }
}

/// <summary>When the language-index check runs (languageIndexCheck in VS Code Hands).</summary>
/// <param name="Grace">After the first check starts, projects still loading are not reported this long (a large solution loads for a while).</param>
/// <param name="RecheckIncomplete">The next check while a project is missing (or none could be probed yet).</param>
/// <param name="RecheckComplete">The next check while every project is loaded.</param>
public sealed record LanguageIndexTiming(TimeSpan Grace, TimeSpan RecheckIncomplete, TimeSpan RecheckComplete)
{
    public static LanguageIndexTiming Default { get; } = new(TimeSpan.FromMinutes(2), TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(5));
}

/// <summary>
/// Runs the language-index check on a timer and reports a status when it changes: to the app
/// (<c>workspace/languageIndexChanged</c>) and, when projects stop loading, once as an editor warning. Within the grace
/// period only a complete index is reported (watchLanguageIndex in VS Code Hands).
/// </summary>
public sealed class LanguageIndexWatch : IDisposable
{
    private static readonly TimeSpan RecheckSoonDelay = TimeSpan.FromSeconds(1);

    private readonly Func<CancellationToken, Task<LanguageIndexStatusPayload?>> _check;
    private readonly Action<LanguageIndexStatusPayload> _send;
    private readonly Func<string, CancellationToken, Task> _warn;
    private readonly Action<string> _log;
    private readonly LanguageIndexTiming _timing;
    private readonly HostClock _clock;
    private readonly object _gate = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly Timer _timer;
    private TimeSpan? _startedAt;
    private LanguageIndexStatusPayload? _reported;
    // INVARIANT: true from a check's start until its report is done and the next check is scheduled, so two checks
    // never report at once; a recheck asked for meanwhile is kept in _recheckSoon.
    private bool _running;
    private bool _recheckSoon;
    private bool _disposed;

    /// <param name="check">One check (<see cref="LanguageIndex.CheckCSharpAsync"/>); null when the workspace has no C# project.</param>
    /// <param name="send">Sends a status to the app.</param>
    /// <param name="warn">Shows the editor's warning; cancelled when the watch is disposed.</param>
    public LanguageIndexWatch(
        Func<CancellationToken, Task<LanguageIndexStatusPayload?>> check,
        Action<LanguageIndexStatusPayload> send,
        Func<string, CancellationToken, Task> warn,
        Action<string> log,
        LanguageIndexTiming? timing = null,
        HostClock? clock = null)
    {
        _check = check;
        _send = send;
        _warn = warn;
        _log = log;
        _timing = timing ?? LanguageIndexTiming.Default;
        _clock = clock ?? HostClock.System;
        _timer = new Timer(_ => _ = RunAsync(), null, Timeout.Infinite, Timeout.Infinite);
    }

    /// <summary>The checks run in the editor's workspace, with its setting naming the solution its language server opens.</summary>
    public static LanguageIndexWatch For(IEditorHost editor, Func<string?> defaultSolution, Action<LanguageIndexStatusPayload> send, Action<string> log, LanguageIndexTiming? timing = null) =>
        new(ct => LanguageIndex.CheckCSharpAsync(editor, defaultSolution(), ct),
            send,
            (message, ct) => editor.ShowMessageAsync(message, isWarning: true, ct),
            log,
            timing);

    /// <summary>Starts checking (idempotent): the first time the app connects.</summary>
    public void Start()
    {
        lock (_gate)
        {
            if (_startedAt != null || _disposed) return;
            _startedAt = _clock.Now;
            _timer.Change(TimeSpan.Zero, Timeout.InfiniteTimeSpan);
        }
    }

    /// <summary>Sends the last status again, e.g. when the app connects. Nothing before the first reported check.</summary>
    public void PushNow()
    {
        LanguageIndexStatusPayload? reported;
        lock (_gate) reported = _reported;
        if (reported != null) _send(reported);
    }

    /// <summary>The last reported status when it found projects not loaded; null otherwise.</summary>
    public LanguageIndexStatusPayload? Incomplete
    {
        get
        {
            lock (_gate) return _reported is { UnloadedProjects.Count: > 0 } reported ? reported : null;
        }
    }

    /// <summary>Checks again soon, e.g. after a lookup found nothing (coalesced with a check already pending).</summary>
    public void RecheckSoon()
    {
        lock (_gate)
        {
            if (_startedAt == null || _disposed) return;
            // A check running now schedules the next one when it ends: it does so soon.
            if (_running) _recheckSoon = true;
            else _timer.Change(RecheckSoonDelay, Timeout.InfiniteTimeSpan);
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _timer.Dispose();
        }
        _stop.Cancel();
    }

    private async Task RunAsync()
    {
        lock (_gate)
        {
            if (_running || _disposed) return;
            _running = true;
            _recheckSoon = false;
        }
        TimeSpan? next = null;
        try
        {
            next = await CheckAndReportAsync().ConfigureAwait(false);
        }
        finally
        {
            // Released and scheduled at once: a timer firing in between would find the check running and be lost.
            lock (_gate)
            {
                _running = false;
                if (next is { } delay && !_disposed)
                {
                    if (_recheckSoon && delay > RecheckSoonDelay) delay = RecheckSoonDelay;
                    _timer.Change(delay, Timeout.InfiniteTimeSpan);
                }
            }
        }
    }

    /// <summary>One check and its report; the delay before the next check, or null when the watch stopped.</summary>
    private async Task<TimeSpan?> CheckAndReportAsync()
    {
        LanguageIndexStatusPayload? status = null;
        try
        {
            status = await _check(_stop.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested)
        {
            return null;
        }
        catch (Exception ex)
        {
            _log($"[LanguageIndex] C# project index check failed: {ex.Message}");
        }

        bool inGrace;
        lock (_gate)
        {
            if (_disposed) return null;
            inGrace = _startedAt is { } started && _clock.Now - started < _timing.Grace;
        }
        // INVARIANT: a check that probed no project knows nothing (right after a reload the C# server answers no document
        // symbols yet): reported, it would read as a complete index and a task would go ahead on a broken one.
        if (status is { ProjectCount: 0 })
        {
            _log("[LanguageIndex] No C# project could be probed yet; checking again.");
            return _timing.RecheckIncomplete;
        }
        bool incomplete = status is { UnloadedProjects.Count: > 0 };
        if (status != null && !(incomplete && inGrace)) await ReportAsync(status).ConfigureAwait(false);
        else if (incomplete) _log($"[LanguageIndex] {LanguageIndex.Describe(status!)} (may still be loading).");
        return incomplete ? _timing.RecheckIncomplete : _timing.RecheckComplete;
    }

    private async Task ReportAsync(LanguageIndexStatusPayload status)
    {
        bool wasIncomplete, changed;
        lock (_gate)
        {
            wasIncomplete = _reported is { UnloadedProjects.Count: > 0 };
            changed = _reported == null || _reported.ProjectCount != status.ProjectCount
                || !_reported.UnloadedProjects.SequenceEqual(status.UnloadedProjects, StringComparer.Ordinal);
            _reported = status;
        }
        if (!changed) return;
        _send(status);
        if (status.UnloadedProjects.Count == 0)
        {
            if (wasIncomplete) _log($"[LanguageIndex] All {status.ProjectCount} C# projects are loaded again.");
            return;
        }
        string line = LanguageIndex.Describe(status);
        _log($"[LanguageIndex] {line}. Not loaded: {string.Join(", ", status.UnloadedProjects)}");
        if (wasIncomplete) return;
        try
        {
            await _warn($"Contrepoint: {line}. Contrepoint cannot find usages or tests in them until they load. " +
                "Check the language server's log; an outdated .NET SDK is a common cause.", _stop.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested)
        {
            // The watch stopped (the session ended): no warning to show.
        }
        catch (Exception ex)
        {
            _log($"[LanguageIndex] Showing the warning failed: {ex.Message}");
        }
    }
}
