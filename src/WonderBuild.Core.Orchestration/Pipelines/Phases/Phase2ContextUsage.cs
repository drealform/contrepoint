using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.Ipc;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Orchestration.Pipelines.Phases.Synthesis;
using WonderBuild.Core.Orchestration.Schemas;

namespace WonderBuild.Core.Orchestration.Pipelines.Phases;

/// <summary>How a part of the Phase 2 context (a whole file, or a file's outline entry) was used by the output.</summary>
public enum ContextFileUse
{
    /// <summary>A Phase 2 target edits this file.</summary>
    Edited,

    /// <summary>An outline entry for a file that is also sent whole.</summary>
    SentWhole,

    /// <summary>The output names something this file declares.</summary>
    Referenced,

    /// <summary>The output names nothing this file declares.</summary>
    Unreferenced,

    /// <summary>What the file declares is unknown (no outline, no symbol lines).</summary>
    Unknown
}

public sealed record ContextFileUsage(string Path, int Tokens, ContextFileUse Use, IReadOnlyList<string> MatchedNames);

/// <summary>What Phase 2 had in context (whole files, the symbol outline, the file inventory; sent, or held by a continued proxy chat) against what its output used.</summary>
public sealed record Phase2ContextUsageReport(
    int TotalTokens,
    IReadOnlyList<ContextFileUsage> Files,
    IReadOnlyList<ContextFileUsage> OutlineEntries,
    int OutlineHeaderTokens,
    int InventoryTokens)
{
    /// <summary>Everything not counted as files, outline or inventory (base editor context, separators).</summary>
    public int OtherTokens => Math.Max(0, TotalTokens - Files.Sum(f => f.Tokens) - OutlineEntries.Sum(e => e.Tokens) - OutlineHeaderTokens - InventoryTokens);

    public string Summary()
    {
        static string Part(IReadOnlyList<ContextFileUsage> items, ContextFileUse use) =>
            $"{items.Count(i => i.Use == use)} (~{items.Where(i => i.Use == use).Sum(i => i.Tokens):N0} tok)";

        static string Largest(IReadOnlyList<ContextFileUsage> items) =>
            string.Join(", ", items.Where(i => i.Use == ContextFileUse.Unreferenced).OrderByDescending(i => i.Tokens).Take(8)
                .Select(i => $"{i.Path} (~{i.Tokens:N0})"));

        string unreferencedFiles = Largest(Files);
        string unreferencedOutline = Largest(OutlineEntries);
        return $"context ~{TotalTokens:N0} tok. " +
               $"FILES {Files.Count} ~{Files.Sum(f => f.Tokens):N0}: edited {Part(Files, ContextFileUse.Edited)}, referenced {Part(Files, ContextFileUse.Referenced)}, " +
               $"unreferenced {Part(Files, ContextFileUse.Unreferenced)}, unknown {Part(Files, ContextFileUse.Unknown)}. " +
               $"OUTLINE {OutlineEntries.Count} entries ~{OutlineEntries.Sum(e => e.Tokens) + OutlineHeaderTokens:N0}: target {Part(OutlineEntries, ContextFileUse.Edited)}, " +
               $"sent whole {Part(OutlineEntries, ContextFileUse.SentWhole)}, referenced {Part(OutlineEntries, ContextFileUse.Referenced)}, " +
               $"unreferenced {Part(OutlineEntries, ContextFileUse.Unreferenced)}, unknown {Part(OutlineEntries, ContextFileUse.Unknown)}. " +
               $"INVENTORY ~{InventoryTokens:N0}. OTHER ~{OtherTokens:N0}." +
               (unreferencedFiles.Length > 0 ? $" Unreferenced files: {unreferencedFiles}." : string.Empty) +
               (unreferencedOutline.Length > 0 ? $" Largest unreferenced outline entries: {unreferencedOutline}." : string.Empty);
    }
}

/// <summary>
/// A measurement, not a filter: for each whole file and each symbol-outline entry in the Phase 2 run context, whether
/// the generated code and anchors use it. A file counts as used when a target edits it or the output names something it
/// declares (names shorter than <see cref="MinNameLength"/> are too common to count).
/// </summary>
public static class Phase2ContextUsageAnalyzer
{
    public const int MinNameLength = 4;

    private static readonly Regex FileHeader = new(@"^\[File: (?<path>[^\]\r\n]+)\]\r?$", RegexOptions.Multiline | RegexOptions.CultureInvariant);
    private static readonly Regex SectionHeader = new(@"^=== (?<name>[^=\r\n]+?) ===\r?$", RegexOptions.Multiline | RegexOptions.CultureInvariant);
    private static readonly Regex OutlineEntryHeader = new(@"^\[(?!File: )(?<path>[^\]\r\n]+)\][^\r\n]*\r?$", RegexOptions.Multiline | RegexOptions.CultureInvariant);
    private static readonly Regex Separator = new(@"^={8,}\r?$", RegexOptions.Multiline | RegexOptions.CultureInvariant);
    private static readonly Regex Identifier = new(@"[A-Za-z_][A-Za-z0-9_]*", RegexOptions.CultureInvariant);

