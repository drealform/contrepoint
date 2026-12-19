using System;
using System.Collections.Generic;
using System.Linq;
using static WonderBuild.Hands.Host.Core.Locator.NormalizedTextScanner;

namespace WonderBuild.Hands.Host.Core.Locator;

/// <summary>The outcome of looking for the target in one answer of the language server.</summary>
public enum SymbolTreeMatchKind
{
    Found,
    Unhealthy,
    Absent,
}

/// <param name="Result">Null when <see cref="Kind"/> is Absent.</param>
public sealed record SymbolTreeMatch(SymbolTreeMatchKind Kind, SymbolResolutionResult? Result = null);

/// <summary>Picking the target among a language server's symbols (core/locator/symbolMatching.ts).</summary>
public static class SymbolMatching
{
    /// <summary>
    /// Symbol kinds without a body. Some language servers (Roslyn) report only the declarator for these, so the range is
    /// extended to the end of the declaration statement before it is checked and used.
    /// </summary>
    private static readonly HashSet<SymbolKind> StatementSymbolKinds = new() { SymbolKind.Field, SymbolKind.Constant, SymbolKind.Event };

    private const int MaxStatementLines = 40;

    private static readonly HashSet<SymbolKind> TypeSymbolKinds = new() { SymbolKind.Class, SymbolKind.Struct, SymbolKind.Interface, SymbolKind.Enum };

    public static bool IsTypeSymbolKind(SymbolKind kind) => TypeSymbolKinds.Contains(kind);

    public static Range ExtendToStatementEnd(TextSnapshot document, Range range)
    {
        int lastLine = Math.Min(document.LineCount - 1, range.End.Line + MaxStatementLines);
        var searchRange = new Range(range.Start, document.LineAt(lastLine).Range.End);
        string text = document.GetText(searchRange).Replace("\r\n", "\n");
        int terminator = BraceScanner.FindStatementTerminator(text, document.LanguageId);
        if (terminator < 0) return range;

        string before = text.Substring(0, terminator + 1);
        int lastNewline = before.LastIndexOf('\n');
        var end = lastNewline < 0
            ? new Position(range.Start.Line, range.Start.Character + before.Length)
            : new Position(range.Start.Line + before.Count(c => c == '\n'), before.Length - lastNewline - 1);
        return end.IsAfter(range.End) ? new Range(range.Start, end) : range;
    }

    /// <summary>
    /// Every symbol whose base identifier matches, in document order with parents before their children. A qualified name
    /// ("SafetyEffect.Apply") keeps only the matches declared directly in a symbol of that name, so a file where an
    /// interface and several classes each declare Apply resolves to the named class's. When none sits in such a parent (the
    /// qualifier is a namespace or was misspelled), all matches are kept. A type and its constructor ("Foo.Foo") are left
    /// to PickSymbol's size rule: a kept type keeps its same-name members. An explicit interface implementation ("IFoo.Run"
    /// declared in a class) counts as in IFoo.
    /// </summary>
    public static List<SymbolNode> FindSymbolsByName(IReadOnlyList<SymbolNode> symbols, string rawTargetName) =>
        MatchByName(symbols, rawTargetName).Kept.Select(m => m.Symbol).ToList();

    private sealed record NameMatch(SymbolNode Symbol, SymbolNode? Parent);

    private sealed record NameMatches(List<NameMatch> Kept, List<NameMatch> All);

    /// <summary>FindSymbolsByName's matches: those kept, and every match before the qualifier narrowed them.</summary>
    private static NameMatches MatchByName(IReadOnlyList<SymbolNode> symbols, string rawTargetName)
    {
        string targetId = ExtractBaseIdentifier(rawTargetName);
        var matches = new List<NameMatch>();
        if (targetId.Length == 0) return new NameMatches(new List<NameMatch>(), new List<NameMatch>());

        void Visit(IReadOnlyList<SymbolNode> nodes, SymbolNode? parent)
        {
            foreach (var sym in nodes)
            {
                if (ExtractBaseIdentifier(sym.Name) == targetId) matches.Add(new NameMatch(sym, parent));
                if (sym.Children != null && sym.Children.Count > 0) Visit(sym.Children, sym);
            }
        }
        Visit(symbols, null);

        string? qualifier = ExtractParentQualifier(rawTargetName);
        if (!string.IsNullOrEmpty(qualifier) && qualifier != targetId)
        {
            bool Named(NameMatch m) =>
                (m.Parent != null && ExtractBaseIdentifier(m.Parent.Name) == qualifier) ||
                ExtractParentQualifier(m.Symbol.Name) == qualifier;
            var kept = new HashSet<SymbolNode>(matches.Where(Named).Select(m => m.Symbol), ReferenceEqualityComparer.Instance);
            if (kept.Count > 0)
            {
                return new NameMatches(matches.Where(m => kept.Contains(m.Symbol) || (m.Parent != null && kept.Contains(m.Parent))).ToList(), matches);
            }
        }
        return new NameMatches(matches, matches);
    }

