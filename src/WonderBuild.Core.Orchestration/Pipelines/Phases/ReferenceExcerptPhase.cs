using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using WonderBuild.Contracts.Workspace;
using WonderBuild.Core.Ipc;

namespace WonderBuild.Core.Orchestration.Pipelines.Phases;

/// <summary>
/// Turns Phase 0 'usage_symbols' into short verbatim excerpts of their usages (the editor's reference provider), so Phase 1
/// can plan caller updates for renames and signature changes without hydrating whole caller files. Excerpts from files
/// already hydrated are dropped (Phase 2 hydrates every planned target file in full anyway). INVARIANT: excerpts from
/// files outside the active scope are kept and marked, after the in-scope ones: a caller there still breaks the build
/// when a signature changes (a test project outside the scope did), and scope steers, it never hides.
/// </summary>
public sealed class ReferenceExcerptPhase
{
    public const int ContextLines = 6;
    public const int MaxPerSymbol = 8;
    public const int MaxSymbols = 5;
    public const int MaxExcerpts = 20;

    /// <summary>Files named per symbol for the usages without an excerpt; the others are counted.</summary>
    public const int MaxMoreFiles = 15;

    private readonly IEditorPeripheral? _peripheral;

    public ReferenceExcerptPhase(IEditorPeripheral? peripheral)
    {
        _peripheral = peripheral;
    }

    /// <param name="Lookup">The symbols asked and every usage the editor returned (before the prompt's filters and cap); null
    /// when nothing was asked or the lookup failed, so the symbols count as not looked up.</param>
    /// <param name="Gap">Set when usages were asked and the editor could not look them all up (see <see cref="UsageGap"/>).</param>
    public sealed record Result(string Context, string? LogMessage, UsageLookup? Lookup = null, UsageGap? Gap = null);

    /// <summary>A successful lookup: the symbols asked and every usage the editor returned for them.</summary>
    /// <param name="More">The usages found that have no excerpt, by file; null when there are none.</param>
    public sealed record UsageLookup(IReadOnlyList<string> Symbols, IReadOnlyList<ReferenceExcerpt> Excerpts, IReadOnlyList<MoreUsages>? More = null);

