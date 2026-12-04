using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using WonderBuild.Core.Ipc;

using WonderBuild.Architecture.Staleness;
namespace WonderBuild.Architecture.Anchors;

/// <summary>
/// Shared, language-agnostic symbol resolution, path normalization, signature hashing, and reference tokenization
/// utilities used across Level 0 construction, staleness evaluation, and Reflexion divergence checks.
/// </summary>
public static partial class ArchSymbolUtilities
{
    /// <summary>
    /// Wraps a path test so each distinct path (ordinal, case-insensitive) is evaluated once. Not thread-safe: use it
    /// within one pass.
    /// </summary>
    internal static Func<string, bool> MemoizePerPath(Func<string, bool> test)
    {
        ArgumentNullException.ThrowIfNull(test);
        var results = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        return path =>
        {
            if (path == null) return test(path!);
            if (!results.TryGetValue(path, out bool hit))
            {
                hit = test(path);
                results[path] = hit;
            }
            return hit;
        };
    }

    private static readonly HashSet<string> ContainerKinds = new(StringComparer.OrdinalIgnoreCase)
    {
        "namespace", "module", "package"
    };

    private static readonly HashSet<string> TypeKinds = new(StringComparer.OrdinalIgnoreCase)
    {
        "class", "struct", "interface", "enum", "record", "type", "trait", "protocol"
    };

    // The callable kinds Hands outlines (its CALLABLE_KINDS): a constructor is code too.
    private static readonly HashSet<string> MethodKinds = new(StringComparer.OrdinalIgnoreCase)
    {
        "method", "function", "constructor", "operator"
    };

    private static readonly HashSet<string> IgnoredReferenceTokens = new(StringComparer.OrdinalIgnoreCase)
    {
        "void", "bool", "boolean", "byte", "sbyte", "short", "ushort", "int", "uint", "long", "ulong",
        "float", "double", "decimal", "char", "string", "object", "dynamic", "var", "number", "any",
        "unknown", "never", "null", "undefined", "true", "false", "async", "await", "public", "private",
        "protected", "internal", "static", "readonly", "sealed", "abstract", "virtual", "override",
        "partial", "class", "struct", "interface", "enum", "record", "ref", "out", "in", "params",
        "Task", "ValueTask", "Action", "Func", "List", "IList", "IReadOnlyList", "IEnumerable",
        "Dictionary", "IDictionary", "IReadOnlyDictionary", "HashSet", "ISet", "Array", "Span",
        "ReadOnlySpan", "Memory", "ReadOnlyMemory", "CancellationToken", "DateTime", "DateTimeOffset",
        "TimeSpan", "Guid", "Exception", "IDisposable", "IAsyncDisposable", "StringBuilder",
        "Promise", "Record", "Partial", "Required", "Readonly", "Pick", "Omit", "Map", "Set",
        "Program", "Startup", "Main", "T", "TKey", "TValue", "TResult", "TItem", "TEventArgs", "get", "set", "init"
    };

    public static string NormalizeRelativePath(string path, IReadOnlyList<string>? normalizedRoots = null)
    {
        if (string.IsNullOrWhiteSpace(path)) return string.Empty;
        string display = normalizedRoots is { Count: > 0 }
            ? WorkspaceSymbolFormatter.ToDisplayPath(path, normalizedRoots)
            : path.Replace('\\', '/');
        display = display.Trim().Replace('\\', '/');
        if (display.StartsWith("./", StringComparison.Ordinal))
        {
            display = display[2..];
        }
        return display.TrimStart('/');
    }

    public static bool IsContainerKind(string? kind) =>
        !string.IsNullOrWhiteSpace(kind) && ContainerKinds.Contains(kind);

    public static bool IsTypeKind(string? kind) =>
        !string.IsNullOrWhiteSpace(kind) && TypeKinds.Contains(kind);

    public static bool IsMethodKind(string? kind) =>
        !string.IsNullOrWhiteSpace(kind) && MethodKinds.Contains(kind);

    public static string StripSignatureParameters(string symbolName)
    {
        if (string.IsNullOrWhiteSpace(symbolName)) return string.Empty;
        string trimmed = symbolName.Trim();

        // Strip return type / base type suffixes (e.g., "Foo : IBar" or "Method(int x): string")
        int parenIdx = trimmed.IndexOf('(');
        if (parenIdx >= 0)
        {
            trimmed = trimmed[..parenIdx].TrimEnd();
        }

        int colonIdx = trimmed.IndexOf(':');
        if (colonIdx >= 0)
        {
            trimmed = trimmed[..colonIdx].TrimEnd();
        }

        // Strip generic argument lists wherever they are, keeping the rest of the path
        // ("Repository<T>" -> "Repository", "Repo<T>.Find" -> "Repo.Find", "Map<string, List<int>>" -> "Map").
        trimmed = RemoveGenericArguments(trimmed);

        // Strip leading modifier words if an outline includes them (e.g., "record Foo" or "event Changed")
        int lastSpace = trimmed.LastIndexOf(' ');
        if (lastSpace >= 0 && lastSpace < trimmed.Length - 1)
        {
            trimmed = trimmed[(lastSpace + 1)..];
        }

        return trimmed.Trim();
    }

