using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using static WonderBuild.Hands.Host.Core.Locator.NormalizedTextScanner;

namespace WonderBuild.Hands.Host.Core.Locator;

/// <summary>The outcome of looking for the target in one answer of the language server.</summary>
public enum SymbolTreeMatchKind
{
    Found,
    Unhealthy,
    Ambiguous,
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
    /// to <see cref="WithinType"/>: a kept type keeps its same-name members. An explicit interface implementation ("IFoo.Run"
    /// declared in a class) counts as in IFoo.
    /// </summary>
    public static List<SymbolNode> FindSymbolsByName(IReadOnlyList<SymbolNode> symbols, string rawTargetName) =>
        MatchByName(symbols, rawTargetName).Kept.Select(m => m.Symbol).ToList();

    private sealed record NameMatch(SymbolNode Symbol, SymbolNode? Parent);

    private sealed record NameMatches(List<NameMatch> Kept, List<NameMatch> All);

    /// <summary>FindSymbolsByName's matches: those kept, and every match before the qualifier and the case narrowed them.</summary>
    private static NameMatches MatchByName(IReadOnlyList<SymbolNode> symbols, string rawTargetName)
    {
        string target = BaseIdentifier(rawTargetName);
        var matches = new List<NameMatch>();
        if (target.Length == 0) return new NameMatches(new List<NameMatch>(), new List<NameMatch>());

        void Visit(IReadOnlyList<SymbolNode> nodes, SymbolNode? parent)
        {
            foreach (var sym in nodes)
            {
                if (SameIgnoringCase(BaseIdentifier(sym.Name), target)) matches.Add(new NameMatch(sym, parent));
                if (sym.Children != null && sym.Children.Count > 0) Visit(sym.Children, sym);
            }
        }
        Visit(symbols, null);

        // The type first, then the member's case: "B.run" is B's Run, not another type's run.
        var kept = matches;
        string? qualifier = ParentQualifier(rawTargetName);
        if (!string.IsNullOrEmpty(qualifier) && !SameIgnoringCase(qualifier, target))
        {
            bool Names(NameMatch m, Func<string, string, bool> same) =>
                (m.Parent != null && same(BaseIdentifier(m.Parent.Name), qualifier)) ||
                (ParentQualifier(m.Symbol.Name) is { } own && same(own, qualifier));
            var named = PreferExactCase(matches, Names);
            // "Repo<T>.Find" is the generic Repo's when a file declares both.
            if (GenericQualifier.IsMatch(rawTargetName.Split('(')[0]) && named.Where(m => m.Parent?.Name.Contains('<') == true).ToList() is { Count: > 0 } generic) named = generic;
            if (named.Count > 0)
            {
                var inType = new HashSet<SymbolNode>(named.Select(m => m.Symbol), ReferenceEqualityComparer.Instance);
                kept = matches.Where(m => inType.Contains(m.Symbol) || (m.Parent != null && inType.Contains(m.Parent))).ToList();
            }
        }
        return new NameMatches(PreferExactCase(kept, (m, same) => same(BaseIdentifier(m.Symbol.Name), target)), matches);
    }

    /// <summary>A generic type right before the last dot: "Repo&lt;T&gt;.Find".</summary>
    private static readonly Regex GenericQualifier = new(@">\s*\.[^.<>]*(<[^<>]*>)?\s*\z", RegexOptions.CultureInvariant);

    private static bool SameIgnoringCase(string a, string b) => JsText.ToLower(a) == JsText.ToLower(b);

    /// <summary>The matches in the exact case; only when there is none, those that differ in case (a model's slip).</summary>
    private static List<NameMatch> PreferExactCase(List<NameMatch> matches, Func<NameMatch, Func<string, string, bool>, bool> names)
    {
        var exact = matches.Where(m => names(m, (a, b) => a == b)).ToList();
        return exact.Count > 0 ? exact : matches.Where(m => names(m, SameIgnoringCase)).ToList();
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
        var span = FindNormalizedAnchorRange(document, anchor, 0, document.LineCount - 1);
        if (span == null || (span.MatchCount ?? 1) > 1) return null;
        return span.StartPos.Line;
    }

    private static bool HasText(string? anchor) => anchor != null && !JsText.IsBlank(anchor);