    /// <summary>
    /// The usages of <paramref name="usageSymbols"/> as excerpts. When the editor could not look them up (projects it has
    /// not loaded, a failed lookup) the result carries a <see cref="UsageGap"/> and the caller decides whether to go on;
    /// an editor without the lookup is no gap, the task goes on without excerpts. Either way the log line says why.
    /// </summary>
    public async Task<Result> FetchAsync(
        IReadOnlyList<string> usageSymbols,
        IReadOnlyCollection<string> hydratedFiles,
        IReadOnlyList<string>? scopePatterns,
        IReadOnlyList<string>? workspaceRoots,
        CancellationToken ct,
        EarlyLookup? early = null)
    {
        ArgumentNullException.ThrowIfNull(usageSymbols);
        ArgumentNullException.ThrowIfNull(hydratedFiles);

        var symbols = Symbols(usageSymbols);
        var (payload, failure, supported) = await LookUpWithEarlyAsync(symbols, early, ct);
        if (failure != null)
        {
            var failed = supported ? new UsageGap(symbols, $"the editor's usage lookup failed ({failure})", Array.Empty<string>()) : null;
            return new Result(string.Empty, $"[{DateTime.Now:HH:mm:ss.fff}] [USAGE EXCERPTS] Skipped: {failure}", Gap: failed);
        }
        if (payload == null) return new Result(string.Empty, null);

        var hydrated = new HashSet<string>(hydratedFiles.Select(NormalizePath), StringComparer.OrdinalIgnoreCase);
        var inScope = InScopeTest(scopePatterns, workspaceRoots);
        var usable = payload.Excerpts
            .Where(e => !hydrated.Contains(NormalizePath(e.FilePath)))
            .Select(e => (Excerpt: e, InScope: inScope(e.FilePath)))
            .OrderBy(e => e.InScope ? 0 : 1) // stable: the editor's order within each group
            .ToList();
        var kept = usable.Take(MaxExcerpts).ToList();
        var more = MoreThanShown(symbols, payload.MoreUsages, usable.Skip(MaxExcerpts).Select(e => e.Excerpt), hydrated, inScope);
        int outside = kept.Count(e => !e.InScope);

        string unresolved = payload.UnresolvedSymbols.Count > 0 ? $"; unresolved: {string.Join(", ", payload.UnresolvedSymbols)}" : string.Empty;
        // INVARIANT: symbols the editor could not look up are stated in the prompt, not asked about: the lookup
        // has a deadline so the task does not wait on a loading language server, and "not looked up" is not "no usages".
        var notChecked = payload.NotCheckedSymbols ?? Array.Empty<string>();
        if (notChecked.Count > 0)
        {
            Serilog.Log.Warning("[USAGE EXCERPTS] The editor could not look up all usages of {Symbols}; the prompt says so.", notChecked);
        }
        string notCheckedLog = notChecked.Count > 0 ? $"; not looked up: {string.Join(", ", notChecked)}" : string.Empty;
        // Files the editor's index still names that are gone (moved or deleted): their symbols are in notChecked, which the
        // prompt states; the files themselves are for the log only.
        var skippedFiles = payload.SkippedFiles ?? Array.Empty<string>();
        string skipped = string.Empty;
        if (skippedFiles.Count > 0)
        {
            Serilog.Log.Warning("[USAGE EXCERPTS] The editor's index named files that no longer exist; their usages were skipped: {Files}", skippedFiles);
            skipped = $"; skipped (no longer exist): {string.Join(", ", skippedFiles.Select(f => WorkspaceSymbolFormatter.ToDisplayPath(f, workspaceRoots)))}";
        }

        string outsideNote = outside > 0 ? $" ({outside} outside the scope, marked)" : string.Empty;
        var incompleteIndex = payload.LanguageIndex is { UnloadedProjects.Count: > 0 } index ? index : null;
        string indexNote = incompleteIndex == null ? string.Empty : $"; {IndexSummary(incompleteIndex)}, their usages are missing";
        string log = $"[{DateTime.Now:HH:mm:ss.fff}] [USAGE EXCERPTS] {kept.Count} excerpt(s){outsideNote} for {string.Join(", ", symbols)}{unresolved}{notCheckedLog}{skipped}{indexNote}"
            + (more.Count > 0 ? $"; more by file only: {string.Join(", ", more.Select(m => $"{m.Symbol} ({m.Files.Sum(f => f.Count)}{(m.AtLeast ? "+" : string.Empty)})"))}" : string.Empty)
            + (payload.UsagesOff ? "; usages are off for this solution, their lookup kept running out of time (reconnect the editor to try again)" : string.Empty);
        // INVARIANT: an incomplete index is a gap even when every symbol resolved: their callers and tests may sit in the
        // projects not loaded (a deleted server kept its test file when the test project was not loaded).
        var gap = incompleteIndex == null ? null : new UsageGap(symbols, IndexSummary(incompleteIndex), incompleteIndex.UnloadedProjects);
        return new Result(Format(kept, workspaceRoots, incompleteIndex, notChecked, more), log, new UsageLookup(LookedUp(symbols, notChecked), payload.Excerpts, payload.MoreUsages), gap);
    }

    /// <summary>The symbols a lookup asks for: trimmed, distinct, at most <see cref="MaxSymbols"/>.</summary>
    public static IReadOnlyList<string> Symbols(IEnumerable<string> usageSymbols) => usageSymbols
        .Where(s => !string.IsNullOrWhiteSpace(s))
        .Select(s => s.Trim())
        .Distinct(StringComparer.Ordinal)
        .Take(MaxSymbols)
        .ToList();

    /// <summary>
    /// The editor's usages of <paramref name="symbols"/>; a null payload when there is nothing to ask or no editor, and
    /// the reason when the lookup failed (excerpts are an enrichment: the caller goes on without them).
    /// </summary>
    public async Task<(ReferenceExcerptsPayload? Payload, string? Failure)> LookUpAsync(IReadOnlyList<string> symbols, CancellationToken ct)
    {
        var (payload, failure, _) = await LookUpCoreAsync(symbols, ct);
        return (payload, failure);
    }

    /// <summary>A lookup started before its excerpts are needed (<see cref="StartLookUp"/>).</summary>
    public sealed class EarlyLookup
    {
        internal EarlyLookup(IReadOnlyList<string> symbols, Task<(ReferenceExcerptsPayload? Payload, string? Failure, bool Supported)> answer)
        {
            Symbols = symbols;
            Answer = answer;
        }

