using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using WonderBuild.Hands.Host.Editor;

namespace WonderBuild.Hands.Host.Symbols;

/// <summary>
/// Symbol-path text, matched as the Brain matches it (ArchSymbolUtilities.StripSignatureParameters) and as VS Code
/// Hands does (core/symbolPath.ts): generic argument lists are dropped wherever they are, dots inside parameter or
/// argument lists never split a path, and a dotted namespace name stands for that many segments. Case-sensitive, as C#.
/// </summary>
public static class SymbolPathText
{
    // Module (1), Namespace (2), Package (3) in 0-based VS Code SymbolKind numbering.
    private static readonly int[] ContainerKinds = { 1, SymbolKinds.Namespace, 3 };

    /// <summary>
    /// Removes every balanced &lt;…&gt; list ("Repo&lt;T&gt;.Find" -> "Repo.Find"); an unbalanced &lt; (an operator name
    /// such as "operator &lt;") cuts the name there.
    /// </summary>
    public static string RemoveGenericArguments(string name)
    {
        int first = name.IndexOf('<');
        if (first < 0) return name;
        var kept = new StringBuilder(name.Length);
        int depth = 0;
        foreach (char c in name)
        {
            if (c == '<') { depth++; continue; }
            if (c == '>' && depth > 0) { depth--; continue; }
            if (depth == 0) kept.Append(c);
        }
        return depth > 0 ? name.Substring(0, first).TrimEnd() : kept.ToString().TrimEnd();
    }

    /// <summary>Splits a dotted path at the dots outside parameter, generic-argument and attribute lists.</summary>
    public static IReadOnlyList<string> Split(string symbolPath)
    {
        var parts = new List<string>();
        int depth = 0, start = 0;
        for (int i = 0; i < symbolPath.Length; i++)
        {
            char c = symbolPath[i];
            if (c is '(' or '<' or '[') depth++;
            else if (c is ')' or '>' or ']' && depth > 0) depth--;
            else if (c == '.' && depth == 0)
            {
                parts.Add(symbolPath.Substring(start, i - start));
                start = i + 1;
            }
        }
        parts.Add(symbolPath.Substring(start));
        return parts;
    }

    /// <summary>A name without its parameter list, generic arguments or type suffix ("Run(int x)" -> "Run").</summary>
    public static string BareName(string name)
    {
        string head = name;
        int paren = head.IndexOf('(');
        if (paren >= 0) head = head.Substring(0, paren);
        int colon = head.IndexOf(" : ", StringComparison.Ordinal);
        if (colon >= 0) head = head.Substring(0, colon);
        return RemoveGenericArguments(head).Trim();
    }

    /// <summary>The bare segments of a dotted path ("Ns.Repo&lt;T&gt;.Find(System.String)" -> Ns, Repo, Find).</summary>
    public static string[] Segments(string symbolPath) =>
        Split(symbolPath).Select(BareName).Where(s => s.Length > 0).ToArray();

    private static readonly Regex GenericArgumentList = new(@"<[^<>]*>", RegexOptions.Compiled);
    private static readonly Regex IdentifierPattern = new(@"[A-Za-z_][A-Za-z0-9_]*", RegexOptions.Compiled);

    /// <summary>
    /// The identifiers of a symbol path, outermost first: "App.Core.Repo&lt;T&gt;.Get(int) : T" gives App, Core, Repo, Get.
    /// Hosts use it to match a declaration's container chain.
    /// </summary>
    public static IReadOnlyList<string> Identifiers(string symbolPath)
    {
        string head = string.IsNullOrWhiteSpace(symbolPath) ? string.Empty : string.Join(".", Segments(symbolPath));
        string previous;
        do
        {
            previous = head;
            head = GenericArgumentList.Replace(head, string.Empty);
        }
        while (head != previous);

        var identifiers = new List<string>();
        foreach (string part in head.Split('.'))
        {
            var last = IdentifierPattern.Matches(part).Cast<Match>().LastOrDefault();
            if (last != null) identifiers.Add(last.Value);
        }
        return identifiers;
    }

    /// <summary>The identifier a symbol query names: "Type.Member(int)" gives Member; "List&lt;T&gt;" gives List.</summary>
    public static string BaseIdentifier(string raw)
    {
        string cleaned = (raw ?? "").Split('\n')[0].Trim();
        int paren = cleaned.IndexOf('(');
        cleaned = paren >= 0 ? cleaned.Substring(0, paren) : cleaned.Split(',')[0];
        cleaned = Regex.Replace(cleaned, "<.*$", "").Trim();
        var last = IdentifierPattern.Matches(cleaned).Cast<Match>().LastOrDefault();
        return last?.Value ?? "";
    }

    /// <summary>
    /// The symbol at a dotted path ("RunChannels.BroadcastMapGenerated"): namespaces are looked through, a dotted
    /// namespace name covers as many segments, and each segment matches a name without parameters or generic
    /// arguments. Otherwise the only symbol named like the last segment; null when there is none or several.
    /// </summary>
    public static DocumentSymbol? Find(IReadOnlyList<DocumentSymbol>? symbols, string symbolPath)
    {
        if (symbols == null || symbols.Count == 0) return null;
        var segments = Segments(symbolPath);
        if (segments.Length == 0) return null;

        bool MatchesAt(string[] name, int depth) =>
            name.Length > 0 && depth + name.Length <= segments.Length &&
            name.Select((s, i) => string.Equals(s, segments[depth + i], StringComparison.Ordinal)).All(x => x);

        DocumentSymbol? Walk(IReadOnlyList<DocumentSymbol> list, int depth)
        {
            foreach (var sym in list)
            {
                var name = Segments(sym.Name);
                if (MatchesAt(name, depth))
                {
                    int next = depth + name.Length;
                    if (next == segments.Length) return sym;
                    if (Walk(sym.Children, next) is { } deeper) return deeper;
                }
                if (Array.IndexOf(ContainerKinds, sym.Kind) >= 0 && Walk(sym.Children, depth) is { } inside) return inside;
            }
            return null;
        }

        if (Walk(symbols, 0) is { } exact) return exact;

        string last = segments[segments.Length - 1];
        var named = new List<DocumentSymbol>();
        void Collect(IReadOnlyList<DocumentSymbol> list)
        {
            foreach (var sym in list)
            {
                if (string.Equals(BareName(sym.Name), last, StringComparison.Ordinal)) named.Add(sym);
                Collect(sym.Children);
            }
        }
        Collect(symbols);
        return named.Count == 1 ? named[0] : null;
    }
}