    /// <summary>Outline symbol lines start with an optional kind keyword before the declared name.</summary>
    private static readonly Regex OutlineSymbolLine = new(
        @"^\s+(?:(?:class|struct|record|interface|enum|constant|field|property|method|event|delegate|module|namespace|function|variable|ref \w+:)\s+)?(?<name>[A-Za-z_][A-Za-z0-9_]*)",
        RegexOptions.Multiline | RegexOptions.CultureInvariant);

    public static Phase2ContextUsageReport Analyze(
        string? runContext,
        IReadOnlyList<TargetChangeItem> targets,
        IEnumerable<string> outputTexts,
        WorkspaceSymbolMapPayload? symbolMap)
    {
        ArgumentNullException.ThrowIfNull(targets);
        ArgumentNullException.ThrowIfNull(outputTexts);

        string context = runContext ?? string.Empty;
        var words = new HashSet<string>(outputTexts.SelectMany(t => Identifier.Matches(t ?? string.Empty).Select(m => m.Value)), StringComparer.Ordinal);
        bool IsTarget(string path) => targets.Any(t => SamePath(t.FilePath, path));

        var fileBlocks = SplitFileBlocks(context);
        var files = fileBlocks.Select(block =>
        {
            int tokens = TokenEstimator.EstimateTokens(block.Text);
            if (IsTarget(block.Path)) return new ContextFileUsage(block.Path, tokens, ContextFileUse.Edited, Array.Empty<string>());

            var names = OutlineNames(block.Path, symbolMap);
            return names == null
                ? new ContextFileUsage(block.Path, tokens, ContextFileUse.Unknown, Array.Empty<string>())
                : Classify(block.Path, tokens, names, words);
        }).ToList();

        var (outlineSection, outlineHeaderTokens) = OutlineSection(context);
        var outlineEntries = SplitOutlineEntries(outlineSection).Select(entry =>
        {
            int tokens = TokenEstimator.EstimateTokens(entry.Text);
            if (IsTarget(entry.Path)) return new ContextFileUsage(entry.Path, tokens, ContextFileUse.Edited, Array.Empty<string>());
            if (fileBlocks.Any(b => SamePath(b.Path, entry.Path))) return new ContextFileUsage(entry.Path, tokens, ContextFileUse.SentWhole, Array.Empty<string>());

            var names = OutlineNames(entry.Path, symbolMap) ?? EntryNames(entry.Text);
            return names.Count == 0
                ? new ContextFileUsage(entry.Path, tokens, ContextFileUse.Unknown, Array.Empty<string>())
                : Classify(entry.Path, tokens, names, words);
        }).ToList();

        return new Phase2ContextUsageReport(
            TokenEstimator.EstimateTokens(context),
            files,
            outlineEntries,
            outlineHeaderTokens,
            TokenEstimator.EstimateTokens(Section(context, "PROJECT FILE INVENTORY")));
    }

    private static ContextFileUsage Classify(string path, int tokens, IReadOnlyCollection<string> names, HashSet<string> words)
    {
        var matched = names.Where(words.Contains).Take(5).ToList();
        return new ContextFileUsage(path, tokens, matched.Count > 0 ? ContextFileUse.Referenced : ContextFileUse.Unreferenced, matched);
    }

    internal static IReadOnlyCollection<string>? OutlineNames(string path, WorkspaceSymbolMapPayload? symbolMap)
    {
        string? outlinePath = ChangeSetSoftValidator.ResolveOutlinePath(path, symbolMap);
        var outline = outlinePath == null ? null : symbolMap!.Outlines.FirstOrDefault(o => o.FilePath == outlinePath);
        return outline == null ? null : DeclaredNames(outline.Symbols).ToHashSet(StringComparer.Ordinal);
    }

    private static IEnumerable<string> DeclaredNames(IReadOnlyList<OutlineSymbol>? symbols)
    {
        foreach (var symbol in symbols ?? Array.Empty<OutlineSymbol>())
        {
            string name = ChangeSetSoftValidator.ToDeclaredName(symbol.Name);
            if (name.Length >= MinNameLength) yield return name;
            foreach (var child in DeclaredNames(symbol.Children)) yield return child;
        }
    }

    /// <summary>Names read from the entry's own symbol lines, for files the symbol map does not cover.</summary>
    internal static IReadOnlyCollection<string> EntryNames(string entryText) =>
        OutlineSymbolLine.Matches(entryText).Select(m => m.Groups["name"].Value).Where(n => n.Length >= MinNameLength).ToHashSet(StringComparer.Ordinal);

