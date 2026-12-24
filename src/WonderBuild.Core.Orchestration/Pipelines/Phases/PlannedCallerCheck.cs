using System;
using System.Collections.Generic;
using System.Linq;
using WonderBuild.Core.Ipc;
using WonderBuild.Core.Models;
using WonderBuild.Core.Orchestration.Schemas;

namespace WonderBuild.Core.Orchestration.Pipelines.Phases;

/// <summary>
/// After the plan, before code is written: the existing symbols the plan replaces or deletes whose usages Phase 0 did
/// not fetch are looked up in the editor (no model call). A usage in a file no planned change edits is a caller the
/// plan leaves out: the code step is shown it, to keep it compiling, and the change gets a review warning. Nothing is
/// added to the plan and nothing is rewritten: the planner had its chance with Phase 0's excerpts, and what it still
/// missed is kept compatible or shown to the user.
/// </summary>
public static class PlannedCallerCheck
{
    /// <summary>The callers shown per warning; the rest are counted.</summary>
    public const int MaxNamedFiles = 3;

    /// <summary>The symbols of the plan's whole-symbol replaces and deletes of existing code, in plan order.</summary>
    public static IReadOnlyList<string> ChangedSymbols(IReadOnlyList<TargetChangeItem> targets) => targets
        .Where(IsSymbolChange)
        .Select(t => PromptNamedSymbols.PlainName(t.TargetSymbol))
        .Where(s => s.Length > 0)
        .Distinct(StringComparer.Ordinal)
        .ToList();

    /// <summary>
    /// The <see cref="ChangedSymbols"/> no successful lookup has answered (<paramref name="alreadyLookedUp"/>: Phase 0's,
    /// "Type.Member" and a bare "Member" answering each other), at most <see cref="ReferenceExcerptPhase.MaxSymbols"/>.
    /// </summary>
    public static IReadOnlyList<string> SymbolsToLookUp(IReadOnlyList<TargetChangeItem> targets, IEnumerable<string> alreadyLookedUp)
    {
        var done = alreadyLookedUp.Select(s => s.Trim()).ToList();
        return ReferenceExcerptPhase.Symbols(ChangedSymbols(targets).Where(s => !done.Any(d => SameSymbol(d, s))));
    }

    /// <summary>
    /// Whether two usage symbols name the same thing: equal, or one is a bare member name the other qualifies
    /// ("GetExcerpts" and "Bridge.GetExcerpts").
    /// </summary>
    /// <summary>
    /// The log line when no usage lies outside the plan. INVARIANT: with usages the editor could not look up
    /// (<paramref name="missingUsages"/>: projects not loaded), "none" is only what was found, never a clean result.
    /// </summary>
    public static string NoneOutsideThePlan(IReadOnlyList<string> changed, string? missingUsages, string? failed) =>
        missingUsages == null
            ? $"Usages of {string.Join(", ", changed)}: none outside the plan{failed}."
            : $"Usages of {string.Join(", ", changed)}: none found outside the plan, but {missingUsages}, so usages there are unknown{failed}.";

    internal static bool SameSymbol(string a, string b)
    {
        if (string.Equals(a, b, StringComparison.Ordinal)) return true;
        if (a.Contains('.') == b.Contains('.')) return false;
        string qualified = a.Contains('.') ? a : b, bare = a.Contains('.') ? b : a;
        return qualified.EndsWith("." + bare, StringComparison.Ordinal);
    }

    private static bool IsSymbolChange(TargetChangeItem target) =>
        target.Action is MutationAction.ReplaceSymbol or MutationAction.DeleteSymbol;

    /// <summary>The result: the code step's section (null when every usage is covered) and TargetId → review warning.</summary>
    public sealed record Result(string? Callers, IReadOnlyDictionary<string, string> Warnings, int UncoveredCount);

