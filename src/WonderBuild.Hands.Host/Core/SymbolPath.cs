using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace WonderBuild.Hands.Host.Core;

/// <summary>The part of a document symbol the path walk reads.</summary>
public interface IPathSymbol<T> where T : IPathSymbol<T>
{
    string Name { get; }
    SymbolKind Kind { get; }
    IReadOnlyList<T>? Children { get; }
}

/// <summary>
/// Symbol-path text (core/symbolPath.ts), matched the way the Brain matches it (ArchSymbolUtilities.StripSignatureParameters):
/// generic argument lists are dropped wherever they are, dots inside parameter or argument lists never split a path, and
/// a dotted namespace name ("WonderBuild.Core") stands for that many path segments. Names stay case-sensitive, as in C#.
/// </summary>
public static class SymbolPath
{
    /// <summary>
    /// Removes every balanced &lt;…&gt; argument list ("Repo&lt;T&gt;.Find" -> "Repo.Find", "Map&lt;string, List&lt;int&gt;&gt;" -> "Map").
    /// An unbalanced '&lt;' (an operator name such as "operator &lt;") cuts the name there.
    /// </summary>
    public static string RemoveGenericArguments(string name)
    {
        int first = name.IndexOf('<');
        if (first < 0) return name;
        int depth = 0;
        var kept = new StringBuilder(name.Length);
        foreach (char c in name)
        {
            if (c == '<')
            {
                depth++;
                continue;
            }
            if (c == '>' && depth > 0)
            {
                depth--;
                continue;
            }
            if (depth == 0) kept.Append(c);
        }
        return JsText.TrimEnd(depth > 0 ? name.Substring(0, first) : kept.ToString());
    }

    /// <summary>Splits a dotted path at the dots outside parameter, generic-argument and attribute lists.</summary>
    public static List<string> SplitSymbolPath(string symbolPath)
    {
        var parts = new List<string>();
        int depth = 0;
        int start = 0;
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

    /// <summary>A name without its parameter list, generic arguments or type suffix ("Run(int x)" -> "Run", "Size : int" -> "Size").</summary>
    public static string BareSymbolName(string name)
    {
        string head = name;
        int paren = head.IndexOf('(');
        if (paren >= 0) head = head.Substring(0, paren);
        int colon = head.IndexOf(" : ", StringComparison.Ordinal);
        if (colon >= 0) head = head.Substring(0, colon);
        return JsText.Trim(RemoveGenericArguments(head));
    }

    /// <summary>The bare segments of a dotted path ("Ns.Repo&lt;T&gt;.Find(System.String)" -> ["Ns", "Repo", "Find"]).</summary>
    public static List<string> SymbolPathSegments(string symbolPath) =>
        SplitSymbolPath(symbolPath).Select(BareSymbolName).Where(s => s.Length > 0).ToList();

    /// <summary>A dotted path without parameters, generic arguments or type suffixes ("Repo&lt;T&gt;.Find(int)" -> "Repo.Find").</summary>
    public static string NormalizeSymbolPath(string symbolPath) => string.Join(".", SymbolPathSegments(symbolPath));

    private static bool IsContainer(SymbolKind kind) => kind is SymbolKind.Module or SymbolKind.Namespace or SymbolKind.Package;

    /// <summary>
    /// The symbol at a dotted path ("RunChannels.BroadcastMapGenerated"): namespaces are looked through, a dotted namespace
    /// name covers as many segments, and each segment matches a name without its parameters or generic arguments.
    /// Otherwise the only symbol named like the last segment; null when there is none or several.
    /// </summary>
    public static T? FindSymbolAtPath<T>(IReadOnlyList<T>? symbols, string symbolPath) where T : class, IPathSymbol<T>
    {
        var segments = SymbolPathSegments(symbolPath);
        if (symbols == null || symbols.Count == 0 || segments.Count == 0) return null;

        bool MatchesAt(List<string> nameSegments, int depth)
        {
            if (nameSegments.Count == 0 || depth + nameSegments.Count > segments.Count) return false;
            for (int i = 0; i < nameSegments.Count; i++)
            {
                if (nameSegments[i] != segments[depth + i]) return false;
            }
            return true;
        }

        T? Walk(IReadOnlyList<T> list, int depth)
        {
            foreach (var sym in list)
            {
                var nameSegments = SymbolPathSegments(sym.Name);
                if (MatchesAt(nameSegments, depth))
                {
                    int next = depth + nameSegments.Count;
                    if (next == segments.Count) return sym;
                    var deeper = Walk(sym.Children ?? Array.Empty<T>(), next);
                    if (deeper != null) return deeper;
                }
                if (IsContainer(sym.Kind))
                {
                    var inside = Walk(sym.Children ?? Array.Empty<T>(), depth);
                    if (inside != null) return inside;
                }
            }
            return null;
        }

        var exact = Walk(symbols, 0);
        if (exact != null) return exact;

        string last = segments[segments.Count - 1];
        var named = new List<T>();
        void Collect(IReadOnlyList<T> list)
        {
            foreach (var sym in list)
            {
                if (BareSymbolName(sym.Name) == last) named.Add(sym);
                Collect(sym.Children ?? Array.Empty<T>());
            }
        }
        Collect(symbols);
        return named.Count == 1 ? named[0] : null;
    }
}