    private static int LineSpanOf(SymbolNode s) => s.Range.End.Line - s.Range.Start.Line;

    /// <summary>The first candidate with the fewest lines (reduce keeping the best on ties).</summary>
    private static T? Smallest<T>(IEnumerable<T> items, Func<T, SymbolNode> symbol) where T : class
    {
        T? best = null;
        foreach (var item in items)
        {
            if (best == null || LineSpanOf(symbol(item)) < LineSpanOf(symbol(best))) best = item;
        }
        return best;
    }

    /// <summary>The line of the anchor's one strict match in the document; null when it is absent or repeated.</summary>
    private static int? UniqueAnchorLine(TextSnapshot document, string anchor)
    {
        var span = FindNormalizedAnchorRange(document, anchor, 0, document.LineCount - 1, new AnchorSearchOptions(Strict: true));
        if (span == null || (span.MatchCount ?? 1) > 1) return null;
        return span.StartPos.Line;
    }

    private static bool HasText(string? anchor) => anchor != null && !JsText.IsBlank(anchor);

    /// <summary>
    /// The qualifier and the anchor disagree: the plan names one type's member ("SafetyEffect.Apply"), but its anchor occurs
    /// once in the file, inside a same-name member of another type that the qualifier left out. The name wins; this returns
    /// that other member's name ("StormEffect.Apply") so the user is told. Null when they agree, or the anchor is absent,
    /// repeated or elsewhere.
    /// </summary>
    private static string? AnchorInOtherMatch(TextSnapshot document, NameMatches match, string? anchor)
    {
        if (match.Kept.Count == match.All.Count || !HasText(anchor)) return null;
        int? found = UniqueAnchorLine(document, anchor!);
        if (found is not int line) return null;
        bool Contains(SymbolNode s) => s.Range.Start.Line <= line && line <= s.Range.End.Line;
        if (match.Kept.Any(m => Contains(m.Symbol))) return null;
        var other = Smallest(match.All.Where(m => Contains(m.Symbol)), m => m.Symbol);
        if (other == null) return null;
        string name = SymbolPath.BareSymbolName(other.Symbol.Name);
        return other.Parent != null && !name.Contains('.') ? $"{SymbolPath.BareSymbolName(other.Parent.Name)}.{name}" : name;
    }

    /// <summary>
    /// Chooses among same-name overloads (symbols of the first match's kind): the innermost one containing the anchor's
    /// unique match. A type and its constructor are not overloads: which one a plan means is ambiguous, and synthesis may
    /// emit either, so the first match (the type) is kept. Without an anchor, or when it does not single one out, the first
    /// match is kept.
    /// </summary>
    public static SymbolNode? PickSymbolByAnchor(TextSnapshot document, IReadOnlyList<SymbolNode> candidates, string? anchor)
    {
        if (candidates.Count <= 1 || !HasText(anchor)) return candidates.Count > 0 ? candidates[0] : null;

        int? found = UniqueAnchorLine(document, anchor!);
        if (found is not int line) return candidates[0];

        var kind = candidates[0].Kind;
        var containing = candidates.Where(c => c.Kind == kind && c.Range.Start.Line <= line && line <= c.Range.End.Line).ToList();
        if (containing.Count == 0) return candidates[0];
        return Smallest(containing, c => c);
    }

    /// <summary>
    /// Resolves a same-name clash. A type and a member named like it (a constructor in C#, Java, C++) are told apart for
    /// full-symbol replacements by size alone: the member wins only when the replacement's line count is closer to the
    /// member's than to the type's; otherwise the type wins (see IsTypeChosenOverAnchoredMember for the contradictory
    /// case). All other clashes are overloads, decided by the anchor.
    /// </summary>
    public static SymbolNode? PickSymbol(TextSnapshot document, IReadOnlyList<SymbolNode> candidates, string? anchor = null, string? fullSymbolReplacement = null)
    {
        // A whole-symbol delete (empty code) has nothing to size: its anchor, the symbol's declaration line, names it
        if (fullSymbolReplacement == "")
        {
            return PickSymbolDeclaredAtAnchor(document, candidates, anchor) ?? PickSymbolByAnchor(document, candidates, anchor);
        }
        var type = candidates.Count > 0 ? candidates[0] : null;
        if (type != null && fullSymbolReplacement != null && IsTypeSymbolKind(type.Kind))
        {
            var nearest = PickSymbolByAnchor(document, SameNameMembers(type, candidates), anchor);
            if (nearest != null && IsCloserInSize(fullSymbolReplacement, nearest, type)) return nearest;
        }
        return PickSymbolByAnchor(document, candidates, anchor);
    }

