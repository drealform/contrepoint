using System;
using System.Collections.Generic;
using System.Linq;
using WonderBuild.Core.Models;
using WonderBuild.Hands.Host.Core.Locator;

namespace WonderBuild.Hands.Host.Core;

/// <summary>Net (open - close) delimiter counts.</summary>
public readonly record struct DelimiterDelta(int BraceDelta, int ParenDelta, int BracketDelta);

/// <summary>One symbol of a flattened tree: its base identifier, its parent's dotted key and its own.</summary>
public sealed record FlattenedSymbolEntry(string Id, string RawName, string ParentPath, string FullKey, SymbolKind Kind, bool IsTopLevel);

/// <summary>Why a post-edit check rejected an applied edit.</summary>
public enum VerificationFailureStage
{
    SyntaxBalance,
    AstIntegrity,
}

/// <summary>The outcome of a post-edit check: valid, or the stage that failed and why.</summary>
public sealed record PostEditVerificationResult(bool Valid, VerificationFailureStage? FailureStage = null, string? Reason = null)
{
    public static readonly PostEditVerificationResult Passed = new(true);
}

/// <summary>What the post-edit check compares.</summary>
/// <param name="PreserveTargetMembers">Members of the replaced target must survive too, except those named like it (see SymbolResolutionResult.PreserveMembers).</param>
public sealed record PostEditVerificationInput(
    string LanguageId,
    string BeforeText,
    string AfterText,
    IReadOnlyList<SymbolNode>? BeforeSymbols,
    IReadOnlyList<SymbolNode>? AfterSymbols,
    string? TargetSymbol,
    string Action,
    bool PreserveTargetMembers = false);

/// <summary>Checks an applied edit: delimiter and markup balance, and the symbol tree (core/astVerifier.ts).</summary>
public static class AstVerifier
{
    /// <summary>Counts net (open - close) delimiter balance for '{}', '()', and '[]' outside comments and string literals.</summary>
    public static DelimiterDelta ComputeDelimiterDelta(string text, string? languageId = null)
    {
        int brace = 0, paren = 0, bracket = 0;
        BraceScanner.ScanCodeChars(text, (_, ch) =>
        {
            switch (ch)
            {
                case '{': brace++; break;
                case '}': brace--; break;
                case '(': paren++; break;
                case ')': paren--; break;
                case '[': bracket++; break;
                case ']': bracket--; break;
            }
            return false;
        }, languageId, "{}()[]");
        return new DelimiterDelta(brace, paren, bracket);
    }

    public static List<FlattenedSymbolEntry> FlattenDocumentSymbols(IReadOnlyList<SymbolNode>? symbols, string parentPath = "", bool isTopLevel = true)
    {
        var entries = new List<FlattenedSymbolEntry>();
        Flatten(symbols, parentPath, isTopLevel, entries);
        return entries;
    }

    private static void Flatten(IReadOnlyList<SymbolNode>? symbols, string parentPath, bool isTopLevel, List<FlattenedSymbolEntry> entries)
    {
        if (symbols == null || symbols.Count == 0) return;
        foreach (var sym in symbols)
        {
            string id = NormalizedTextScanner.ExtractBaseIdentifier(sym.Name);
            if (id.Length == 0) id = JsText.ToLower(JsText.Trim(sym.Name));
            string fullKey = parentPath.Length > 0 ? $"{parentPath}.{id}" : id;
            entries.Add(new FlattenedSymbolEntry(id, sym.Name, parentPath, fullKey, sym.Kind, isTopLevel));
            if (sym.Children is { Count: > 0 }) Flatten(sym.Children, fullKey, false, entries);
        }
    }

    private static int CountSelfNestedTypes(List<FlattenedSymbolEntry> entries)
    {
        // As a Map built from the entries: the last entry of a key wins.
        var byKey = new Dictionary<string, FlattenedSymbolEntry>(StringComparer.Ordinal);
        foreach (var e in entries) byKey[e.FullKey] = e;
        return entries.Count(e =>
        {
            FlattenedSymbolEntry? parent = null;
            if (e.ParentPath.Length > 0) byKey.TryGetValue(e.ParentPath, out parent);
            return parent != null && SymbolMatching.IsTypeSymbolKind(e.Kind) && SymbolMatching.IsTypeSymbolKind(parent.Kind) && parent.Id == e.Id;
        });
    }

    /// <summary>
    /// The entry the target names. A qualified target ("ClassB.Run") is the entry whose dotted key ends with its path;
    /// else the target's base name is taken, and only when the symbols of that name are one (overloads share their key) or
    /// nested in the first: of two classes' Run, which one an unqualified "Run" means is not known.
    /// </summary>
    private static FlattenedSymbolEntry? MatchTarget(List<FlattenedSymbolEntry> entries, string targetSymbol, string targetId)
    {
        string? qualified = QualifiedKey(targetSymbol, targetId);
        if (qualified != null)
        {
            var exact = entries.FirstOrDefault(s => s.FullKey == qualified || s.FullKey.EndsWith("." + qualified, StringComparison.Ordinal));
            if (exact != null) return exact;
        }
        var named = entries.Where(s => s.Id == targetId || s.FullKey.EndsWith("." + targetId, StringComparison.Ordinal)).ToList();
        if (named.Count == 0) return null;
        // The first (outermost) is meant when every other one is inside it: a type and its constructor share its name.
        var first = named[0];
        return named.All(s => s.FullKey == first.FullKey || s.FullKey.StartsWith(first.FullKey + ".", StringComparison.Ordinal)) ? first : null;
    }

