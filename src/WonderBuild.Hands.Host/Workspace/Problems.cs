using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using WonderBuild.Core.Ipc;
using WonderBuild.Hands.Host.Editor;

namespace WonderBuild.Hands.Host.Workspace;

/// <summary>
/// The editor's errors and warnings as the Brain asks for them (VS Code Hands: problemsCommands.ts and
/// diagnosticsCommands.ts): the whole problems list, a few files' errors, and the counts pushed when they change.
/// The same problem often appears twice (a language service and a build both report it), so entries are counted and
/// copied once per file, position, severity, code and message.
/// </summary>
public sealed class Problems : IDisposable
{
    public const string ChangedNotification = "workspace/problemsChanged";

    /// <summary>Errors are read once the editor's diagnostics have been quiet a while (they arrive in bursts after an edit).</summary>
    public static readonly SettleTiming DefaultSettle = new(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(12));

    /// <summary>
    /// The wait when the editor says no diagnostic source serves any of the files: short, not none, since a language
    /// server can attach a moment after a file opens.
    /// </summary>
    public static readonly SettleTiming NoSourceSettle = new(TimeSpan.FromMilliseconds(300), TimeSpan.FromMilliseconds(300), TimeSpan.FromMilliseconds(300));

    /// <summary>Counts are pushed once the problems list pauses.</summary>
    public static readonly TimeSpan PushDebounce = TimeSpan.FromMilliseconds(400);

    private static readonly Regex QuotedIdentifier = new(@"['""`]([A-Za-z_$][\w$]*)['""`]", RegexOptions.Compiled);

    private readonly IEditorHost _editor;
    private readonly Action<string, object?> _notify;
    private readonly SettleTiming _settle;
    private readonly TimeSpan _pushDebounce;
    private readonly object _gate = new();
    /// <summary>One timer, moved on by each change (Change), so a burst of changes leaves no timers behind.</summary>
    private readonly Timer _pushTimer;
    private ProblemsSummaryPayload? _lastPushed;
    /// <summary>Counts the fetches of the counts; only the latest started may push (see <see cref="TryPush"/>).</summary>
    private long _fetches;
    /// <summary>A Brain connected: the next push goes out even when the counts equal the last pushed.</summary>
    private bool _forcePush;
    private bool _disposed;

