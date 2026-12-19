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
    public sealed record UsageLookup(IReadOnlyList<string> Symbols, IReadOnlyList<ReferenceExcerpt> Excerpts);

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
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(usageSymbols);
        ArgumentNullException.ThrowIfNull(hydratedFiles);

        var symbols = Symbols(usageSymbols);
        var (payload, failure, supported) = await LookUpCoreAsync(symbols, ct);
        if (failure != null)
        {
            var failed = supported ? new UsageGap(symbols, $"the editor's usage lookup failed ({failure})", Array.Empty<string>()) : null;
            return new Result(string.Empty, $"[{DateTime.Now:HH:mm:ss.fff}] [USAGE EXCERPTS] Skipped: {failure}", Gap: failed);
        }
        if (payload == null) return new Result(string.Empty, null);

        var hydrated = new HashSet<string>(hydratedFiles.Select(NormalizePath), StringComparer.OrdinalIgnoreCase);
        var inScope = InScopeTest(scopePatterns, workspaceRoots);
        var kept = payload.Excerpts
            .Where(e => !hydrated.Contains(NormalizePath(e.FilePath)))
            .Select(e => (Excerpt: e, InScope: inScope(e.FilePath)))
            .OrderBy(e => e.InScope ? 0 : 1) // stable: the editor's order within each group
            .Take(MaxExcerpts)
            .ToList();
        int outside = kept.Count(e => !e.InScope);

        string unresolved = payload.UnresolvedSymbols.Count > 0 ? $"; unresolved: {string.Join(", ", payload.UnresolvedSymbols)}" : string.Empty;
        // INVARIANT: symbols the editor ran out of time to look up are stated in the prompt, not asked about: the lookup
        // has a deadline so the task does not wait on a loading language server, and "not looked up" is not "no usages".
        var notChecked = payload.NotCheckedSymbols ?? Array.Empty<string>();
        if (notChecked.Count > 0)
        {
            Serilog.Log.Warning("[USAGE EXCERPTS] The editor ran out of time looking up the usages of {Symbols}; the prompt says so.", notChecked);
        }
        string notCheckedLog = notChecked.Count > 0 ? $"; not looked up in time: {string.Join(", ", notChecked)}" : string.Empty;
        // Files the editor's index named for a usage that no longer exist anywhere: deleted, so they hold nothing to
        // update and stay out of the prompt, but the skip is reported rather than silent.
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
        string log = $"[{DateTime.Now:HH:mm:ss.fff}] [USAGE EXCERPTS] {kept.Count} excerpt(s){outsideNote} for {string.Join(", ", symbols)}{unresolved}{notCheckedLog}{skipped}{indexNote}";
        // INVARIANT: an incomplete index is a gap even when every symbol resolved: their callers and tests may sit in the
        // projects not loaded (a deleted server kept its test file when the test project was not loaded).
        var gap = incompleteIndex == null ? null : new UsageGap(symbols, IndexSummary(incompleteIndex), incompleteIndex.UnloadedProjects);
        return new Result(Format(kept, workspaceRoots, incompleteIndex, notChecked), log, new UsageLookup(LookedUp(symbols, notChecked), payload.Excerpts), gap);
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
        IReadOnlyList<string>? notChecked = null)
    {
        notChecked ??= Array.Empty<string>();
        if (excerpts.Count == 0 && incompleteIndex == null && notChecked.Count == 0) return string.Empty;

        var sb = new StringBuilder();
        sb.AppendLine(WonderBuild.Core.Llm.PromptCache.RunContextSections.UsageExcerptsHeader);
        if (incompleteIndex != null) sb.AppendLine(IndexNotice(incompleteIndex));
        if (notChecked.Count > 0) sb.AppendLine(NotCheckedNotice(notChecked));
        sb.Append(FormatEntries(excerpts, workspaceRoots));
        return sb.ToString();
    }

    /// <summary>The note the model reads above the excerpts when the editor has not loaded every project.</summary>
    internal static string IndexNotice(LanguageIndexStatusPayload index) =>
        $"Note: {IndexSummary(index)} ({string.Join(", ", index.UnloadedProjects)}), so usages in them could not be looked up "
        + "and are missing below. Do not conclude that a changed symbol has no callers or tests in those projects.";

    /// <summary>The note the model reads above the excerpts when the editor ran out of time looking some symbols up.</summary>
    internal static string NotCheckedNotice(IReadOnlyList<string> symbols) =>
        $"Note: the editor ran out of time looking up the usages of {string.Join(", ", symbols)}, so some of their usages may be "
        + "missing from what is shown. Do not conclude that they have no other callers or tests.";

    /// <summary>
    /// The symbols a lookup answered: those the editor ran out of time on were not looked up, so a later step asks again
    /// (and, timing out again, says so) instead of reading their absence as "no usages".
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