    /// <summary>The target's dotted key as <see cref="Flatten"/> builds keys ("ClassB.Run(int)" is "classb.run"); null without a qualifier.</summary>
    private static string? QualifiedKey(string targetSymbol, string targetId)
    {
        string head = targetSymbol.Split('(')[0];
        var path = new System.Text.StringBuilder(head.Length);
        int depth = 0;
        foreach (char ch in head)
        {
            if (ch == '<') depth++;
            else if (ch == '>') depth = Math.Max(0, depth - 1);
            else if (depth == 0) path.Append(ch);
        }
        var parts = path.ToString().Split('.').Select(NormalizedTextScanner.ExtractBaseIdentifier).Where(p => p.Length > 0).ToList();
        if (parts.Count < 2) return null;
        parts[^1] = targetId;
        return string.Join(".", parts);
    }

    /// <summary>A DeleteSymbol of the file's only symbol (with its members) leaves an empty tree on purpose.</summary>
    private static bool DeletesEverySymbol(ActionTraits traits, FlattenedSymbolEntry? target, List<FlattenedSymbolEntry> before) =>
        traits.Action == MutationAction.DeleteSymbol && target != null &&
        before.All(s => s.FullKey == target.FullKey || s.FullKey.StartsWith(target.FullKey + ".", StringComparison.Ordinal));

    private static PostEditVerificationResult Fail(VerificationFailureStage stage, string reason) => new(false, stage, reason);

    private static string Imbalance(int diff, char open, char close) => diff > 0 ? $"{diff} unclosed '{open}'" : $"{Math.Abs(diff)} extra '{close}'";