    /// <summary>
    /// The name and the anchor disagree: the plan names one type's member ("SafetyEffect.Apply"), but its anchor occurs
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
    /// The one symbol a change means among those of its name, or null when nothing singles one out (<see cref="FirstOf"/> then
    /// names the first). INVARIANT: never the first or the likeliest of several silently. What decides, in order: the anchor, then the declaration line
    /// of the replacement's own code. A type and the members named like it (constructors) count as one: see
    /// <see cref="WithinType"/>. <paramref name="replacement"/> is the whole-symbol replacement ("" for a delete), null for a
    /// partial edit.
    /// </summary>
    private static SymbolNode? Choose(TextSnapshot document, IReadOnlyList<SymbolNode> candidates, SymbolLookupRequest request)
    {
        string? anchor = request.Anchor, replacement = request.FullSymbolReplacement;
        var heads = HeadsOf(candidates);

        SymbolNode? head = heads.Count == 1 ? heads[0] : null;
        if (head == null)
        {
            var anchored = HoldingAnchor(document, heads, anchor);
            // A partial edit is placed by its anchor: when that is in none of them, the anchor's own search refuses the
            // change, or inserts at the anchor (a new overload put before another member).
            if (anchored.Count == 0 && replacement == null && HasText(anchor)) return heads[0];
            if (anchored.Count == 1) head = anchored[0];
            else if (DeclaredBy(document, anchored.Count > 1 ? SameNameGroup(anchored, candidates) : candidates, replacement) is { } declared)
            {
                head = heads.First(h => ReferenceEquals(h, declared) || IsMemberOf(declared, h));
            }
        }
        if (head == null || !IsTypeSymbolKind(head.Kind) || replacement == null) return head;
        return WithinType(document, head, SameNameMembers(head, candidates), request);
    }

    /// <summary>The candidates that are not a member of a type of the same name (its constructors).</summary>
    private static List<SymbolNode> HeadsOf(IReadOnlyList<SymbolNode> candidates) =>
        candidates.Where(c => !candidates.Any(t => !ReferenceEquals(t, c) && IsTypeSymbolKind(t.Kind) && IsMemberOf(c, t))).ToList();

    /// <summary>
    /// When <see cref="Choose"/> finds nothing that singles one out: the first (topmost) of the symbols still possible, and
    /// where the others are. Arm &amp; Locate selects it and names the others; direct apply refuses.
    /// </summary>
    private static (SymbolNode First, OtherPlaces Others) FirstOf(TextSnapshot document, IReadOnlyList<SymbolNode> candidates, SymbolLookupRequest request)
    {
        List<SymbolNode> Possible(List<SymbolNode> among) =>
            (HoldingAnchor(document, among, request.Anchor) is { Count: > 1 } anchored ? anchored : among).OrderBy(s => s.SelectionRange.Start.Line).ToList();

        var heads = HeadsOf(candidates);
        var possible = Possible(heads);
        if (heads.Count == 1)
        {
            // One type, and its constructors: a delete of the only one could also mean the type.
            possible = Possible(SameNameMembers(heads[0], candidates));
            if (possible.Count == 1) possible.Add(heads[0]);
        }
        // A partial edit goes to its anchor's line, so that line is named; a whole symbol goes to its declaration.
        IEnumerable<int> LinesIn(SymbolNode s) =>
            request.FullSymbolReplacement == null && HasText(request.Anchor)
            && FindNormalizedAnchorRange(document, request.Anchor!, s.Range.Start.Line, s.Range.End.Line) is { } span
                ? AnchorMatchLines(document, request.Anchor!, Math.Min(span.MatchCount ?? 1, OtherPlaces.MaxNamed), s.Range.Start.Line, s.Range.End.Line)
                : new[] { s.SelectionRange.Start.Line };
        return (possible[0], OtherPlaces.Of(possible.Skip(1).SelectMany(LinesIn)));
    }

    private static List<SymbolNode> SameNameGroup(List<SymbolNode> heads, IReadOnlyList<SymbolNode> candidates) =>
        candidates.Where(c => heads.Any(h => ReferenceEquals(h, c) || (IsTypeSymbolKind(h.Kind) && IsMemberOf(c, h)))).ToList();