    /// <summary>
    /// For a delete, a type/constructor clash is decided by the anchor's first line: the candidate whose header (attributes
    /// through its name) holds it is the one meant, e.g. 'public class X' picks the type and 'public X()' the constructor.
    /// Null when the anchor is absent, ambiguous, or in no candidate's header.
    /// </summary>
    private static SymbolNode? PickSymbolDeclaredAtAnchor(TextSnapshot document, IReadOnlyList<SymbolNode> candidates, string? anchor)
    {
        if (candidates.Count <= 1 || !HasText(anchor)) return null;
        int? found = UniqueAnchorLine(document, anchor!);
        if (found is not int line) return null;
        return candidates.FirstOrDefault(c => c.Range.Start.Line <= line && line <= c.SelectionRange.Start.Line);
    }

    /// <summary>
    /// True when a full-symbol replacement's two locating signals contradict each other: the anchor uniquely sits inside a
    /// member named like its type (a constructor), yet the code is sized like the whole type, so PickSymbol takes the type.
    /// That is safe only if the code still carries the type's other members; the post-edit check enforces it for such picks.
    /// Anything less certain (no anchor, an ambiguous anchor, an anchor outside the member) is not flagged.
    /// </summary>
    public static bool IsTypeChosenOverAnchoredMember(TextSnapshot document, IReadOnlyList<SymbolNode> candidates, string? anchor = null, string? fullSymbolReplacement = null)
    {
        var type = candidates.Count > 0 ? candidates[0] : null;
        if (type == null || fullSymbolReplacement == null || !IsTypeSymbolKind(type.Kind) || !HasText(anchor)) return false;

        var members = SameNameMembers(type, candidates);
        if (members.Count == 0) return false;

        int? found = UniqueAnchorLine(document, anchor!);
        if (found is not int line) return false;

        var member = members.FirstOrDefault(m => m.Range.Start.Line <= line && line <= m.Range.End.Line);
        return member != null && !IsCloserInSize(fullSymbolReplacement, member, type);
    }

    private static List<SymbolNode> SameNameMembers(SymbolNode type, IReadOnlyList<SymbolNode> candidates) =>
        candidates.Where(c => !IsTypeSymbolKind(c.Kind) && type.Range.Start.Line <= c.Range.Start.Line && c.Range.End.Line <= type.Range.End.Line).ToList();

    private static bool IsCloserInSize(string replacement, SymbolNode member, SymbolNode type)
    {
        int lines = replacement.Split('\n').Count(l => !JsText.IsBlank(l));
        static int Span(SymbolNode s) => s.Range.End.Line - s.Range.Start.Line + 1;
        return Math.Abs(lines - Span(member)) < Math.Abs(lines - Span(type));
    }

    /// <summary>
    /// Looks for the requested symbol in a non-empty symbol tree: picks among same-name candidates, extends body-less
    /// declarations to their statement end and accepts the range only when its braces are sound.
    /// </summary>
    public static SymbolTreeMatch MatchSymbolInTree(TextSnapshot document, IReadOnlyList<SymbolNode> symbols, SymbolLookupRequest request)
    {
        var byName = MatchByName(symbols, request.TargetSymbol);
        var candidates = byName.Kept.Select(m => m.Symbol).ToList();
        var found = PickSymbol(document, candidates, request.Anchor, request.FullSymbolReplacement);
        if (found == null) return new SymbolTreeMatch(SymbolTreeMatchKind.Absent);

        var symbolRange = StatementSymbolKinds.Contains(found.Kind) ? ExtendToStatementEnd(document, found.Range) : found.Range;
        var health = BraceScanner.IsAstRangeHealthy(document, symbolRange, found.Kind);
        if (!health.Healthy)
        {
            return new SymbolTreeMatch(SymbolTreeMatchKind.Unhealthy, new SymbolResolutionResult
            {
                Source = ResolutionSource.None,
                IsDegradedSignatureOnly = false,
                Reason = $"AST found '{found.Name}' but range is unhealthy: {health.Reason}",
            });
        }
        return new SymbolTreeMatch(SymbolTreeMatchKind.Found, new SymbolResolutionResult
        {
            Range = new Range(new Position(symbolRange.Start.Line, 0), symbolRange.End),
            Source = ResolutionSource.Ast,
            IsDegradedSignatureOnly = false,
            Reason = $"Resolved via LSP AST ({health.Reason})",
            SymbolKind = found.Kind,
            DocumentSymbol = found,
            PreserveMembers = IsTypeChosenOverAnchoredMember(document, candidates, request.Anchor, request.FullSymbolReplacement) ? true : null,
            AnchorInOtherSymbol = AnchorInOtherMatch(document, byName, request.Anchor),
        });
    }
}