        public IReadOnlyList<string> Symbols { get; }
        internal Task<(ReferenceExcerptsPayload? Payload, string? Failure, bool Supported)> Answer { get; }
    }

    /// <summary>
    /// Starts looking up symbols already known, while the task waits on something else (the discovery call); null when
    /// there is none. Pass it to <see cref="FetchAsync"/>, once: a retry asks the editor again.
    /// </summary>
    public EarlyLookup? StartLookUp(IEnumerable<string> usageSymbols, CancellationToken ct)
    {
        var symbols = Symbols(usageSymbols);
        return symbols.Count == 0 ? null : new EarlyLookup(symbols, LookUpCoreAsync(symbols, ct));
    }

    /// <summary>
    /// The usages of <paramref name="symbols"/>: the early answer for those it covers, joined with a lookup of the others.
    /// INVARIANT: an early lookup that already ended without a full answer (failed, out of time, a symbol unknown, projects
    /// not loaded) is not used and everything is asked now: the language server may have finished loading since. One still
    /// running is waited for and taken as it is, so the wait is never longer than one lookup's.
    /// </summary>
    private async Task<(ReferenceExcerptsPayload? Payload, string? Failure, bool Supported)> LookUpWithEarlyAsync(
        IReadOnlyList<string> symbols, EarlyLookup? early, CancellationToken ct)
    {
        if (early == null || !symbols.Any(s => early.Symbols.Contains(s, StringComparer.Ordinal))) return await LookUpCoreAsync(symbols, ct);
        if (early.Answer.IsCompleted && !IsFullAnswer((await early.Answer).Payload)) return await LookUpCoreAsync(symbols, ct);

        var others = symbols.Except(early.Symbols, StringComparer.Ordinal).ToList();
        var lookingUpOthers = others.Count > 0 ? LookUpCoreAsync(others, ct) : null;
        var first = await early.Answer;
        if (lookingUpOthers == null) return first with { Payload = first.Payload == null ? null : Join(symbols, first.Payload, null) };

        var second = await lookingUpOthers;
        if (first.Payload == null) return first;
        if (second.Payload == null) return second;
        return (Join(symbols, first.Payload, second.Payload), null, true);
    }

    private static bool IsFullAnswer(ReferenceExcerptsPayload? payload) =>
        payload is { UnresolvedSymbols.Count: 0 } && payload.NotCheckedSymbols is not { Count: > 0 }
        && payload.LanguageIndex is not { UnloadedProjects.Count: > 0 };

    /// <summary>Two answers as one lookup of <paramref name="symbols"/> gives them: in that order, no other symbol's.</summary>
    private static ReferenceExcerptsPayload Join(IReadOnlyList<string> symbols, ReferenceExcerptsPayload early, ReferenceExcerptsPayload? others)
    {
        var order = symbols.Select((symbol, i) => (symbol, i)).ToDictionary(x => x.symbol, x => x.i, StringComparer.Ordinal);
        IReadOnlyList<string> Asked(IEnumerable<string>? first, IEnumerable<string>? second) =>
            (first ?? Array.Empty<string>()).Concat(second ?? Array.Empty<string>()).Where(order.ContainsKey).ToList();

        return new ReferenceExcerptsPayload(
            early.Excerpts.Concat(others?.Excerpts ?? Array.Empty<ReferenceExcerpt>())
                .Where(e => order.ContainsKey(e.Symbol))
                .OrderBy(e => order[e.Symbol]) // stable: the editor's order within each symbol
                .ToList(),
            Asked(early.UnresolvedSymbols, others?.UnresolvedSymbols),
            (early.SkippedFiles ?? Array.Empty<string>()).Concat(others?.SkippedFiles ?? Array.Empty<string>())
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
            others != null ? others.LanguageIndex : early.LanguageIndex,
            Asked(early.NotCheckedSymbols, others?.NotCheckedSymbols),
            (early.MoreUsages ?? Array.Empty<MoreUsages>()).Concat(others?.MoreUsages ?? Array.Empty<MoreUsages>())
                .Where(m => order.ContainsKey(m.Symbol)).ToList(),
            early.UsagesOff || others?.UsagesOff == true);
    }

