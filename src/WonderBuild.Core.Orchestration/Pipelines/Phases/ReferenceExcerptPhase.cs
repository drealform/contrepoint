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
/// already hydrated or outside the active scope are dropped; Phase 2 hydrates every planned target file in full anyway.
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

    public sealed record Result(string Context, string? LogMessage);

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

        var symbols = usageSymbols
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Select(s => s.Trim())
            .Distinct(StringComparer.Ordinal)
            .Take(MaxSymbols)
            .ToList();
        if (symbols.Count == 0 || _peripheral is not { IsConnected: true }) return new Result(string.Empty, null);

        ReferenceExcerptsPayload payload;
        try
        {
            payload = await _peripheral.GetReferenceExcerptsAsync(new ReferenceExcerptsRequest(symbols, ContextLines, MaxPerSymbol), ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            Serilog.Log.Warning(ex, "[USAGE EXCERPTS] Reference lookup failed for {Symbols}.", symbols);
            return new Result(string.Empty, $"[{DateTime.Now:HH:mm:ss.fff}] [USAGE EXCERPTS] Skipped: {ex.Message}");
        }

        var hydrated = new HashSet<string>(hydratedFiles.Select(NormalizePath), StringComparer.OrdinalIgnoreCase);
        var inScope = InScopeTest(scopePatterns, workspaceRoots);
        var kept = payload.Excerpts
            .Where(e => !hydrated.Contains(NormalizePath(e.FilePath)) && inScope(e.FilePath))
            .Take(MaxExcerpts)
            .ToList();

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

        string log = $"[{DateTime.Now:HH:mm:ss.fff}] [USAGE EXCERPTS] {kept.Count} excerpt(s) for {string.Join(", ", symbols)}{unresolved}{skipped}";
        return new Result(Format(kept, workspaceRoots), log);
    }

    internal static string Format(IReadOnlyList<ReferenceExcerpt> excerpts, IReadOnlyList<string>? workspaceRoots)
    {
        if (excerpts.Count == 0) return string.Empty;

        var sb = new StringBuilder();
        sb.AppendLine(WonderBuild.Core.Llm.PromptCache.RunContextSections.UsageExcerptsHeader);
        foreach (var excerpt in excerpts)
        {
            string enclosing = string.IsNullOrWhiteSpace(excerpt.EnclosingSymbol) ? string.Empty : $" | in {excerpt.EnclosingSymbol}";
            sb.AppendLine($"[File: {WorkspaceSymbolFormatter.ToDisplayPath(excerpt.FilePath, workspaceRoots)} | lines {excerpt.StartLine}-{excerpt.EndLine}{enclosing} | uses {excerpt.Symbol}]");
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
