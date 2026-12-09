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
    public sealed record Result(string Context, string? LogMessage, UsageLookup? Lookup = null);

    /// <summary>A successful lookup: the symbols asked and every usage the editor returned for them.</summary>
    public sealed record UsageLookup(IReadOnlyList<string> Symbols, IReadOnlyList<ReferenceExcerpt> Excerpts);

    /// <summary>
    /// Excerpts are an enrichment: when the editor cannot resolve references the task continues without them and the
    /// reason is reported in the returned log line.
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
        var (payload, failure) = await LookUpAsync(symbols, ct);
        if (failure != null) return new Result(string.Empty, $"[{DateTime.Now:HH:mm:ss.fff}] [USAGE EXCERPTS] Skipped: {failure}");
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
        string log = $"[{DateTime.Now:HH:mm:ss.fff}] [USAGE EXCERPTS] {kept.Count} excerpt(s){outsideNote} for {string.Join(", ", symbols)}{unresolved}{skipped}";
        return new Result(Format(kept, workspaceRoots), log, new UsageLookup(symbols, payload.Excerpts));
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
        if (symbols.Count == 0 || _peripheral is not { IsConnected: true }) return (null, null);
        try
        {
            return (await _peripheral.GetReferenceExcerptsAsync(new ReferenceExcerptsRequest(symbols, ContextLines, MaxPerSymbol), ct), null);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            Serilog.Log.Warning(ex, "[USAGE EXCERPTS] Reference lookup failed for {Symbols}.", symbols);
            return (null, ex.Message);
        }
    }

    internal static string Format(IReadOnlyList<ReferenceExcerpt> excerpts, IReadOnlyList<string>? workspaceRoots) =>
        Format(excerpts.Select(e => (e, true)).ToList(), workspaceRoots);

    /// <summary>The excerpts block; an excerpt outside the scope says so in its header.</summary>
    internal static string Format(IReadOnlyList<(ReferenceExcerpt Excerpt, bool InScope)> excerpts, IReadOnlyList<string>? workspaceRoots)
    {
        if (excerpts.Count == 0) return string.Empty;

        var sb = new StringBuilder();
        sb.AppendLine(WonderBuild.Core.Llm.PromptCache.RunContextSections.UsageExcerptsHeader);
        sb.Append(FormatEntries(excerpts, workspaceRoots));
        return sb.ToString();
    }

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