    /// <summary>
    /// Removes every balanced <c>&lt;…&gt;</c> argument list. An unbalanced <c>&lt;</c> (an operator name such as
    /// "operator &lt;") cuts the name there, as before.
    /// </summary>
    private static string RemoveGenericArguments(string name)
    {
        int first = name.IndexOf('<');
        if (first < 0) return name;

        var kept = new System.Text.StringBuilder(name.Length);
        int depth = 0;
        foreach (char c in name)
        {
            if (c == '<') { depth++; continue; }
            if (c == '>' && depth > 0) { depth--; continue; }
            if (depth == 0) kept.Append(c);
        }

        return depth > 0 ? name[..first].TrimEnd() : kept.ToString().TrimEnd();
    }

    /// <summary>
    /// Enumerates all top-level type symbols in a file outline, looking through namespace/module/package containers.
    /// </summary>
    public static IEnumerable<OutlineSymbol> EnumerateTopLevelTypes(IReadOnlyList<OutlineSymbol>? symbols)
    {
        if (symbols == null || symbols.Count == 0) yield break;

        foreach (var sym in symbols)
        {
            if (IsContainerKind(sym.Kind))
            {
                if (sym.Children is { Count: > 0 })
                {
                    foreach (var nested in EnumerateTopLevelTypes(sym.Children))
                    {
                        yield return nested;
                    }
                }
            }
            else if (IsTypeKind(sym.Kind))
            {
                yield return sym;
            }
        }
    }