    internal static List<(string Path, string Text)> SplitFileBlocks(string context)
    {
        var headers = FileHeader.Matches(context);
        var blocks = new List<(string, string)>(headers.Count);
        for (int i = 0; i < headers.Count; i++)
        {
            int start = headers[i].Index;
            int end = i + 1 < headers.Count ? headers[i + 1].Index : context.Length;
            int nextSection = context.IndexOf("\n===", start, end - start, StringComparison.Ordinal);
            blocks.Add((headers[i].Groups["path"].Value.Trim(), context[start..(nextSection >= 0 ? nextSection : end)]));
        }

        return blocks;
    }

    /// <summary>The symbol-outline section's body and the tokens of its own header lines (title, legend).</summary>
    internal static (string Body, int HeaderTokens) OutlineSection(string context)
    {
        string body = Section(context, "SYMBOL OUTLINE");
        var firstEntry = OutlineEntryHeader.Match(body);
        if (!firstEntry.Success) return (body, TokenEstimator.EstimateTokens(body));
        return (body[firstEntry.Index..], TokenEstimator.EstimateTokens(body[..firstEntry.Index]));
    }

    internal static List<(string Path, string Text)> SplitOutlineEntries(string outline)
    {
        var headers = OutlineEntryHeader.Matches(outline);
        var entries = new List<(string, string)>(headers.Count);
        for (int i = 0; i < headers.Count; i++)
        {
            int start = headers[i].Index;
            int end = i + 1 < headers.Count ? headers[i + 1].Index : outline.Length;
            entries.Add((headers[i].Groups["path"].Value.Trim(), outline[start..end]));
        }

        return entries;
    }

    /// <summary>Text of the first section whose title contains <paramref name="titlePart"/>, up to its closing rule or the next section.</summary>
    private static string Section(string context, string titlePart)
    {
        var header = SectionHeader.Matches(context).FirstOrDefault(m => m.Groups["name"].Value.Contains(titlePart, StringComparison.OrdinalIgnoreCase));
        if (header == null) return string.Empty;

        int start = header.Index;
        int afterHeader = header.Index + header.Length;
        var closing = Separator.Match(context, afterHeader);
        var nextSection = SectionHeader.Match(context, afterHeader);
        int end = new[] { closing.Success ? closing.Index + closing.Length : context.Length, nextSection.Success ? nextSection.Index : context.Length }.Min();
        return context[start..end];
    }

    internal static bool SamePath(string? a, string b)
    {
        if (string.IsNullOrWhiteSpace(a)) return false;
        string x = a.Replace('\\', '/').TrimStart('.', '/');
        string y = b.Replace('\\', '/').TrimStart('.', '/');
        return string.Equals(x, y, StringComparison.OrdinalIgnoreCase)
            || x.EndsWith("/" + y, StringComparison.OrdinalIgnoreCase)
            || y.EndsWith("/" + x, StringComparison.OrdinalIgnoreCase);
    }
}


/// <summary>
/// Narrows the symbol outline Phase 2 is sent to the files the task touches. An entry stays when the file declares a
/// name (matched ignoring case, so C# and TypeScript spellings meet) that appears in the user prompt, the target files,
/// the example files a new file follows, the planned changes (anchors, symbols, descriptions, consumes/provides) or the
/// architectural notes; then one level further, when it declares a type the kept entries' signatures name. Whole files,
/// the inventory and everything else in the run context are left as they are.
/// </summary>
public static class Phase2OutlineFilter
{
    // Whether it runs is the run's RunSettings.NarrowPhase2Outline (on by default: a narrowed outline makes Phase 2's
    // run context differ from Phase 1's, so the shared prompt prefix can no longer be served from the provider's cache).

    private static readonly Regex Identifier = new(@"[A-Za-z_][A-Za-z0-9_]*", RegexOptions.CultureInvariant);
    private static readonly Regex Separator = new(@"\r?\n={8,}\r?$", RegexOptions.CultureInvariant);

    /// <summary>A type-level outline line: two-space indent, an optional kind keyword, then the type's name.</summary>
    private static readonly Regex TypeLine = new(
        @"^  (?:(?:class|struct|record|interface|enum|module|namespace|function|type)\s+)?(?<name>[A-Za-z_][A-Za-z0-9_]*)",
        RegexOptions.Multiline | RegexOptions.CultureInvariant);

    private static readonly string[] ContainerKinds = { "namespace", "module", "package" };

