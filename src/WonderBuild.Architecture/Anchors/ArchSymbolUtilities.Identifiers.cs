using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using WonderBuild.Core.Ipc;

namespace WonderBuild.Architecture.Anchors;

public static partial class ArchSymbolUtilities
{
    /// <summary>
    /// Extracts candidate referenced type/symbol identifiers from a file outline (parameters, return types, base types,
    /// constructor dependencies, and explicit <c>reference</c> outline nodes).
    /// </summary>
    public static HashSet<string> ExtractReferencedIdentifiers(FileSymbolOutline outline)
    {
        ArgumentNullException.ThrowIfNull(outline);
        var tokens = new HashSet<string>(StringComparer.Ordinal);
        CollectIdentifiers(outline.Symbols, tokens);
        return tokens;
    }

    private static void CollectIdentifiers(IReadOnlyList<OutlineSymbol>? symbols, HashSet<string> tokens)
    {
        if (symbols == null || symbols.Count == 0) return;

        foreach (var sym in symbols)
        {
            if (string.Equals(sym.Kind, "reference", StringComparison.OrdinalIgnoreCase))
            {
                // A file reference ("ref scripts: SessionBarView.tscn") names a file, not a type: its name read as a type
                // would match a same-named type anywhere (the WPF view a Godot scene is named after).
                // ExtractReferencedFileNames gives it, and the file reference graph resolves it within the project.
                if (ReferencedFileName(sym.Name) == null) ExtractReferenceSymbolTokens(sym.Name, tokens);
            }
            else
            {
                // For declarations, only scan signature/type portions (after '(' or ':' or '<'), plus constructor params
                string name = sym.Name;
                if (string.Equals(sym.Kind, "constructor", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(sym.Kind, "property", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(sym.Kind, "field", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(sym.Kind, "event", StringComparison.OrdinalIgnoreCase))
                {
                    TokenizeIdentifiers(name, tokens);
                }
                else
                {
                    int sigStart = IndexOfAny(name, '(', ':', '<');
                    if (sigStart >= 0)
                    {
                        TokenizeIdentifiers(name.AsSpan(sigStart), tokens);
                    }
                }

                if (!string.IsNullOrWhiteSpace(sym.Signature))
                {
                    TokenizeIdentifiers(sym.Signature.AsSpan(), tokens);
                }
            }

            if (sym.Children is { Count: > 0 })
            {
                CollectIdentifiers(sym.Children, tokens);
            }
        }
    }

    /// <summary>
    /// The file names <paramref name="outline"/>'s reference hints name ("ref scripts: SessionBarViewNode.cs" →
    /// "SessionBarViewNode.cs"): markup that loads a scene, script or resource by its path. Base names only.
    /// </summary>
    public static HashSet<string> ExtractReferencedFileNames(FileSymbolOutline outline)
    {
        ArgumentNullException.ThrowIfNull(outline);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        CollectFileNames(outline.Symbols, names);
        return names;

        static void CollectFileNames(IReadOnlyList<OutlineSymbol>? symbols, HashSet<string> names)
        {
            if (symbols == null) return;
            foreach (var sym in symbols)
            {
                if (string.Equals(sym.Kind, "reference", StringComparison.OrdinalIgnoreCase) && ReferencedFileName(sym.Name) is { } name) names.Add(name);
                CollectFileNames(sym.Children, names);
            }
        }
    }

    /// <summary>
    /// The file a reference hint names: its text after the label ("ref scripts: X.tscn") or after "ref " when it has none,
    /// when that is one file name with an extension ("X.tscn", "Theme.xaml"); null for a type or member hint, which never
    /// holds a dot.
    /// </summary>
    internal static string? ReferencedFileName(string hint)
    {
        if (string.IsNullOrWhiteSpace(hint)) return null;
        int colon = hint.IndexOf(':');
        string payload = (colon >= 0 ? hint[(colon + 1)..]
            : hint.StartsWith("ref ", StringComparison.Ordinal) ? hint[4..]
            : hint).Trim();
        int dot = payload.LastIndexOf('.');
        if (dot <= 0 || dot == payload.Length - 1 || payload.Length - dot - 1 > 10) return null;
        foreach (char c in payload)
        {
            if (char.IsWhiteSpace(c) || c is '/' or '\\' or ':') return null;
        }
        for (int i = dot + 1; i < payload.Length; i++)
        {
            if (!char.IsLetterOrDigit(payload[i])) return null;
        }
        return payload;
    }

    private static void ExtractReferenceSymbolTokens(string text, HashSet<string> tokens)
    {
        int colon = text.IndexOf(':');
        ReadOnlySpan<char> slice = colon >= 0 ? text.AsSpan(colon + 1) : text.AsSpan();
        TokenizeIdentifiers(slice, tokens);
    }

    public static void TokenizeIdentifiers(ReadOnlySpan<char> text, HashSet<string> tokens)
    {
        int start = -1;
        for (int i = 0; i <= text.Length; i++)
        {
            bool isIdentChar = i < text.Length && (char.IsLetterOrDigit(text[i]) || text[i] == '_');
            if (isIdentChar)
            {
                if (start < 0) start = i;
            }
            else if (start >= 0)
            {
                int len = i - start;
                if (len >= 2 && !char.IsDigit(text[start]))
                {
                    string token = text.Slice(start, len).ToString();
                    if (!IgnoredReferenceTokens.Contains(token))
                    {
                        tokens.Add(token);
                    }
                }
                start = -1;
            }
        }
    }

    private static int IndexOfAny(string text, char a, char b, char c)
    {
        int best = -1;
        for (int i = 0; i < text.Length; i++)
        {
            char ch = text[i];
            if (ch == a || ch == b || ch == c)
            {
                best = i;
                break;
            }
        }
        return best;
    }

    public static string CreateSlugId(string prefix, string key)
    {
        var sb = new StringBuilder(prefix.Length + key.Length + 1);
        sb.Append(prefix).Append(':');
        foreach (char c in key.Trim().Replace('\\', '/').Trim('/'))
        {
            sb.Append(char.IsLetterOrDigit(c) || c is '/' or '-' or '_' or '.' ? char.ToLowerInvariant(c) : '_');
        }
        return sb.ToString();
    }
}