    /// <summary>
    /// True for interfaces, enums, records, type aliases, or methodless DTO classes/structs.
    /// Used by Level 0 SharedFoundation <c>contractSymbolRatio</c> and L1-Lite filtering.
    /// </summary>
    public static bool IsContractOrDtoType(OutlineSymbol symbol)
    {
        ArgumentNullException.ThrowIfNull(symbol);
        string kind = symbol.Kind.Trim().ToLowerInvariant();
        if (kind is "interface" or "enum" or "record" or "type" or "protocol" or "trait")
        {
            return true;
        }

        if (symbol.Name.StartsWith("record ", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (kind is "class" or "struct")
        {
            return !HasExecutableMembers(symbol);
        }

        return false;
    }

    /// <summary>
    /// True for a stateful class (has methods/functions, not a record/DTO) or a service interface (not a pure data DTO).
    /// Used by L1-Lite Reflexion Divergence to avoid false positives on shared enums, records, and DTOs.
    /// </summary>
    public static bool IsStatefulOrServiceType(OutlineSymbol symbol)
    {
        ArgumentNullException.ThrowIfNull(symbol);
        string kind = symbol.Kind.Trim().ToLowerInvariant();
        if (kind is "enum" or "record" or "type") return false;
        if (symbol.Name.StartsWith("record ", StringComparison.OrdinalIgnoreCase)) return false;

        if (kind is "class" or "struct")
        {
            return HasExecutableMembers(symbol);
        }

        if (kind is "interface" or "trait" or "protocol")
        {
            if (symbol.Children is not { Count: > 0 }) return true;
            return HasExecutableMembers(symbol);
        }

        return false;
    }

    public static bool HasExecutableMembers(OutlineSymbol symbol)
    {
        if (symbol.Children is not { Count: > 0 }) return false;
        foreach (var child in symbol.Children)
        {
            if (IsMethodKind(child.Kind)) return true;
        }
        return false;
    }

    /// <summary>
    /// Version of the anchor identity and hash rules (<see cref="ResolveAnchorSymbols"/>,
    /// <see cref="ComputeAnchorSignatureHash"/>, <see cref="ComputeAnchorBodyHash"/>). Version 2: an exact overload match
    /// wins, a bare path over several overloads denotes the overload group, and the hashed signature is read from the file
    /// text rather than from the host's <see cref="OutlineSymbol.Signature"/>. Version 3: the header read from the text
    /// (<see cref="ExtractDeclarationHeader"/>) ends at a trailing <c>:</c> only for indentation-language declarations,
    /// treats <c>'</c> lifetimes as code, and strips attributes and annotations only at the start of a line outside
    /// parameter lists. Anchors stamped with an older version are re-baselined silently by
    /// <see cref="ArchStalenessEvaluator"/>.
    /// </summary>
    public const int CurrentHashVersion = 3;

    /// <summary>Most lines a declaration header may span before it is cut (attributes and comments included).</summary>
    private const int MaxHeaderLines = 40;

    /// <summary>
    /// Resolves a dot-delimited <paramref name="symbolPath"/> (e.g. <c>OrderService.ValidateAsync</c>) to the outline
    /// symbols it denotes, in declaration order, transparently traversing namespace/module containers. This is the single
    /// anchor identity rule, used by every consumer:
    /// <list type="bullet">
    /// <item>A last segment with a parameter list (<c>Run(int)</c>) that matches a symbol exactly resolves to that
    /// symbol, even when an overload with the same bare name is declared earlier.</item>
    /// <item>Otherwise the parameter-stripped name is matched: one match is that symbol; several matches are the
    /// <b>overload group</b>, which consumers treat as one unit (hashes combine all members in declaration order). A
    /// path with parameters that no longer matches exactly therefore resolves to its group, so signature edits read as
    /// Drifted rather than Broken.</item>
    /// </list>
    /// Returns an empty list when nothing matches.
    /// </summary>
    public static IReadOnlyList<OutlineSymbol> ResolveAnchorSymbols(FileSymbolOutline outline, string symbolPath)
    {
        ArgumentNullException.ThrowIfNull(outline);
        if (string.IsNullOrWhiteSpace(symbolPath)) return Array.Empty<OutlineSymbol>();

        var segments = SplitSymbolPath(symbolPath);
        if (segments.Length == 0) return Array.Empty<OutlineSymbol>();

        var results = new List<OutlineSymbol>();
        if (segments[^1].Contains('('))
        {
            CollectMatches(outline.Symbols, segments, 0, exactLast: true, results);
            if (results.Count > 0) return results;
        }

        CollectMatches(outline.Symbols, segments, 0, exactLast: false, results);
        return results;
    }

    /// <summary>
    /// First symbol of <see cref="ResolveAnchorSymbols"/> (the exact match, or the first member of an overload group),
    /// or null when the path does not resolve.
    /// </summary>
    public static OutlineSymbol? FindSymbol(FileSymbolOutline outline, string symbolPath)
    {
        var matches = ResolveAnchorSymbols(outline, symbolPath);
        return matches.Count > 0 ? matches[0] : null;
    }

    private static void CollectMatches(
        IReadOnlyList<OutlineSymbol>? symbols, string[] segments, int depth, bool exactLast, List<OutlineSymbol> results)
    {
        if (symbols == null || symbols.Count == 0 || depth >= segments.Length) return;

        bool isLast = depth == segments.Length - 1;
        string segment = segments[depth];
        string target = StripSignatureParameters(segment);
        int before = results.Count;

        foreach (var sym in symbols)
        {
            if (IsContainerKind(sym.Kind))
            {
                // Transparently look inside namespace/module containers
                CollectMatches(sym.Children, segments, depth, exactLast, results);
            }

            bool matches = isLast && exactLast
                ? IsExactNameMatch(sym.Name, segment)
                : string.Equals(StripSignatureParameters(sym.Name), target, StringComparison.OrdinalIgnoreCase) ||
                  IsExactNameMatch(sym.Name, segment);
            if (!matches) continue;

            if (isLast)
            {
                if (!results.Contains(sym)) results.Add(sym);
            }
            else
            {
                CollectMatches(sym.Children, segments, depth + 1, exactLast, results);
            }
        }

        // Single-segment fallback: search nested members when caller omitted the enclosing type name
        if (segments.Length == 1 && results.Count == before)
        {
            foreach (var sym in symbols)
            {
                if (IsContainerKind(sym.Kind)) continue;
                CollectMatches(sym.Children, segments, 0, exactLast, results);
            }
        }
    }

    /// <summary>
    /// Exact identity: name plus parameter list, ignoring whitespace, case and any trailing return or base type
    /// (<c>Run(int) : void</c> equals <c>Run(int)</c>).
    /// </summary>
    private static bool IsExactNameMatch(string symbolName, string segment) =>
        string.Equals(CanonicalSymbolName(symbolName), CanonicalSymbolName(segment), StringComparison.OrdinalIgnoreCase);

    private static string CanonicalSymbolName(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return string.Empty;
        var sb = new StringBuilder(name.Length);
        int depth = 0;
        bool sawParams = false;
        foreach (char c in name.Trim())
        {
            if (sawParams && depth == 0) break; // drop anything after the parameter list (": void")
            if (c == '(') { depth++; sawParams = true; }
            else if (c == ')') depth--;
            if (!char.IsWhiteSpace(c)) sb.Append(c);
        }
        return sb.ToString();
    }

    /// <summary>Splits a symbol path on dots outside parameter and type-argument lists (<c>A.Run(System.String)</c>).</summary>
    private static string[] SplitSymbolPath(string symbolPath)
    {
        var parts = new List<string>();
        var current = new StringBuilder();
        int depth = 0;
        foreach (char c in symbolPath)
        {
            if (c is '(' or '<' or '[') depth++;
            else if (c is ')' or '>' or ']') depth = Math.Max(0, depth - 1);

            if (c == '.' && depth == 0)
            {
                AddPart(parts, current);
                continue;
            }
            current.Append(c);
        }
        AddPart(parts, current);
        return parts.ToArray();

        static void AddPart(List<string> parts, StringBuilder current)
        {
            string part = current.ToString().Trim();
            if (part.Length > 0) parts.Add(part);
            current.Clear();
        }
    }
}