    public static string Filter(
        string? runContext,
        IReadOnlyList<TargetChangeItem> targets,
        string? architecturalNotes,
        WorkspaceSymbolMapPayload? symbolMap,
        out int removedEntries,
        string? userPrompt = null,
        IReadOnlyCollection<string>? exampleFilePaths = null)
    {
        ArgumentNullException.ThrowIfNull(targets);
        removedEntries = 0;
        string context = runContext ?? string.Empty;

        var (body, _) = Phase2ContextUsageAnalyzer.OutlineSection(context);
        var rawEntries = Phase2ContextUsageAnalyzer.SplitOutlineEntries(body);
        int bodyStart = body.Length == 0 ? -1 : context.IndexOf(body, StringComparison.Ordinal);
        if (rawEntries.Count == 0 || bodyStart < 0) return context;

        // The closing rule after the last entry belongs to the section, not to that entry.
        string closing = string.Empty;
        var entries = rawEntries.Select((e, i) =>
        {
            if (i == rawEntries.Count - 1 && Separator.Match(e.Text) is { Success: true } sep)
            {
                closing = e.Text[sep.Index..];
                return (e.Path, Text: e.Text[..sep.Index] + "\n");
            }
            return (e.Path, e.Text);
        }).ToList();

        bool IsTarget(string path) => targets.Any(t => Phase2ContextUsageAnalyzer.SamePath(t.FilePath, path));
        bool IsExample(string path) => exampleFilePaths?.Any(p => Phase2ContextUsageAnalyzer.SamePath(p, path)) == true;

        // Code (anchors, names, files) counts in full; prose (prompt, descriptions, notes) only for its code-like words,
        // so ordinary words such as "level" or "option" do not keep every file with a member of that name.
        var codeText = targets
            .SelectMany(t => new[] { t.SearchAnchor, t.TargetSymbol }
                .Concat(t.Consumes ?? Array.Empty<string>())
                .Concat(t.Provides ?? Array.Empty<string>()))
            .Concat(Phase2ContextUsageAnalyzer.SplitFileBlocks(context)
                .Where(b => IsTarget(b.Path) || IsExample(b.Path))
                .Select(b => b.Text));
        var proseText = targets.Select(t => t.Description).Append(architecturalNotes).Append(userPrompt);
        var relevant = Identifiers(codeText);
        relevant.UnionWith(Identifiers(proseText).Where(IsCodeLike));

        var keep = entries.Select(e =>
        {
            if (IsTarget(e.Path)) return true;
            var names = Phase2ContextUsageAnalyzer.OutlineNames(e.Path, symbolMap) ?? Phase2ContextUsageAnalyzer.EntryNames(e.Text);
            return names.Count == 0 || names.Any(relevant.Contains);
        }).ToArray();

        // One level further: types the kept entries' signatures name (a member's type, a base, a parameter).
        var signatureNames = Identifiers(entries.Where((_, i) => keep[i]).Select(e => e.Text));
        for (int i = 0; i < entries.Count; i++)
        {
            if (!keep[i] && TypeNames(entries[i].Path, entries[i].Text, symbolMap).Any(signatureNames.Contains)) keep[i] = true;
        }

        var kept = new System.Text.StringBuilder();
        for (int i = 0; i < entries.Count; i++)
        {
            if (keep[i]) kept.Append(entries[i].Text);
            else removedEntries++;
        }

        return context[..bodyStart] + kept.ToString().TrimEnd('\r', '\n') + (closing.Length > 0 ? closing : "\n") + context[(bodyStart + body.Length)..];
    }

    private static bool IsCodeLike(string word) => word.Contains('_') || word.Any(char.IsUpper);

    private static HashSet<string> Identifiers(IEnumerable<string?> texts) =>
        new(texts.SelectMany(t => Identifier.Matches(t ?? string.Empty).Select(m => m.Value)), StringComparer.OrdinalIgnoreCase);

    /// <summary>The types a file declares (top-level symbols, looking inside namespaces/modules), not its members.</summary>
    private static IReadOnlyCollection<string> TypeNames(string path, string entryText, WorkspaceSymbolMapPayload? symbolMap)
    {
        string? outlinePath = ChangeSetSoftValidator.ResolveOutlinePath(path, symbolMap);
        var outline = outlinePath == null ? null : symbolMap!.Outlines.FirstOrDefault(o => o.FilePath == outlinePath);
        if (outline == null)
        {
            return TypeLine.Matches(entryText).Select(m => m.Groups["name"].Value)
                .Where(n => n.Length >= Phase2ContextUsageAnalyzer.MinNameLength).ToList();
        }

        return outline.Symbols
            .SelectMany(s => ContainerKinds.Contains(s.Kind, StringComparer.OrdinalIgnoreCase) ? s.Children ?? Array.Empty<OutlineSymbol>() : new[] { s })
            .Select(s => ChangeSetSoftValidator.ToDeclaredName(s.Name))
            .Where(n => n.Length >= Phase2ContextUsageAnalyzer.MinNameLength)
            .ToList();
    }
}