    /// <summary><see cref="LookUpAsync"/>, and whether the editor looks usages up at all (false: an editor without the request).</summary>
    private async Task<(ReferenceExcerptsPayload? Payload, string? Failure, bool Supported)> LookUpCoreAsync(IReadOnlyList<string> symbols, CancellationToken ct)
    {
        if (symbols.Count == 0 || _peripheral is not { IsConnected: true }) return (null, null, true);
        try
        {
            return (await _peripheral.GetReferenceExcerptsAsync(new ReferenceExcerptsRequest(symbols, ContextLines, MaxPerSymbol), ct), null, true);
        }
        catch (NotSupportedException ex) when (!ct.IsCancellationRequested)
        {
            Serilog.Log.Debug("[USAGE EXCERPTS] The editor does not look usages up: {Reason}", ex.Message);
            return (null, ex.Message, false);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            Serilog.Log.Warning(ex, "[USAGE EXCERPTS] Reference lookup failed for {Symbols}.", symbols);
            return (null, ex.Message, true);
        }
    }

    internal static string Format(IReadOnlyList<ReferenceExcerpt> excerpts, IReadOnlyList<string>? workspaceRoots) =>
        Format(excerpts.Select(e => (e, true)).ToList(), workspaceRoots);

    /// <summary>
    /// The excerpts block; an excerpt outside the scope says so in its header. INVARIANT: when the editor reported
    /// projects not loaded, the block opens with a note naming them, even with no excerpt: an empty lookup there does
    /// not mean a symbol has no usages (a rename left its caller behind when the C# extension had loaded no project).
    /// </summary>
    internal static string Format(
        IReadOnlyList<(ReferenceExcerpt Excerpt, bool InScope)> excerpts,
        IReadOnlyList<string>? workspaceRoots,
        LanguageIndexStatusPayload? incompleteIndex = null,
        IReadOnlyList<string>? notChecked = null,
        IReadOnlyList<MoreUsages>? more = null)
    {
        notChecked ??= Array.Empty<string>();
        more ??= Array.Empty<MoreUsages>();
        if (excerpts.Count == 0 && incompleteIndex == null && notChecked.Count == 0 && more.Count == 0) return string.Empty;

        var sb = new StringBuilder();
        sb.AppendLine(WonderBuild.Core.Llm.PromptCache.RunContextSections.UsageExcerptsHeader);
        if (incompleteIndex != null) sb.AppendLine(IndexNotice(incompleteIndex));
        if (notChecked.Count > 0) sb.AppendLine(NotCheckedNotice(notChecked));
        sb.Append(FormatEntries(excerpts, workspaceRoots));
        foreach (var usages in more) sb.AppendLine(MoreLine(usages, workspaceRoots));
        return sb.ToString();
    }

    /// <summary>
    /// The usages the model gets no code for, by symbol: those the editor only counted, and the excerpts past
    /// <see cref="MaxExcerpts"/>. INVARIANT: named, never dropped silently: with eight excerpts of fifty usages the model
    /// took the eight for all. Files it reads in full are left out; those in the scope come first.
    /// </summary>
    private static IReadOnlyList<MoreUsages> MoreThanShown(
        IReadOnlyList<string> symbols, IReadOnlyList<MoreUsages>? counted, IEnumerable<ReferenceExcerpt> cut, HashSet<string> hydrated, Func<string, bool> inScope)
    {
        var cutBySymbol = cut.ToLookup(e => e.Symbol, StringComparer.Ordinal);
        var result = new List<MoreUsages>();
        foreach (string symbol in symbols)
        {
            var known = (counted ?? Array.Empty<MoreUsages>()).Where(m => m.Symbol == symbol).ToList();
            var files = known.SelectMany(m => m.Files).Concat(cutBySymbol[symbol].Select(e => new UsageFile(e.FilePath, 1)))
                .Where(f => !hydrated.Contains(NormalizePath(f.FilePath)))
                .GroupBy(f => NormalizePath(f.FilePath), StringComparer.OrdinalIgnoreCase)
                .Select(g => new UsageFile(g.First().FilePath, g.Sum(f => f.Count)))
                .OrderBy(f => inScope(f.FilePath) ? 0 : 1)
                .ToList();
            // A cut excerpt may hold several usages, so its count is a lower bound too.
            if (files.Count > 0) result.Add(new MoreUsages(symbol, files, known.Any(m => m.AtLeast) || cutBySymbol[symbol].Any()));
        }
        return result;
    }

