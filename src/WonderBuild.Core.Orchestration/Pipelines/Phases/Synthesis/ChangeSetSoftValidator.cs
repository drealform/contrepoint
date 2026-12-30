using System;
using System.Collections.Generic;
using System.Text;
using WonderBuild.Core.Ipc;
using WonderBuild.Core.Llm.Schemas;

using WonderBuild.Core.Models;
namespace WonderBuild.Core.Orchestration.Pipelines.Phases.Synthesis;

/// <summary>
/// Post-synthesis soft validation. Produces per-target warning strings only — it never
/// blocks, retries, or mutates the plan. Mechanical checks only (exact-match counts,
/// set membership); no shape or grammar heuristics, to avoid false positives on
/// legitimate anchors.
/// </summary>
public static class ChangeSetSoftValidator
{
    /// <summary>
    /// Evaluates all targets and returns TargetId → warning text. Targets that pass (or
    /// cannot be checked due to missing file content) produce no entry. <paramref name="predecessorSymbols"/> are
    /// provided by changes this run builds on that are not on disk yet (a plan's earlier tasks); they count as known
    /// for the consumes check, like the change set's own provided symbols.
    /// </summary>
    public static IReadOnlyDictionary<string, string> Evaluate(
        IReadOnlyList<TargetChangeItem> targets,
        IReadOnlyDictionary<string, string> fileContents,
        HashSet<string> symbolNames,
        IReadOnlyDictionary<string, string> snippetsByTargetId,
        WorkspaceSymbolMapPayload? symbolMap = null,
        IReadOnlyCollection<string>? predecessorSymbols = null)
    {
        ArgumentNullException.ThrowIfNull(targets);
        ArgumentNullException.ThrowIfNull(snippetsByTargetId);

        var warnings = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (targets.Count == 0) return warnings;

        var providedSymbols = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var target in targets)
        {
            if (target.Provides == null) continue;
            foreach (var symbol in target.Provides)
            {
                if (!string.IsNullOrWhiteSpace(symbol)) providedSymbols.Add(symbol.Trim());
            }
        }
        if (predecessorSymbols != null)
        {
            foreach (var symbol in predecessorSymbols)
            {
                if (!string.IsNullOrWhiteSpace(symbol)) providedSymbols.Add(symbol.Trim());
            }
        }

        var builder = new StringBuilder(128);
        foreach (var target in targets)
        {
            if (target.Action.IsManual()) continue; // its text is steps for the user, not code
            builder.Clear();

            AppendWarning(builder, EvaluateAnchorWarning(target, fileContents));
            AppendWarning(builder, EvaluateSymbolAnchorWarning(target));
            AppendWarning(builder, EvaluateFileHeaderRepeatWarning(target, fileContents, snippetsByTargetId));
            AppendWarning(builder, EvaluateLargeReplaceWarning(target, fileContents, snippetsByTargetId));
            AppendWarning(builder, EvaluateReplaceFileWarning(target, symbolMap, snippetsByTargetId));
            fileContents.TryGetValue(target.FilePath, out var targetFileContent);
            AppendWarning(builder, EvaluateConsumesWarning(target, symbolNames, providedSymbols, targetFileContent));
            AppendWarning(builder, EvaluateProvidesWarning(target, snippetsByTargetId));

            if (builder.Length > 0)
            {
                warnings[target.Id] = builder.ToString();
            }
        }