    /// <summary>
    /// A type, or a member named like it (a constructor in C#, Java, C++), for a whole-symbol change. A delete takes the one
    /// whose declaration the anchor is on. A replacement takes the constructor its code declares, else a constructor only when
    /// the code's size is closer to it than to the type (see <see cref="IsTypeChosenOverAnchoredMember"/> for the
    /// contradictory case); null when that could be several constructors.
    /// </summary>
    private static SymbolNode? WithinType(TextSnapshot document, SymbolNode type, List<SymbolNode> members, SymbolLookupRequest request)
    {
        if (members.Count == 0) return type;
        string replacement = request.FullSymbolReplacement!;
        if (replacement.Length == 0)
        {
            // "Foo.Foo" may mean the constructor: without its declaration line the whole type is not deleted on a guess.
            bool namesMember = ParentQualifier(request.TargetSymbol) is { } own && SameIgnoringCase(own, BaseIdentifier(request.TargetSymbol));
            return PickSymbolDeclaredAtAnchor(document, members.Prepend(type).ToList(), request.Anchor) ?? (namesMember ? null : type);
        }

        var declared = DeclaredBy(document, members, replacement);
        if (declared != null) return declared;
        var anchored = HoldingAnchor(document, members, request.Anchor);
        var nearest = anchored.Count == 1 ? anchored[0] : members.Count == 1 ? members[0] : null;
        if (nearest != null) return IsCloserInSize(replacement, nearest, type) ? nearest : type;
        return members.Any(m => IsCloserInSize(replacement, m, type)) ? null : type;
    }

    /// <summary>
    /// The candidates the anchor is in: every one that holds it line for line, else the innermost one around the only place
    /// a looser match finds in the file.
    /// </summary>
    private static List<SymbolNode> HoldingAnchor(TextSnapshot document, IReadOnlyList<SymbolNode> candidates, string? anchor)
    {
        if (!HasText(anchor)) return new List<SymbolNode>();
        int StartOf(SymbolNode s) => SymbolPreamble.StartIncludingDocComment(line => document.LineAt(line).Text, s.Range.Start.Line);
        var exact = candidates.Where(c => FindNormalizedAnchorRange(document, anchor!, StartOf(c), c.Range.End.Line, exactOnly: true) != null).ToList();
        if (exact.Count > 1 && UniqueAnchorLine(document, anchor!) == null) return exact;

        if (UniqueAnchorLine(document, anchor!) is not int line) return exact;
        var innermost = Smallest(candidates.Where(c => StartOf(c) <= line && line <= c.Range.End.Line), c => c);
        return innermost != null ? new List<SymbolNode> { innermost } : exact;
    }

    /// <summary>The one candidate whose declaration line is the first declaration line of <paramref name="code"/>; null when none or several are.</summary>
    private static SymbolNode? DeclaredBy(TextSnapshot document, IReadOnlyList<SymbolNode> candidates, string? code)
    {
        if (string.IsNullOrEmpty(code)) return null;
        string? declaration = code.Split('\n').Select(DeclarationText).FirstOrDefault(l => l.Length > 0 && !IsPreambleLine(l));
        if (declaration == null) return null;
        var same = candidates.Where(c => DeclarationText(document.LineAt(c.SelectionRange.Start.Line).Text) == declaration).Take(2).ToList();
        return same.Count == 1 ? same[0] : null;
    }

    /// <summary>A line without its whitespace and the opening brace at its end.</summary>
    private static string DeclarationText(string line) => string.Concat(line.Where(c => !char.IsWhiteSpace(c))).TrimEnd('{');

    /// <summary>A comment, attribute, decorator or directive line, which comes before a declaration.</summary>
    private static bool IsPreambleLine(string text) => text[0] is '/' or '*' or '#' or '@' || (text[0] == '[' && text[^1] == ']');

    /// <summary>
    /// For a delete, a type/constructor clash is decided by the anchor's first line: the candidate whose header (attributes
    /// through its name) holds it is the one meant, e.g. 'public class X' picks the type and 'public X()' the constructor.
    /// Null when the anchor is absent, ambiguous, or in no candidate's header.
    /// </summary>
    private static SymbolNode? PickSymbolDeclaredAtAnchor(TextSnapshot document, IReadOnlyList<SymbolNode> candidates, string? anchor)
    {
        if (!HasText(anchor) || UniqueAnchorLine(document, anchor!) is not int line) return null;
        return candidates.FirstOrDefault(c => c.Range.Start.Line <= line && line <= c.SelectionRange.Start.Line);
    }

    /// <summary>
    /// True when a full-symbol replacement's two locating signals contradict each other: the anchor uniquely sits inside a
    /// member named like its type (a constructor), yet the type was chosen for the code's size. That is safe only if the code
    /// still carries the type's other members; the post-edit check enforces it for such picks. Anything less certain (no
    /// anchor, an ambiguous anchor, an anchor outside the member) is not flagged.
    /// </summary>
    private static bool IsTypeChosenOverAnchoredMember(TextSnapshot document, SymbolNode chosen, IReadOnlyList<SymbolNode> candidates, SymbolLookupRequest request)
    {
        if (string.IsNullOrEmpty(request.FullSymbolReplacement) || !IsTypeSymbolKind(chosen.Kind) || !HasText(request.Anchor)) return false;
        var members = SameNameMembers(chosen, candidates);
        return members.Count > 0 && UniqueAnchorLine(document, request.Anchor!) is int line &&
               members.Any(m => m.Range.Start.Line <= line && line <= m.Range.End.Line);
    }