    /// <summary>"A.B: at least 42 more usages, code not shown, in: src/X.cs (3), src/Y.cs (2) (+4 more files)".</summary>
    internal static string MoreLine(MoreUsages usages, IReadOnlyList<string>? workspaceRoots)
    {
        int count = usages.Files.Sum(f => f.Count);
        string named = string.Join(", ", usages.Files.Take(MaxMoreFiles).Select(f => $"{WorkspaceSymbolFormatter.ToDisplayPath(f.FilePath, workspaceRoots)} ({f.Count})"));
        string others = usages.Files.Count > MaxMoreFiles ? $" (+{usages.Files.Count - MaxMoreFiles} more files)" : string.Empty;
        return $"{usages.Symbol}: {(usages.AtLeast ? "at least " : string.Empty)}{count} more usage{(count == 1 ? string.Empty : "s")}, code not shown, in: {named}{others}";
    }

    /// <summary>The note the model reads above the excerpts when the editor has not loaded every project.</summary>
    internal static string IndexNotice(LanguageIndexStatusPayload index) =>
        $"Note: {IndexSummary(index)} ({string.Join(", ", index.UnloadedProjects)}), so usages in them could not be looked up "
        + "and are missing below. Do not conclude that a changed symbol has no callers or tests in those projects.";

    /// <summary>The note the model reads above the excerpts when the editor could not look some symbols up (out of time, or its index is out of date).</summary>
    internal static string NotCheckedNotice(IReadOnlyList<string> symbols) =>
        $"Note: the editor could not look up all usages of {string.Join(", ", symbols)}, so some of their usages may be "
        + "missing from what is shown. Do not conclude that they have no other callers or tests.";

    /// <summary>
    /// The symbols a lookup answered: those the editor could not look up are left out, so a later step asks again
    /// (and, failing again, says so) instead of reading their absence as "no usages".
    /// </summary>
    internal static IReadOnlyList<string> LookedUp(IReadOnlyList<string> symbols, IReadOnlyList<string>? notChecked) =>
        notChecked is not { Count: > 0 } ? symbols : symbols.Where(s => !notChecked.Contains(s, StringComparer.Ordinal)).ToList();

    internal static string IndexSummary(LanguageIndexStatusPayload index) =>
        $"the editor has not loaded {index.UnloadedProjects.Count} of {index.ProjectCount} {LanguageName(index.Language)} projects";

    private static string LanguageName(string language) =>
        string.Equals(language, "csharp", StringComparison.OrdinalIgnoreCase) ? "C#" : language;

    /// <summary>One header line and fenced text per excerpt, without the section header.</summary>
    internal static string FormatEntries(IReadOnlyList<(ReferenceExcerpt Excerpt, bool InScope)> excerpts, IReadOnlyList<string>? workspaceRoots)
    {
        var sb = new StringBuilder();
        foreach (var (excerpt, inScope) in excerpts)
        {
            string enclosing = string.IsNullOrWhiteSpace(excerpt.EnclosingSymbol) ? string.Empty : $" | in {excerpt.EnclosingSymbol}";
            string scope = inScope ? string.Empty : " | outside the scope";
            sb.AppendLine($"[File: {WorkspaceSymbolFormatter.ToDisplayPath(excerpt.FilePath, workspaceRoots)} | lines {excerpt.StartLine}-{excerpt.EndLine}{enclosing} | uses {excerpt.Symbol}{scope}]");
            sb.AppendLine("```");
            sb.AppendLine(excerpt.Text);
            sb.AppendLine("```");
        }

        return sb.ToString();
    }

    private static Func<string, bool> InScopeTest(IReadOnlyList<string>? scopePatterns, IReadOnlyList<string>? workspaceRoots)
    {
        if (scopePatterns == null || scopePatterns.Count == 0) return _ => true;

        var matches = ScopePatterns.MatchAny(scopePatterns);
        return filePath => matches(WorkspaceSymbolFormatter.ToDisplayPath(filePath, workspaceRoots));
    }

    private static string NormalizePath(string path) => path.Replace('\\', '/').TrimEnd('/');
}