    public Problems(IEditorHost editor, Action<string, object?> notify, SettleTiming? settle = null, TimeSpan? pushDebounce = null)
    {
        _editor = editor;
        _notify = notify;
        _settle = settle ?? DefaultSettle;
        _pushDebounce = pushDebounce ?? PushDebounce;
        _pushTimer = new Timer(_ => _ = PushIfChangedAsync(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        _editor.ProblemsChanged += OnProblemsChanged;
    }

    public void Dispose()
    {
        _editor.ProblemsChanged -= OnProblemsChanged;
        lock (_gate)
        {
            _disposed = true;
            _pushTimer.Dispose();
        }
    }

    /// <summary>Distinct errors (and warnings when asked), errors first, then by file, line and column.</summary>
    public async Task<ProblemsPayload> GetProblemsAsync(bool includeWarnings, CancellationToken ct)
    {
        var workspace = await _editor.GetWorkspaceAsync(ct).ConfigureAwait(false);
        var problems = Distinct(await _editor.GetProblemsAsync(ct).ConfigureAwait(false))
            .Where(d => includeWarnings || d.Severity == DiagnosticSeverity.Error)
            .Select(d => new WorkspaceProblem(RelativePath(d.FilePath, workspace.Roots), d.Line + 1, d.Column + 1, d.Severity == DiagnosticSeverity.Warning, d.Code, Fold(d.Message)))
            .OrderBy(p => p.IsWarning).ThenBy(p => p.FilePath, StringComparer.Ordinal).ThenBy(p => p.Line).ThenBy(p => p.Column)
            .ToList();
        return new ProblemsPayload(problems);
    }

    /// <summary>The error and warning counts now.</summary>
    public async Task<ProblemsSummaryPayload> SummaryAsync(CancellationToken ct)
    {
        var all = Distinct(await _editor.GetProblemsAsync(ct).ConfigureAwait(false));
        return new ProblemsSummaryPayload(
            all.Count(d => d.Severity == DiagnosticSeverity.Error),
            all.Count(d => d.Severity == DiagnosticSeverity.Warning),
            _editor is IEditorRestartLanguageServer { CanRestartLanguageServer: true });
    }

    /// <summary>
    /// Sends the counts whether or not they changed (a Brain just connected). A fetch started meanwhile sends its newer
    /// counts in their place.
    /// </summary>
    public async Task PushNowAsync(CancellationToken ct)
    {
        long fetch;
        lock (_gate)
        {
            fetch = ++_fetches;
            _forcePush = true;
        }
        ProblemsSummaryPayload summary;
        try
        {
            summary = await SummaryAsync(ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The editor went away meanwhile, or did not answer: the next change, or the next connection, pushes them.
            return;
        }
        TryPush(fetch, summary);
    }

    /// <summary>
    /// The errors of the given files, once the editor's diagnostics have settled. An error is flagged as depending on
    /// generated code when a name it quotes is declared, among files of its kind, only in generated files: generated
    /// files are refreshed only by a build, so right after an edit such an error may be stale. When the editor says no
    /// diagnostic source serves any of the files, the wait is <see cref="NoSourceSettle"/>, and the usual one after all if
    /// a source has attached meanwhile.
    /// </summary>
    public async Task<DiagnosticsPayload> GetDiagnosticsAsync(IReadOnlyList<string> fullPaths, CancellationToken ct)
    {
        if (_editor is IDiagnosticSourceCheck sources && await NoFileHasSourceAsync(sources, fullPaths, ct).ConfigureAwait(false))
        {
            await WaitForQuietAsync(NoSourceSettle, ct).ConfigureAwait(false);
            if (!await NoFileHasSourceAsync(sources, fullPaths, ct).ConfigureAwait(false)) await WaitForQuietAsync(_settle, ct).ConfigureAwait(false);
        }
        else
        {
            await WaitForQuietAsync(_settle, ct).ConfigureAwait(false);
        }
        var workspace = await _editor.GetWorkspaceAsync(ct).ConfigureAwait(false);
        var generated = new GeneratedLookup(_editor);
        var errors = new List<WorkspaceDiagnostic>();
        foreach (string path in fullPaths)
        {
            foreach (var d in Distinct(await _editor.GetFileDiagnosticsAsync(path, ct).ConfigureAwait(false)))
            {
                if (d.Severity != DiagnosticSeverity.Error) continue;
                bool stale = await generated.MentionsGeneratedOnlyNameAsync(d.Message, Path.GetExtension(path), ct).ConfigureAwait(false);
                errors.Add(new WorkspaceDiagnostic(RelativePath(path, workspace.Roots), d.Line + 1, d.Code, d.Message, stale));
            }
        }
        return new DiagnosticsPayload(errors);
    }

    /// <summary>Identifiers a diagnostic message quotes, e.g. 'maxTotal' and 'ReferenceExcerptsRequest'.</summary>
    public static IReadOnlyList<string> QuotedIdentifiers(string message) =>
        QuotedIdentifier.Matches(message).Cast<Match>().Select(m => m.Groups[1].Value).Distinct().ToList();

    /// <summary>True when there are files and the editor says no diagnostic source serves any of them; asks until one is served.</summary>
    private static async Task<bool> NoFileHasSourceAsync(IDiagnosticSourceCheck sources, IReadOnlyList<string> fullPaths, CancellationToken ct)
    {
        if (fullPaths.Count == 0) return false;
        foreach (string path in fullPaths)
        {
            if (!(await sources.GetFileDiagnosticsWithSourceAsync(path, ct).ConfigureAwait(false)).NoSource) return false;
        }
        return true;
    }

    /// <summary>Resolves once no change was signalled for the quiet time (never before the minimum), or at the maximum.</summary>
    private async Task WaitForQuietAsync(SettleTiming settle, CancellationToken ct)
    {
        var started = DateTime.UtcNow;
        long lastChange = started.Ticks;
        void Changed() => Interlocked.Exchange(ref lastChange, DateTime.UtcNow.Ticks);
        _editor.ProblemsChanged += Changed;
        try
        {
            while (true)
            {
                var now = DateTime.UtcNow;
                bool settled = now - started >= settle.Minimum && now - new DateTime(Interlocked.Read(ref lastChange)) >= settle.Quiet;
                if (settled || now - started >= settle.Maximum) return;
                await Task.Delay(100, ct).ConfigureAwait(false);
            }
        }
        finally
        {
            _editor.ProblemsChanged -= Changed;
        }
    }

    private void OnProblemsChanged()
    {
        lock (_gate)
        {
            if (!_disposed) _pushTimer.Change(_pushDebounce, Timeout.InfiniteTimeSpan);
        }
    }

    private async Task PushIfChangedAsync()
    {
        long fetch;
        lock (_gate)
        {
            if (_disposed) return;
            fetch = ++_fetches;
        }
        try
        {
            TryPush(fetch, await SummaryAsync(CancellationToken.None).ConfigureAwait(false));
        }
        catch (Exception)
        {
            // The next change pushes again.
        }
    }

    /// <summary>
    /// Pushes the counts a fetch read, unless a fetch started after it (its counts are newer, and it pushes them).
    /// INVARIANT: a slow fetch that finishes late never overwrites a newer result: the Brain's last count is the latest.
    /// </summary>
    private void TryPush(long fetch, ProblemsSummaryPayload summary)
    {
        lock (_gate)
        {
            if (_disposed || fetch != _fetches) return;
            if (!_forcePush && _lastPushed != null && _lastPushed.Equals(summary)) return;
            _forcePush = false;
            _lastPushed = summary;
        }
        _notify(ChangedNotification, summary);
    }

    private static List<EditorDiagnostic> Distinct(IEnumerable<EditorDiagnostic> diagnostics)
    {
        var seen = new HashSet<string>();
        return diagnostics
            .Where(d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning)
            .Where(d => seen.Add($"{PathPatterns.Posix(d.FilePath).ToLowerInvariant()}|{d.Line}|{d.Column}|{d.Severity}|{d.Code}|{Fold(d.Message)}"))
            .ToList();
    }

    private static string Fold(string message) =>
        string.Join(" ", message.Split('\n').Select(p => p.Trim()).Where(p => p.Length > 0));

    /// <summary>The path relative to the workspace folder holding it, with forward slashes; the full path when none does.</summary>
    private static string RelativePath(string path, IReadOnlyList<string> roots)
    {
        foreach (string root in roots)
        {
            string folder = WorkspaceFiles.Normalize(root).TrimEnd('\\', '/');
            if (WorkspaceFiles.IsInside(path, new[] { folder }) && !WorkspaceFiles.SamePath(path, folder))
            {
                return PathPatterns.Posix(WorkspaceFiles.Normalize(path).Substring(folder.Length + 1));
            }
        }
        return PathPatterns.Posix(path);
    }

    private sealed class GeneratedLookup
    {
        private readonly IEditorHost _editor;
        private readonly Dictionary<string, bool> _names = new(StringComparer.Ordinal);
        private readonly Dictionary<string, bool> _files = new(StringComparer.OrdinalIgnoreCase);

        public GeneratedLookup(IEditorHost editor)
        {
            _editor = editor;
        }

        public async Task<bool> MentionsGeneratedOnlyNameAsync(string message, string fileKind, CancellationToken ct)
        {
            foreach (string name in QuotedIdentifiers(message))
            {
                if (await IsDeclaredOnlyInGeneratedFilesAsync(name, fileKind, ct).ConfigureAwait(false)) return true;
            }
            return false;
        }

        private async Task<bool> IsDeclaredOnlyInGeneratedFilesAsync(string name, string fileKind, CancellationToken ct)
        {
            string key = $"{name}|{fileKind}";
            if (_names.TryGetValue(key, out bool cached)) return cached;
            var files = (await _editor.FindDeclarationFilesAsync(name, ct).ConfigureAwait(false) ?? Array.Empty<string>())
                .Where(f => Path.GetExtension(f).Equals(fileKind, StringComparison.OrdinalIgnoreCase))
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            bool result = files.Count > 0 && files.All(IsGenerated);
            _names[key] = result;
            return result;
        }

        private bool IsGenerated(string path)
        {
            if (_files.TryGetValue(path, out bool cached)) return cached;
            bool result;
            try
            {
                using var reader = new StreamReader(path);
                var head = new List<string>();
                for (int i = 0; i < 6 && reader.ReadLine() is { } line; i++) head.Add(line);
                result = SymbolMap.IsGenerated(string.Join("\n", head));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                result = false;
            }
            _files[path] = result;
            return result;
        }
    }
}

public sealed record SettleTiming(TimeSpan Minimum, TimeSpan Quiet, TimeSpan Maximum);
