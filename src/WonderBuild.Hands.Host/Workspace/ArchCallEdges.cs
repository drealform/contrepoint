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

namespace WonderBuild.Hands.Host.Workspace;

/// <summary>
/// Batched exact symbol call-edge resolver (<c>workspace/getSymbolCallEdges</c>) for Architecture DAG L1-Exact
/// Reflexion Divergence. Each target is resolved by identity (its file plus its symbol path, every overload) through the
/// host editor's semantic reference finder (Roslyn <c>SymbolFinder.FindReferencesAsync</c> in Visual Studio), plus
/// Roslyn/LSP document symbols to resolve enclosing caller symbols, including intra-class calls. A target that fails
/// (stale anchor, unreadable file, language service error) is reported as unresolved without affecting the others.
/// </summary>
public sealed class ArchCallEdges
{
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);
    private static readonly Regex GenericArguments = new(@"<[^<>]*>", RegexOptions.Compiled);
    private static readonly Regex Identifier = new(@"[A-Za-z_][A-Za-z0-9_]*", RegexOptions.Compiled);

    private readonly IEditorHost _editor;
    private readonly Action<string> _log;
    private readonly HostClock _time;

    /// <param name="time">The clock the budget is measured and cut on; the system clock when null (tests pass their own).</param>
    public ArchCallEdges(IEditorHost editor, Action<string> log, HostClock? time = null)
    {
        _editor = editor ?? throw new ArgumentNullException(nameof(editor));
        _log = log ?? (_ => { });
        _time = time ?? HostClock.System;
    }

    public Task<ArchCallEdgesPayload> ResolveAsync(
        IReadOnlyList<ArchCallEdgeTarget> targets,
        int maxReferencesPerTarget,
        CancellationToken ct) =>
        ResolveAsync(targets, maxReferencesPerTarget, ArchCallEdgesRequest.DefaultBudgetMs, ct);

    /// <summary>
    /// Resolves the targets in order within <paramref name="budgetMs"/> (the default budget when not positive): no
    /// target starts once it is spent, and the one in flight is cancelled at the deadline (and no longer awaited, should
    /// the language service ignore the token). The payload then holds the edges found so far, <c>truncated</c>, and the
    /// targets not resolved in <c>skippedTargets</c>. Only <paramref name="ct"/> (the server's token) cancels the whole call.
    /// </summary>
    public async Task<ArchCallEdgesPayload> ResolveAsync(
        IReadOnlyList<ArchCallEdgeTarget> targets,
        int maxReferencesPerTarget,
        int budgetMs,
        CancellationToken ct)
    {
        if (targets.Count == 0)
        {
            return new ArchCallEdgesPayload(Array.Empty<ArchCallEdge>(), Array.Empty<string>());
        }

        var budget = TimeSpan.FromMilliseconds(budgetMs > 0 ? budgetMs : ArchCallEdgesRequest.DefaultBudgetMs);
        TimeSpan started = _time.Now;
        int cap = maxReferencesPerTarget > 0 ? maxReferencesPerTarget : 50;
        var workspace = await _editor.GetWorkspaceAsync(ct).ConfigureAwait(false);
        IReadOnlyList<string> roots = workspace.Roots ?? Array.Empty<string>();

        var edges = new List<ArchCallEdge>();
        var unresolved = new List<string>();
        var skipped = new List<string>();
        var seenEdges = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var fileSymbolsCache = new Dictionary<string, List<(DocumentSymbol Symbol, string Path)>>(StringComparer.OrdinalIgnoreCase);

        void SkipFrom(int index)
        {
            for (int k = index; k < targets.Count; k++)
            {
                if (!string.IsNullOrWhiteSpace(targets[k].SymbolPath)) skipped.Add($"{targets[k].FilePath}:{targets[k].SymbolPath}");
            }
        }

        for (int i = 0; i < targets.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var target = targets[i];
            if (string.IsNullOrWhiteSpace(target.SymbolPath))
            {
                unresolved.Add(target.FilePath ?? string.Empty);
                continue;
            }

            string targetKey = $"{target.FilePath}:{target.SymbolPath}";
            TimeSpan remaining = budget - (_time.Now - started);
            if (remaining <= TimeSpan.Zero)
            {
                SkipFrom(i);
                break;
            }

            // The deadline is cut on _time, so a test's clock decides when the budget is spent.
            using var deadline = _time.CancelAfter(remaining);
            using var targetCts = CancellationTokenSource.CreateLinkedTokenSource(ct, deadline.Token);
            try
            {
                var found = await WithinBudgetAsync(
                    ResolveTargetAsync(target, roots, cap, fileSymbolsCache, targetCts.Token),
                    targetCts.Token).ConfigureAwait(false);
                if (found == null)
                {
                    unresolved.Add(targetKey);
                    continue;
                }

                foreach (var edge in found)
                {
                    string key = $"{edge.CallerFile}|{edge.CallerSymbol}|{edge.TargetFile}|{edge.TargetSymbol}|{edge.Line}";
                    if (seenEdges.Add(key)) edges.Add(edge);
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (OperationCanceledException) when (targetCts.IsCancellationRequested)
            {
                // The budget ran out with this target in flight: it and the ones after it are skipped, not unresolved.
                SkipFrom(i);
                break;
            }
            catch (Exception ex)
            {
                // One stale or broken anchor never costs the rest of the batch its edges.
                _log($"Call edges for {targetKey} failed: {ex.GetType().Name}: {ex.Message}");
                unresolved.Add(targetKey);
            }
        }

        bool truncated = skipped.Count > 0;
        _log($"Resolved {edges.Count} call edge(s) across {targets.Count} target(s); unresolved: {unresolved.Count}"
            + (truncated ? $"; budget of {(int)budget.TotalMilliseconds} ms spent, skipped: {skipped.Count}" : string.Empty));
        return new ArchCallEdgesPayload(edges, unresolved) { Truncated = truncated, SkippedTargets = skipped };
    }

    /// <summary>
    /// The work's result, or an <see cref="OperationCanceledException"/> as soon as <paramref name="budget"/> is
    /// cancelled, even when the work ignores the token; the abandoned work's late failure is observed and dropped.
    /// </summary>
    private static async Task<T> WithinBudgetAsync<T>(Task<T> work, CancellationToken budget)
    {
        if (!work.IsCompleted)
        {
            var expired = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            using (budget.Register(() => expired.TrySetResult(true)))
            {
                if (await Task.WhenAny(work, expired.Task).ConfigureAwait(false) != work)
                {
                    _ = work.ContinueWith(t => _ = t.Exception, CancellationToken.None,
                        TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
                    throw new OperationCanceledException(budget);
                }
            }
        }
        return await work.ConfigureAwait(false);
    }

    /// <summary>The target's edges, or null when its file or its declaration cannot be found.</summary>
    private async Task<List<ArchCallEdge>?> ResolveTargetAsync(
        ArchCallEdgeTarget target,
        IReadOnlyList<string> roots,
        int cap,
        Dictionary<string, List<(DocumentSymbol Symbol, string Path)>> fileSymbolsCache,
        CancellationToken ct)
    {
        string? targetPath = ResolveTargetPath(target.FilePath, roots);
        if (targetPath == null) return null;

        var sites = await _editor.FindReferencesInFileAsync(targetPath, target.SymbolPath, cap, ct).ConfigureAwait(false);
        if (sites == null) return null;

        string normalizedTargetFile = ToWorkspaceRelative(targetPath, roots);
        string normalizedTargetSym = StripParams(target.SymbolPath);

        // The target's own declarations (every overload): references inside them are the target itself (recursion).
        var targetSymbols = await GetFlattenedSymbolsCachedAsync(targetPath, fileSymbolsCache, ct).ConfigureAwait(false);
        var declarations = MatchDeclarations(targetSymbols, target.SymbolPath);

        var edges = new List<ArchCallEdge>();
        foreach (var site in sites)
        {
            ct.ThrowIfCancellationRequested();
            if (edges.Count >= cap) break;

            bool sameFile = WorkspaceFiles.SamePath(site.FilePath, targetPath);
            if (sameFile && declarations.Any(d => Contains(d.Symbol.Range, site.Line))) continue;

            var scoped = await GetFlattenedSymbolsCachedAsync(site.FilePath, fileSymbolsCache, ct).ConfigureAwait(false);
            string? enclosing = EnclosingName(scoped, site.Line);
            if (string.IsNullOrWhiteSpace(enclosing)) continue;

            string normalizedCallerSym = StripParams(enclosing!);
            // Without the target's symbols (no symbol provider for its kind), compare identities: the caller's path
            // may carry namespaces the target path leaves out.
            if (sameFile && declarations.Count == 0 && SameSymbol(normalizedCallerSym, normalizedTargetSym)) continue;

            edges.Add(new ArchCallEdge(
                CallerFile: ToWorkspaceRelative(site.FilePath, roots),
                CallerSymbol: normalizedCallerSym,
                TargetFile: normalizedTargetFile,
                TargetSymbol: normalizedTargetSym,
                Line: site.Line + 1));
        }
        return edges;
    }

    /// <summary>
    /// The target's file: an absolute path as given; a relative one under the first workspace root that holds it (a
    /// multi-root workspace has anchors in any of its folders), else under the first root. A rooted result is the canonical
    /// full path (OS separators, ".." resolved): a host's file-path lookup, Roslyn's among them, matches paths exactly.
    /// </summary>
    private static string? ResolveTargetPath(string? filePath, IReadOnlyList<string> roots)
    {
        if (string.IsNullOrWhiteSpace(filePath)) return null;
        string trimmed = filePath!.Trim();
        // "C:\..." or "\\server\..." is absolute; "/src/..." is absolute only when it exists (else a root-relative anchor).
        bool driveOrUnc = !trimmed.StartsWith("/", StringComparison.Ordinal) && !(trimmed.StartsWith("\\", StringComparison.Ordinal) && !trimmed.StartsWith("\\\\", StringComparison.Ordinal));
        if (Path.IsPathRooted(trimmed) && (driveOrUnc || roots.Count == 0 || File.Exists(trimmed)))
        {
            return WorkspaceFiles.Normalize(trimmed);
        }

        string relative = trimmed.TrimStart('/', '\\').Replace('/', Path.DirectorySeparatorChar);
        foreach (string root in roots)
        {
            if (string.IsNullOrWhiteSpace(root)) continue;
            string candidate = WorkspaceFiles.Normalize(Path.Combine(root, relative));
            if (File.Exists(candidate)) return candidate;
        }
        string? first = roots.FirstOrDefault(r => !string.IsNullOrWhiteSpace(r));
        // Without any root a relative path is left as given: resolving it against the process directory would guess.
        return first != null ? WorkspaceFiles.Normalize(Path.Combine(first, relative)) : trimmed;
    }

    private async Task<List<(DocumentSymbol Symbol, string Path)>> GetFlattenedSymbolsCachedAsync(
        string filePath,
        Dictionary<string, List<(DocumentSymbol Symbol, string Path)>> cache,
        CancellationToken ct)
    {
        if (cache.TryGetValue(filePath, out var cached))
        {
            return cached;
        }

        List<(DocumentSymbol Symbol, string Path)> flattened;
        try
        {
            string? text = (await _editor.GetOpenDocumentAsync(filePath, ct).ConfigureAwait(false))?.Text;
            if (text == null && File.Exists(filePath))
            {
                text = File.ReadAllText(filePath, Utf8);
            }

            var symbols = text != null
                ? await SymbolMap.DocumentSymbolsAsync(_editor, filePath, text, ct).ConfigureAwait(false)
                : await _editor.GetDocumentSymbolsAsync(filePath, ct).ConfigureAwait(false);
            flattened = Flatten(symbols ?? Array.Empty<DocumentSymbol>(), string.Empty);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // A file deleted or locked since the language service indexed it, or one the symbol provider fails on: its
            // references have no enclosing symbol, and the target keeps its other files' edges.
            _log($"Symbols of {filePath} unavailable: {ex.GetType().Name}: {ex.Message}");
            flattened = new List<(DocumentSymbol Symbol, string Path)>();
        }

        cache[filePath] = flattened;
        return flattened;
    }

    private static List<(DocumentSymbol Symbol, string Path)> Flatten(IEnumerable<DocumentSymbol> symbols, string parent)
    {
        var result = new List<(DocumentSymbol, string)>();
        foreach (var symbol in symbols)
        {
            string name = StripParams(symbol.Name);
            string path = parent.Length > 0 ? $"{parent}.{name}" : name;
            result.Add((symbol, path));
            if (symbol.Children is { Count: > 0 })
            {
                result.AddRange(Flatten(symbol.Children, path));
            }
        }
        return result;
    }

    /// <summary>
    /// The declarations in one file's symbols that the symbol path names, every overload: an exact dotted path, else a
    /// path the file qualifies with namespaces, else (a bare member) the member name. Only one symbol path is taken, so
    /// two same-named members of different types in the file are never merged.
    /// </summary>
    private static List<(DocumentSymbol Symbol, string Path)> MatchDeclarations(List<(DocumentSymbol Symbol, string Path)> symbols, string symbolPath)
    {
        string wanted = StripParams(symbolPath);
        if (wanted.Length == 0) return new List<(DocumentSymbol, string)>();

        var matches = symbols.Where(s => string.Equals(s.Path, wanted, StringComparison.OrdinalIgnoreCase)).ToList();
        if (matches.Count == 0)
        {
            matches = symbols.Where(s => s.Path.EndsWith("." + wanted, StringComparison.OrdinalIgnoreCase)).ToList();
        }
        if (matches.Count == 0 && wanted.IndexOf('.') < 0)
        {
            string member = ReferenceExcerpts.BaseIdentifier(wanted);
            if (member.Length > 0)
            {
                matches = symbols.Where(s => string.Equals(ReferenceExcerpts.BaseIdentifier(s.Symbol.Name), member, StringComparison.OrdinalIgnoreCase)).ToList();
            }
        }
        if (matches.Count == 0) return matches;

        string chosen = matches[0].Path;
        return matches.Where(m => string.Equals(m.Path, chosen, StringComparison.OrdinalIgnoreCase)).ToList();
    }

    /// <summary>
    /// The identifiers of a symbol path, outermost first: "App.Core.Repo&lt;T&gt;.Get(int) : T" gives App, Core, Repo, Get.
    /// Hosts use it to match a declaration's container chain.
    /// </summary>
    public static IReadOnlyList<string> SymbolPathSegments(string symbolPath)
    {
        string head = StripParams(symbolPath ?? string.Empty);
        string previous;
        do
        {
            previous = head;
            head = GenericArguments.Replace(head, string.Empty);
        }
        while (head != previous);

        var segments = new List<string>();
        foreach (string part in head.Split('.'))
        {
            var last = Identifier.Matches(part).Cast<Match>().LastOrDefault();
            if (last != null) segments.Add(last.Value);
        }
        return segments;
    }

    /// <summary>Same symbol when equal, or when one path is the other qualified with namespaces or containers.</summary>
    private static bool SameSymbol(string a, string b) =>
        string.Equals(a, b, StringComparison.OrdinalIgnoreCase) ||
        a.EndsWith("." + b, StringComparison.OrdinalIgnoreCase) ||
        b.EndsWith("." + a, StringComparison.OrdinalIgnoreCase);

    private static bool Contains(TextRange range, int zeroBasedLine) =>
        range.Start.Line <= zeroBasedLine && zeroBasedLine <= range.End.Line;

    private static string? EnclosingName(List<(DocumentSymbol Symbol, string Path)> symbols, int zeroBasedLine)
    {
        string? innermost = null;
        foreach (var entry in symbols)
        {
            if (Contains(entry.Symbol.Range, zeroBasedLine))
            {
                innermost = entry.Path;
            }
        }
        return innermost;
    }

    /// <summary>A path or name without parameters, generic arguments or type suffix, as the Brain compares them ("Repo&lt;T&gt;.Find(int)" -> "Repo.Find").</summary>
    private static string StripParams(string raw) =>
        string.IsNullOrWhiteSpace(raw) ? string.Empty : string.Join(".", Symbols.SymbolPathText.Segments(raw));

    /// <summary>Workspace-relative path against the root that holds the file (the longest, for nested roots).</summary>
    private static string ToWorkspaceRelative(string filePath, IReadOnlyList<string> roots)
    {
        if (string.IsNullOrWhiteSpace(filePath)) return string.Empty;
        string posix = filePath.Replace('\\', '/');
        string? best = null;
        foreach (string root in roots)
        {
            if (string.IsNullOrWhiteSpace(root)) continue;
            string normRoot = root.Replace('\\', '/').TrimEnd('/') + "/";
            if (posix.StartsWith(normRoot, StringComparison.OrdinalIgnoreCase) && (best == null || normRoot.Length > best.Length))
            {
                best = normRoot;
            }
        }
        return best != null ? posix.Substring(best.Length) : posix.TrimStart('/');
    }
}