    /// <summary>
    /// The usages in <paramref name="excerpts"/> of a symbol the plan replaces or deletes that lie in no file a target
    /// of <paramref name="targets"/> edits or creates, formatted for the code step, and a warning for each target whose
    /// symbol they use. Usages of other symbols (Phase 0 asks for more than the plan changes) are left out.
    /// <paramref name="more"/>: the usages found without an excerpt, named by file.
    /// </summary>
    public static Result Evaluate(
        IReadOnlyList<ReferenceExcerpt> excerpts,
        IReadOnlyList<TargetChangeItem> targets,
        IReadOnlyList<string>? workspaceRoots,
        IReadOnlyList<MoreUsages>? more = null)
    {
        var changed = ChangedSymbols(targets);
        var planned = targets.Select(t => Normalize(t.FilePath)).Where(p => p.Length > 0).ToList();
        var uncovered = excerpts
            .Where(e => changed.Any(s => SameSymbol(e.Symbol, s)) && !IsPlannedFile(Normalize(e.FilePath), planned))
            .GroupBy(e => (Normalize(e.FilePath).ToLowerInvariant(), e.StartLine, e.Symbol)) // asked in Phase 0 and again
            .Select(g => g.First())
            .ToList();
        var uncoveredMore = (more ?? Array.Empty<MoreUsages>())
            .Where(m => changed.Any(s => SameSymbol(m.Symbol, s)))
            .Select(m => m with { Files = m.Files.Where(f => !IsPlannedFile(Normalize(f.FilePath), planned)).ToList() })
            .Where(m => m.Files.Count > 0)
            .DistinctBy(m => m.Symbol, StringComparer.Ordinal) // asked in Phase 0 and again
            .ToList();
        if (uncovered.Count == 0 && uncoveredMore.Count == 0) return new Result(null, new Dictionary<string, string>(), 0);

        var warnings = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var target in targets.Where(IsSymbolChange))
        {
            string symbol = PromptNamedSymbols.PlainName(target.TargetSymbol);
            var files = uncovered
                .Where(e => SameSymbol(e.Symbol, symbol))
                .Select(e => e.FilePath)
                .Concat(uncoveredMore.Where(m => SameSymbol(m.Symbol, symbol)).SelectMany(m => m.Files).Select(f => f.FilePath))
                .Select(path => WorkspaceSymbolFormatter.ToDisplayPath(path, workspaceRoots))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (files.Count == 0) continue;

            string moreFiles = files.Count > MaxNamedFiles ? $" (+{files.Count - MaxNamedFiles} more)" : string.Empty;
            warnings[target.Id] = $"callers of {symbol} outside the plan: {string.Join(", ", files.Take(MaxNamedFiles))}{moreFiles}";
        }

        string callers = (ReferenceExcerptPhase.FormatEntries(uncovered.Select(e => (e, true)).ToList(), workspaceRoots)
            + string.Join(Environment.NewLine, uncoveredMore.Select(m => ReferenceExcerptPhase.MoreLine(m, workspaceRoots)))).TrimEnd();
        return new Result(callers, warnings, uncovered.Count + uncoveredMore.Sum(m => m.Files.Sum(f => f.Count)));
    }

    /// <summary>
    /// A usage file a target edits: the same path, or (a plan names files relative to the workspace, the editor
    /// absolutely) one ending with the target's relative path.
    /// </summary>
    private static bool IsPlannedFile(string usageFile, IReadOnlyList<string> plannedFiles) =>
        plannedFiles.Any(planned =>
            string.Equals(usageFile, planned, StringComparison.OrdinalIgnoreCase)
            || usageFile.EndsWith("/" + planned.TrimStart('/'), StringComparison.OrdinalIgnoreCase));

    private static string Normalize(string? path)
    {
        string p = (path ?? string.Empty).Replace('\\', '/').Trim();
        return p.StartsWith("./", StringComparison.Ordinal) ? p[2..] : p;
    }

    /// <summary>Merges <paramref name="extra"/> into <paramref name="warnings"/>, joining two warnings of one target.</summary>
    public static IReadOnlyDictionary<string, string> Merge(IReadOnlyDictionary<string, string> warnings, IReadOnlyDictionary<string, string> extra)
    {
        if (extra.Count == 0) return warnings;
        var merged = new Dictionary<string, string>(warnings, StringComparer.OrdinalIgnoreCase);
        foreach (var (id, warning) in extra)
        {
            merged[id] = merged.TryGetValue(id, out var existing) ? $"{existing}; {warning}" : warning;
        }
        return merged;
    }
}