        return warnings;
    }

    /// <summary>
    /// True when the target carries a verbatim anchor that can be counted in the source file.
    /// </summary>
    public static bool IsAnchorCheckable(TargetChangeItem target)
    {
        ArgumentNullException.ThrowIfNull(target);

        return target.Action is not (MutationAction.CreateFile or MutationAction.DeleteFile or MutationAction.ReplaceFile)
            && !string.IsNullOrWhiteSpace(target.SearchAnchor);
    }

    /// <summary>
    /// True when the target's own file is worth reading for the consumes check: it names consumed symbols and
    /// edits an existing file (a created file has no text yet, and a Manual change edits none).
    /// </summary>
    public static bool IsConsumesCheckable(TargetChangeItem target)
    {
        ArgumentNullException.ThrowIfNull(target);

        return target.Consumes is { Count: > 0 } && target.Action is not (MutationAction.CreateFile or MutationAction.Manual);
    }

    /// <summary>
    /// A whole-symbol Replace/Delete must anchor on the declaration of its own 'symbol'. An anchor that does not
    /// contain the symbol name points at a different declaration (e.g. class symbol with a method signature anchor).
    /// </summary>
    public static string? EvaluateSymbolAnchorWarning(TargetChangeItem target)
    {
        ArgumentNullException.ThrowIfNull(target);

        if (!target.Action.IsWholeSymbol()) return null;
        if (string.IsNullOrWhiteSpace(target.SearchAnchor) || string.IsNullOrWhiteSpace(target.TargetSymbol)) return null;

        var bare = ToSymbolName(target.TargetSymbol);
        if (bare.Length == 0 || target.SearchAnchor.Contains(bare, StringComparison.Ordinal)) return null;

        return $"whole-symbol anchor does not declare '{target.TargetSymbol.Trim()}'";
    }

    /// <summary>
    /// Whole-symbol code must not begin with the file's own first line (imports/usings/header) unless the
    /// symbol itself starts the file; otherwise a full file is about to be pasted over a symbol range.
    /// </summary>
    public static string? EvaluateFileHeaderRepeatWarning(
        TargetChangeItem target,
        IReadOnlyDictionary<string, string> fileContents,
        IReadOnlyDictionary<string, string> snippetsByTargetId)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(fileContents);
        ArgumentNullException.ThrowIfNull(snippetsByTargetId);

        if (target.Action != MutationAction.ReplaceSymbol) return null;
        if (!fileContents.TryGetValue(target.FilePath, out var content) || string.IsNullOrEmpty(content)) return null;
        if (!snippetsByTargetId.TryGetValue(target.Id, out var snippet) || string.IsNullOrWhiteSpace(snippet)) return null;

        var fileHeader = FirstNonBlankLine(content);
        if (fileHeader.Length == 0 || !string.Equals(fileHeader, FirstNonBlankLine(snippet), StringComparison.Ordinal)) return null;
        if (string.Equals(fileHeader, FirstNonBlankLine(target.SearchAnchor), StringComparison.Ordinal)) return null;

        return "whole-symbol code repeats the file header; expected only the symbol definition";
    }

    /// <summary>A whole-symbol replacement this long (non-blank lines) is checked for how much of it is new.</summary>
    public const int LargeReplaceLines = 150;

    /// <summary>...and is flagged when at most 1 line in this many is not already in the file.</summary>
    public const int LargeReplaceChangedShareOf = 10;

    /// <summary>
    /// A large whole-symbol replacement that is nearly all copied (a 600-line class rewritten to rename a field in three
    /// places): every copied line is a chance for a silent slip, and the review shows the whole type instead of the edits.
    /// A line counts as new when no line of the current file reads the same (trimmed); a line only moved counts as kept.
    /// </summary>
    public static string? EvaluateLargeReplaceWarning(
        TargetChangeItem target,
        IReadOnlyDictionary<string, string> fileContents,
        IReadOnlyDictionary<string, string> snippetsByTargetId)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(fileContents);
        ArgumentNullException.ThrowIfNull(snippetsByTargetId);

        if (target.Action != MutationAction.ReplaceSymbol) return null;
        if (!fileContents.TryGetValue(target.FilePath, out var content) || string.IsNullOrEmpty(content)) return null;
        if (!snippetsByTargetId.TryGetValue(target.Id, out var snippet) || string.IsNullOrWhiteSpace(snippet)) return null;

        var lines = NonBlankTrimmedLines(snippet);
        if (lines.Count < LargeReplaceLines) return null;

        var fileLines = new HashSet<string>(NonBlankTrimmedLines(content), StringComparer.Ordinal);
        int changed = 0;
        foreach (var line in lines)
        {
            if (!fileLines.Contains(line)) changed++;
        }
        if (changed * LargeReplaceChangedShareOf > lines.Count) return null;

        return $"replaces all {lines.Count} lines of '{target.TargetSymbol.Trim()}' to change {changed}; " +
               "expected one change per edited member";
    }

    private static List<string> NonBlankTrimmedLines(string text)
    {
        var lines = new List<string>();
        foreach (var line in text.Split('\n'))
        {
            var trimmed = line.Trim();
            if (trimmed.Length > 0) lines.Add(trimmed);
        }
        return lines;
    }

    /// <summary>
    /// Full-file code should still contain every symbol the current file outline declares; missing names
    /// indicate truncation or an unintended removal.
    /// </summary>
    public static string? EvaluateReplaceFileWarning(
        TargetChangeItem target,
        WorkspaceSymbolMapPayload? symbolMap,
        IReadOnlyDictionary<string, string> snippetsByTargetId)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(snippetsByTargetId);

        if (target.Action != MutationAction.ReplaceFile) return null;
        if (!snippetsByTargetId.TryGetValue(target.Id, out var snippet) || string.IsNullOrWhiteSpace(snippet)) return null;

        var outline = FindOutline(target.FilePath, symbolMap);
        if (outline == null) return null;

        var existingNames = new HashSet<string>(StringComparer.Ordinal);
        CollectNames(outline.Symbols, existingNames);

        StringBuilder? missing = null;
        foreach (var name in existingNames)
        {
            var bare = ToSymbolName(name);
            if (bare.Length == 0 || snippet.Contains(bare, StringComparison.Ordinal)) continue;

            missing ??= new StringBuilder(64);
            if (missing.Length > 0) missing.Append(", ");
            missing.Append(bare);
        }

        return missing == null ? null : $"full-file code is missing existing symbols: {missing}";
    }

    private static FileSymbolOutline? FindOutline(string targetPath, WorkspaceSymbolMapPayload? symbolMap)
    {
        var outlinePath = ResolveOutlinePath(targetPath, symbolMap);
        if (outlinePath == null) return null;

        foreach (var outline in symbolMap!.Outlines)
        {
            if (string.Equals(outline.FilePath, outlinePath, StringComparison.OrdinalIgnoreCase)) return outline;
        }

        return null;
    }

    private static string FirstNonBlankLine(string text)
    {
        foreach (var line in text.Split('\n'))
        {
            var trimmed = line.Trim();
            if (trimmed.Length > 0) return trimmed;
        }

        return string.Empty;
    }

    /// <summary>
    /// Bare declared name: qualifier, generic arguments, and parameter list removed.
    /// </summary>
    private static string ToSymbolName(string symbol)
    {
        var trimmed = symbol.Trim();
        int paren = trimmed.IndexOf('(');
        return ToBareName(paren >= 0 ? trimmed[..paren] : trimmed);
    }

    private static void AppendWarning(StringBuilder builder, string? warning)
    {
        if (warning == null) return;
        if (builder.Length > 0) builder.Append("; ");
        builder.Append(warning);
    }

    /// <summary>
    /// Exact-match count of the anchor in the hydrated source. Exactly one occurrence is
    /// the only clean state; zero or many produce a warning. Unverifiable targets
    /// (file ops, empty anchor, missing content) return null. An InsertBefore anchored on a lone closing brace of a
    /// type declared in the file is unique too: Hands places it before that type's own closing brace.
    /// </summary>
    public static string? EvaluateAnchorWarning(TargetChangeItem target, IReadOnlyDictionary<string, string> fileContents)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(fileContents);

        if (!IsAnchorCheckable(target)) return null;
        if (!fileContents.TryGetValue(target.FilePath, out var content) || string.IsNullOrEmpty(content)) return null;
        if (IsTypeClosingBraceInsert(target, content)) return null;

        int occurrences = CountOccurrences(NormalizeLineEndings(content), NormalizeLineEndings(target.SearchAnchor));
        return occurrences switch
        {
            1 => null,
            0 => "anchor not found in current file content",
            _ => $"anchor matches {occurrences} locations in file"
        };
    }

    /// <summary>
    /// Every consumed symbol must exist in the workspace symbol index, be provided by another planned change, or be
    /// declared in the target's own file (<paramref name="targetFileContent"/>, its current text). The index is the
    /// lean outline, which leaves out private `_` fields, so the file text is what confirms those. Framework names
    /// (System.*, Microsoft.*, Xunit.*, C# built-in types, xUnit's test attributes) are never in the workspace and are
    /// not checked. In a file of another language the framework's names are not known here, so only a missing member of a
    /// type the workspace has is reported. Unresolved names produce a single warning.
    /// </summary>
    public static string? EvaluateConsumesWarning(
        TargetChangeItem target,
        HashSet<string> symbolNames,
        HashSet<string> providedSymbols,
        string? targetFileContent = null)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(symbolNames);
        ArgumentNullException.ThrowIfNull(providedSymbols);

        if (target.Consumes is not { Count: > 0 }) return null;

        bool isCSharp = target.FilePath.EndsWith(".cs", StringComparison.OrdinalIgnoreCase);
        StringBuilder? unresolved = null;
        foreach (var symbol in target.Consumes)
        {
            if (string.IsNullOrWhiteSpace(symbol)) continue;
            var name = symbol.Trim();
            if (IsKnownSymbol(name, symbolNames) || IsKnownSymbol(name, providedSymbols) || IsMemberOfProvided(name, providedSymbols)) continue;
            if (IsFrameworkName(name) || IsInFileText(name, targetFileContent)) continue;
            if (!isCSharp && !IsMemberOfWorkspaceType(name, symbolNames)) continue;

            unresolved ??= new StringBuilder(64);
            if (unresolved.Length > 0) unresolved.Append(", ");
            unresolved.Append(name);
        }

        return unresolved == null ? null : $"consumes not found in workspace symbols: {unresolved}";
    }

    /// <summary>
    /// Every planned 'provides' name should appear in the target's own synthesized code. Names are compared by
    /// final segment (qualifier and generic arguments dropped). Targets without a snippet cannot be verified. A new
    /// file's own path or name is there once the file is, whatever its text says.
    /// </summary>
    public static string? EvaluateProvidesWarning(TargetChangeItem target, IReadOnlyDictionary<string, string> snippetsByTargetId)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(snippetsByTargetId);

        if (target.Provides is not { Count: > 0 }) return null;
        if (!snippetsByTargetId.TryGetValue(target.Id, out var snippet) || string.IsNullOrWhiteSpace(snippet)) return null;

        StringBuilder? missing = null;
        foreach (var symbol in target.Provides)
        {
            if (string.IsNullOrWhiteSpace(symbol) || IsTheNewFile(symbol, target)) continue;
            var bare = ToBareName(symbol.Trim());
            if (bare.Length == 0 || snippet.Contains(bare, StringComparison.Ordinal)) continue;

            missing ??= new StringBuilder(64);
            if (missing.Length > 0) missing.Append(", ");
            missing.Append(symbol.Trim());
        }

        return missing == null ? null : $"planned provides not found in generated code: {missing}";
    }

    private static bool IsTheNewFile(string provided, TargetChangeItem target)
    {
        if (target.Action != MutationAction.CreateFile) return false;

        string name = PlanDraftValidator.NormalizePath(provided);
        string path = PlanDraftValidator.NormalizePath(target.FilePath);
        return string.Equals(name, path, StringComparison.OrdinalIgnoreCase)
            || string.Equals(name, path[(path.LastIndexOf('/') + 1)..], StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The final name segment: generic arguments and a parameter list are dropped first, so
    /// "Store.GetTop(int)" and "Repo&lt;T&gt;.Save" read as "GetTop" and "Save" (a dot inside the parameters is ignored).
    /// </summary>
    private static string ToBareName(string name)
    {
        int parameters = name.IndexOf('(');
        if (parameters >= 0) name = name[..parameters];

        var withoutGenerics = new StringBuilder(name.Length);
        int depth = 0;
        foreach (var c in name)
        {
            if (c == '<') depth++;
            else if (c == '>' && depth > 0) depth--;
            else if (depth == 0) withoutGenerics.Append(c);
        }

        var bare = withoutGenerics.ToString();
        int lastDot = bare.LastIndexOf('.');
        return lastDot >= 0 ? bare[(lastDot + 1)..] : bare;
    }

    /// <summary>
    /// Matches a consumed name against declared symbols, tolerating qualification ("Ns.Type.Member")
    /// and generic arguments ("Repo&lt;T&gt;") by comparing the final segment without type arguments.
    /// </summary>
    /// <summary>
    /// `Type.Member` of a type a change creates (here or in a needed plan task): the new type's members are not listed as
    /// provided, and its code is not in the workspace yet, so they cannot be checked. Workspace types are not trusted this way.
    /// </summary>
    private static bool IsMemberOfProvided(string name, HashSet<string> providedSymbols)
    {
        int parameters = name.IndexOf('(');
        var path = parameters >= 0 ? name[..parameters] : name;
        int dot = path.LastIndexOf('.');
        return dot > 0 && IsKnownSymbol(path[..dot], providedSymbols);
    }

    /// <summary>
    /// `Type.Member` of a type the workspace declares. A lower-case or longer qualifier (`path.join`, `os.path.join`) is a
    /// module in most languages, and the index ignores case, so the type's name has to match exactly.
    /// </summary>
    private static bool IsMemberOfWorkspaceType(string name, HashSet<string> symbolNames)
    {
        int parameters = name.IndexOf('(');
        var path = parameters >= 0 ? name[..parameters] : name;
        int dot = path.IndexOf('.');
        return dot > 0 && dot == path.LastIndexOf('.') && char.IsUpper(path[0])
            && symbolNames.TryGetValue(ToBareName(path[..dot]), out var declared) && path.StartsWith(declared, StringComparison.Ordinal);
    }

    private static bool IsKnownSymbol(string name, HashSet<string> symbols)
    {
        if (symbols.Contains(name)) return true;

        var bare = ToBareName(name);
        return bare.Length > 0 && symbols.Contains(bare);
    }

    private static readonly string[] FrameworkNamespaces = { "System.", "Microsoft.", "Xunit." };

    /// <summary>C# built-in type keywords and xUnit's test attributes and assertion class: never workspace symbols.</summary>
    private static readonly HashSet<string> FrameworkBareNames = new(StringComparer.Ordinal)
    {
        "bool", "byte", "sbyte", "char", "decimal", "double", "float", "int", "uint", "long", "ulong", "short",
        "ushort", "nint", "nuint", "object", "string", "void", "dynamic",
        "Fact", "Theory", "InlineData", "MemberData", "ClassData", "Assert",
    };

    private static bool IsFrameworkName(string name)
    {
        foreach (var ns in FrameworkNamespaces)
        {
            if (name.StartsWith(ns, StringComparison.Ordinal)) return true;
        }

        return FrameworkBareNames.Contains(ToBareName(name));
    }

    /// <summary>The name's final segment appears as a whole identifier in the file's current text.</summary>
    private static bool IsInFileText(string name, string? fileContent)
    {
        if (string.IsNullOrEmpty(fileContent)) return false;

        var bare = ToBareName(name);
        if (bare.Length == 0) return false;

        int index = 0;
        while ((index = fileContent.IndexOf(bare, index, StringComparison.Ordinal)) >= 0)
        {
            int end = index + bare.Length;
            bool startsWord = index == 0 || !IsIdentifierChar(fileContent[index - 1]);
            bool endsWord = end == fileContent.Length || !IsIdentifierChar(fileContent[end]);
            if (startsWord && endsWord) return true;
            index = end;
        }

        return false;
    }

    private static bool IsIdentifierChar(char c) => char.IsLetterOrDigit(c) || c == '_';

    /// <summary>
    /// Builds the case-insensitive set of all declared symbol names from the workspace outline.
    /// </summary>
    public static HashSet<string> CollectSymbolNames(WorkspaceSymbolMapPayload? symbolMap)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (symbolMap?.Outlines == null) return names;

        foreach (var outline in symbolMap.Outlines)
        {
            CollectNames(outline.Symbols, names);
        }

        return names;
    }

    /// <summary>
    /// Resolves a target's workspace-relative POSIX path to the matching outline file path
    /// (exact or suffix match, case-insensitive). Returns null when no outline matches or when the
    /// suffix is ambiguous (several files share the same relative tail), so the caller skips the check.
    /// </summary>
    public static string? ResolveOutlinePath(string targetPath, WorkspaceSymbolMapPayload? symbolMap)
    {
        if (string.IsNullOrWhiteSpace(targetPath) || symbolMap?.Outlines == null) return null;

        var normalized = targetPath.Replace('\\', '/').Trim('/');
        string? suffixMatch = null;
        foreach (var outline in symbolMap.Outlines)
        {
            var candidate = outline.FilePath.Replace('\\', '/');
            if (string.Equals(candidate, normalized, StringComparison.OrdinalIgnoreCase)) return outline.FilePath;
            if (!candidate.EndsWith("/" + normalized, StringComparison.OrdinalIgnoreCase)) continue;
            if (suffixMatch != null) return null;

            suffixMatch = outline.FilePath;
        }

        return suffixMatch;
    }

    /// <summary>
    /// The identifier an outline entry declares. Outline names carry decoration for the model: a member's type
    /// ("TelemetryChanged : Action?"), a type's bases ("Store : IStore"), parameters ("Run(int)") and generic arguments,
    /// none of which a consumed name repeats.
    /// </summary>
    internal static string ToDeclaredName(string outlineName)
    {
        var trimmed = outlineName.Trim();
        int colon = trimmed.IndexOf(':');
        return ToSymbolName(colon >= 0 ? trimmed[..colon] : trimmed);
    }

    private static void CollectNames(IReadOnlyList<OutlineSymbol>? symbols, HashSet<string> names)
    {
        if (symbols == null) return;

        foreach (var symbol in symbols)
        {
            if (!string.IsNullOrWhiteSpace(symbol.Name))
            {
                names.Add(symbol.Name.Trim());
                string declared = ToDeclaredName(symbol.Name);
                if (declared.Length > 0) names.Add(declared);
            }
            CollectNames(symbol.Children, names);
        }
    }

    /// <summary>
    /// Mirrors Hands' anchorMatcher: an InsertBefore whose anchor is only "}" or "};" and whose symbol is a type
    /// resolves to that type's own closing brace (appending a member), whatever other braces the file holds. Only the
    /// type itself qualifies: a new member's name does not resolve, and Hands then searches the file and refuses.
    /// </summary>
    private static bool IsTypeClosingBraceInsert(TargetChangeItem target, string content)
    {
        if (target.Action != MutationAction.InsertBefore || string.IsNullOrWhiteSpace(target.TargetSymbol)) return false;
        var anchor = target.SearchAnchor.Trim();
        if (anchor is not ("}" or "};")) return false;

        var name = ToSymbolName(target.TargetSymbol);
        if (name.Length == 0) return false;
        var declaration = new System.Text.RegularExpressions.Regex(
            $@"\b(?:class|struct|record|interface|enum)\s+(?:class\s+|struct\s+)?{System.Text.RegularExpressions.Regex.Escape(name)}\b");
        return declaration.IsMatch(content);
    }

    private static string NormalizeLineEndings(string text)
        => text.Contains('\r') ? text.Replace("\r\n", "\n").Replace('\r', '\n') : text;

    private static int CountOccurrences(string text, string anchor)
    {
        int count = 0;
        int index = 0;
        while ((index = text.IndexOf(anchor, index, StringComparison.Ordinal)) != -1)
        {
            count++;
            index += anchor.Length;
        }
        return count;
    }
}