    /// <summary>Direct apply's refusal for a name several symbols have: where they are, so the user can place the change.</summary>
    private static string SeveralMeant(IReadOnlyList<SymbolNode> candidates, NameMatches byName, string target)
    {
        string Place(SymbolNode s)
        {
            var parent = byName.Kept.First(m => ReferenceEquals(m.Symbol, s)).Parent;
            // A namespace would only make the list longer; a type keeps its <T>, which can tell two apart.
            string type = parent != null && parent.Kind is not (SymbolKind.Namespace or SymbolKind.Module or SymbolKind.Package) ? parent.Name + "." : "";
            string name = IsTypeSymbolKind(s.Kind) ? s.Name : SymbolPath.BareSymbolName(s.Name);
            return $"{type}{name} (line {s.SelectionRange.Start.Line + 1})";
        }
        string places = string.Join(", ", candidates.Take(MaxPlacesNamed).Select(Place)) + (candidates.Count > MaxPlacesNamed ? $" and {candidates.Count - MaxPlacesNamed} more" : "");
        return $"'{target}' names {candidates.Count} symbols in this file and nothing tells which one is meant: {places}. " +
               "Copy the change's code, paste it at the right place and Mark Done, or regenerate it.";
    }

    private const int MaxPlacesNamed = 5;

    private static bool IsMemberOf(SymbolNode member, SymbolNode type) =>
        !IsTypeSymbolKind(member.Kind) && type.Range.Start.Line <= member.Range.Start.Line && member.Range.End.Line <= type.Range.End.Line;

    private static List<SymbolNode> SameNameMembers(SymbolNode type, IReadOnlyList<SymbolNode> candidates) =>
        candidates.Where(c => IsMemberOf(c, type)).ToList();

    private static bool IsCloserInSize(string replacement, SymbolNode member, SymbolNode type)
    {
        int lines = replacement.Split('\n').Count(l => !JsText.IsBlank(l));
        static int Span(SymbolNode s) => s.Range.End.Line - s.Range.Start.Line + 1;
        return Math.Abs(lines - Span(member)) < Math.Abs(lines - Span(type));
    }

    /// <summary>
    /// Looks for the requested symbol in a non-empty symbol tree: takes the one the change means among those of its name (or
    /// the first, flagged Ambiguous), extends body-less declarations to their statement end and accepts the range only when its braces are sound.
    /// </summary>
    public static SymbolTreeMatch MatchSymbolInTree(TextSnapshot document, IReadOnlyList<SymbolNode> symbols, SymbolLookupRequest request)
    {
        var byName = MatchByName(symbols, request.TargetSymbol);
        var candidates = byName.Kept.Select(m => m.Symbol).ToList();
        if (candidates.Count == 0) return new SymbolTreeMatch(SymbolTreeMatchKind.Absent);
        var found = candidates.Count == 1 ? candidates[0] : Choose(document, candidates, request);
        OtherPlaces? others = null;
        if (found == null) (found, others) = FirstOf(document, candidates, request);

        var symbolRange = StatementSymbolKinds.Contains(found.Kind) ? ExtendToStatementEnd(document, found.Range) : found.Range;
        var health = BraceScanner.IsAstRangeHealthy(document, symbolRange, found.Kind);
        if (others != null)
        {
            // INVARIANT: without a sound range there is no first place to select, and no weaker search tells them apart.
            return new SymbolTreeMatch(SymbolTreeMatchKind.Ambiguous, new SymbolResolutionResult
            {
                Range = health.Healthy ? new Range(new Position(symbolRange.Start.Line, 0), symbolRange.End) : null,
                Source = health.Healthy ? ResolutionSource.Ast : ResolutionSource.None,
                IsDegradedSignatureOnly = false,
                Reason = SeveralMeant(candidates, byName, request.TargetSymbol),
                Ambiguous = true,
                OtherPlaces = others,
                SymbolKind = found.Kind,
                DocumentSymbol = found,
            });
        }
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
            PreserveMembers = IsTypeChosenOverAnchoredMember(document, found, candidates, request) ? true : null,
            AnchorInOtherSymbol = AnchorInOtherMatch(document, byName, request.Anchor),
        });
    }
}