    public static PostEditVerificationResult VerifyPostEditIntegrity(PostEditVerificationInput p)
    {
        // 1. Lexical Delimiter Balance Check (for C-family / brace languages)
        if (BraceScanner.BraceLanguages.Contains(p.LanguageId))
        {
            var beforeDelims = ComputeDelimiterDelta(p.BeforeText, p.LanguageId);
            var afterDelims = ComputeDelimiterDelta(p.AfterText, p.LanguageId);

            if (beforeDelims.BraceDelta != afterDelims.BraceDelta)
            {
                return Fail(VerificationFailureStage.SyntaxBalance,
                    $"Syntax balance failed: mutation introduced {Imbalance(afterDelims.BraceDelta - beforeDelims.BraceDelta, '{', '}')} in file.");
            }
            if (beforeDelims.ParenDelta != afterDelims.ParenDelta)
            {
                return Fail(VerificationFailureStage.SyntaxBalance,
                    $"Syntax balance failed: mutation introduced {Imbalance(afterDelims.ParenDelta - beforeDelims.ParenDelta, '(', ')')} in file.");
            }
            if (beforeDelims.BracketDelta != afterDelims.BracketDelta)
            {
                return Fail(VerificationFailureStage.SyntaxBalance,
                    $"Syntax balance failed: mutation introduced {Imbalance(afterDelims.BracketDelta - beforeDelims.BracketDelta, '[', ']')} in file.");
            }
        }

        // 1b. Markup tag balance: an edit must not leave more (or fewer) unclosed elements than the file had.
        if (MarkupLocator.MarkupLanguages.Contains(p.LanguageId))
        {
            int diff = MarkupLocator.MarkupTagBalance(p.AfterText) - MarkupLocator.MarkupTagBalance(p.BeforeText);
            if (diff != 0)
            {
                string detail = diff > 0 ? $"{diff} unclosed element(s)" : $"{Math.Abs(diff)} extra closing tag(s)";
                return Fail(VerificationFailureStage.SyntaxBalance, $"Markup balance failed: mutation introduced {detail} in file.");
            }
        }

        // If full-file replacement or LSP did not provide symbols prior to edit, lexical check is sufficient
        var traits = MutationActions.TraitsOf(p.Action);
        if (traits.Action == MutationAction.ReplaceFile || p.BeforeSymbols == null || p.BeforeSymbols.Count == 0)
        {
            return PostEditVerificationResult.Passed;
        }

        var beforeFlat = FlattenDocumentSymbols(p.BeforeSymbols);
        var afterFlat = FlattenDocumentSymbols(p.AfterSymbols);

        string targetId = string.IsNullOrEmpty(p.TargetSymbol) ? "" : NormalizedTextScanner.ExtractBaseIdentifier(p.TargetSymbol);

        // Locate the target symbol entry in beforeFlat to identify its parent & children
        var matchedTargetBefore = targetId.Length > 0 ? MatchTarget(beforeFlat, p.TargetSymbol!, targetId) : null;

        // 2. AST Collapse Check: an empty tree is a collapse, unless the edit deleted the file's only symbol (and its members).
        if (beforeFlat.Count > 0 && afterFlat.Count == 0 && !DeletesEverySymbol(traits, matchedTargetBefore, beforeFlat))
        {
            return Fail(VerificationFailureStage.AstIntegrity, "AST verification failed: document symbol tree collapsed after edit.");
        }

        // 3a. A type nested directly in a same-named type is a compile error wherever members may share their type's name
        // (e.g. a whole-type replacement applied to its constructor); only nesting the edit introduced is rejected.
        if (CountSelfNestedTypes(afterFlat) > CountSelfNestedTypes(beforeFlat))
        {
            return Fail(VerificationFailureStage.AstIntegrity, "AST verification failed: edit nested a type inside a type of the same name.");
        }

        bool replaces = traits.Action is MutationAction.ReplaceBlock or MutationAction.ReplaceSymbol;

        // 3. Target Symbol Survival Check (for Replace / Modify)
        if (matchedTargetBefore != null && replaces)
        {
            bool targetStillExists = afterFlat.Any(s => s.Id == matchedTargetBefore.Id);
            // A rename replaces the target with a new symbol of the same kind under the same parent.
            var beforeKeys = new HashSet<string>(beforeFlat.Select(s => s.FullKey), StringComparer.Ordinal);
            bool replacedBySameKind = afterFlat.Any(s =>
                s.ParentPath == matchedTargetBefore.ParentPath && s.Kind == matchedTargetBefore.Kind && !beforeKeys.Contains(s.FullKey));
            if (!targetStillExists && !replacedBySameKind)
            {
                return Fail(VerificationFailureStage.AstIntegrity,
                    $"AST verification failed: target symbol '{matchedTargetBefore.RawName}' disappeared from AST after edit.");
            }
        }

        // 3b. A type replaced although the anchor named its same-name member must keep its other members: the code was meant
        // for that member, so a member it lacks was dropped by accident, not removed on purpose.
        if (p.PreserveTargetMembers && matchedTargetBefore != null)
        {
            string memberPrefix = matchedTargetBefore.FullKey + ".";
            var afterKeys = new HashSet<string>(afterFlat.Select(s => s.FullKey), StringComparer.Ordinal);
            var dropped = beforeFlat.Where(s =>
                s.ParentPath == matchedTargetBefore.FullKey && s.Id != matchedTargetBefore.Id &&
                s.FullKey.StartsWith(memberPrefix, StringComparison.Ordinal) && !afterKeys.Contains(s.FullKey)).ToList();
            if (dropped.Count > 0)
            {
                return Fail(VerificationFailureStage.AstIntegrity,
                    $"AST verification failed: replacement of '{matchedTargetBefore.RawName}' was anchored on its same-name member " +
                    $"but replaced the whole type and dropped existing member(s): {string.Join(", ", dropped.Select(s => s.RawName))}.");
            }
        }

        // 4. Collateral Symbol Preservation Check (all sibling/unrelated symbols outside targetSymbol must survive)
        var afterKeyCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var s in afterFlat) afterKeyCounts[s.FullKey] = afterKeyCounts.GetValueOrDefault(s.FullKey) + 1;

        // In insertion order, as the core's Map iterates: the first key short of its count is the one reported.
        var beforeKeyCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        var beforeKeyOrder = new List<string>();
        foreach (var s in beforeFlat)
        {
            // Skip the target symbol itself and any inner symbols nested inside targetSymbol when it is replaced/deleted
            if (matchedTargetBefore != null)
            {
                if (s.FullKey == matchedTargetBefore.FullKey || s.FullKey.StartsWith(matchedTargetBefore.FullKey + ".", StringComparison.Ordinal)) continue;
            }
            else if (targetId.Length > 0 && (s.Id == targetId || s.ParentPath == targetId || s.ParentPath.EndsWith("." + targetId, StringComparison.Ordinal)))
            {
                continue;
            }

            if (beforeKeyCounts.TryGetValue(s.FullKey, out int count))
            {
                beforeKeyCounts[s.FullKey] = count + 1;
            }
            else
            {
                beforeKeyCounts[s.FullKey] = 1;
                beforeKeyOrder.Add(s.FullKey);
            }
        }

        foreach (string fullKey in beforeKeyOrder)
        {
            int actualCount = afterKeyCounts.GetValueOrDefault(fullKey);
            if (actualCount < beforeKeyCounts[fullKey])
            {
                var sampleEntry = beforeFlat.FirstOrDefault(s => s.FullKey == fullKey);
                string displaySym = sampleEntry?.RawName ?? fullKey;
                return Fail(VerificationFailureStage.AstIntegrity, $"AST verification failed: mutation corrupted or removed adjacent symbol '{displaySym}'.");
            }
        }

        return PostEditVerificationResult.Passed;
    }
}
