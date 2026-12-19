using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Serialization;
using WonderBuild.Core.Attributes;

namespace WonderBuild.Core.Ipc;

public enum AstDetailLevel
{
    LeanPlus,
    Extended,
    /// <summary>Phase 0 discovery format: members packed onto wrapped lines without kind prefixes.</summary>
    Discovery
}

/// <summary>
/// Renders symbol outlines as a line-free, relative-path, token-dense text block.
/// Line ranges are intentionally omitted to maintain compact, clean representations.
/// </summary>
public static class WorkspaceSymbolFormatter
{
    private const string EnumKind = "enum";
    private const string EnumMemberKind = "enummember";
    private const string MethodKind = "method";
    private const string FunctionKind = "function";
    private const string PropertyKind = "property";
    private const string ConstructorKind = "constructor";
    private const string EventKind = "event";

    public static string FormatOutlines(
        IEnumerable<FileSymbolOutline> outlines,
        string header,
        string? workspaceRoot = null,
        IReadOnlyList<string>? workspaceRoots = null,
        AstDetailLevel level = AstDetailLevel.LeanPlus)
    {
        return FormatOutlines(outlines, header, workspaceRoot, workspaceRoots, _ => level);
    }

    /// <summary>
    /// The outlines, then the files known by path alone (<paramref name="listedFiles"/>) grouped by folder, and the
    /// <paramref name="collapsedFolders"/> as one line each (<see cref="AppendListedFiles"/>).
    /// </summary>
    public static string FormatOutlines(
        IEnumerable<FileSymbolOutline> outlines,
        string header,
        string? workspaceRoot,
        IReadOnlyList<string>? workspaceRoots,
        AstDetailLevel level,
        IReadOnlyCollection<string>? listedFiles,
        IReadOnlyList<CollapsedFolderSummary>? collapsedFolders)
    {
        return FormatOutlines(outlines, header, workspaceRoot, workspaceRoots, _ => level, listedFiles, collapsedFolders);
    }

    public static string FormatOutlines(
        IEnumerable<FileSymbolOutline> outlines,
        string header,
        string? workspaceRoot,
        IReadOnlyList<string>? workspaceRoots,
        Func<FileSymbolOutline, AstDetailLevel> levelSelector,
        IReadOnlyCollection<string>? listedFiles = null,
        IReadOnlyList<CollapsedFolderSummary>? collapsedFolders = null)
    {
        ArgumentNullException.ThrowIfNull(outlines);
        ArgumentNullException.ThrowIfNull(header);
        ArgumentNullException.ThrowIfNull(levelSelector);

        var sorted = outlines.OrderBy(o => o.FilePath, StringComparer.OrdinalIgnoreCase).ToList();
        bool hasListing = listedFiles is { Count: > 0 } || collapsedFolders is { Count: > 0 };
        if (sorted.Count == 0 && !hasListing) return string.Empty;

        // An empty header renders the file entries alone, without the header, legend and closing rule: what one
        // file adds to an outline, which is how the hard-limit pruning measures each file.
        bool framed = !string.IsNullOrWhiteSpace(header);
        var normalizedRoots = NormalizeRoots(workspaceRoot, workspaceRoots);
        var sb = new StringBuilder();
        if (framed)
        {
            sb.AppendLine(header);
            sb.AppendLine(OutlineLegend);
        }

        foreach (var file in sorted)
        {
            sb.Append('[').Append(ToDisplayPath(file.FilePath, normalizedRoots)).Append(']');
            if (file.IsGenerated)
            {
                // One line however large the file is: where its types live is all the planner needs, never their members.
                sb.Append(GeneratedFileTag).Append(": ").AppendLine(string.Join(", ", TopLevelTypeNames(file.Symbols)));
                continue;
            }

            sb.AppendLine();
            RenderSymbols(file.Symbols, sb, indent: 2, levelSelector(file));
        }

        if (hasListing) AppendListedFiles(sb, listedFiles, collapsedFolders, normalizedRoots);

        if (framed)
        {
            sb.Append(new string('=', header.Length));
        }

        return sb.ToString();
    }

    /// <summary>Opens the part of an outline that names files by path alone.</summary>
    public const string ListedFilesHeading = "Other files, path only (folder: names; a folder with too many is one line):";

    /// <summary>
    /// Files known by path alone, grouped by folder as "folder: a.json, b.md" ("." for the workspace folder), and each
    /// collapsed folder as "Assets/Images/ · 1,240 files (.png 1,180, .svg 60), not listed", all in folder order.
    /// </summary>
    public static void AppendListedFiles(
        StringBuilder sb,
        IReadOnlyCollection<string>? listedFiles,
        IReadOnlyList<CollapsedFolderSummary>? collapsedFolders,
        IReadOnlyList<string>? normalizedRoots)
    {
        var lines = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var byFolder = new SortedDictionary<string, SortedSet<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (string file in listedFiles ?? Array.Empty<string>())
        {
            string display = ToDisplayPath(file, normalizedRoots);
            int slash = display.LastIndexOf('/');
            string folder = slash > 0 ? display[..slash] : ".";
            if (!byFolder.TryGetValue(folder, out var names)) byFolder[folder] = names = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
            names.Add(display[(slash + 1)..]);
        }
        foreach (var (folder, names) in byFolder) lines[folder] = $"{folder}: {string.Join(", ", names)}";

        // Folders of the same relative path in two workspace folders show as one line with their counts added, as their
        // listed files share one folder line above.
        var collapsedByFolder = new Dictionary<string, CollapsedFolderSummary>(StringComparer.OrdinalIgnoreCase);
        foreach (var collapsed in collapsedFolders ?? Array.Empty<CollapsedFolderSummary>())
        {
            // With its trailing '/', the workspace folder itself is relative too ("").
            string folder = ToDisplayPath(collapsed.FolderPath.TrimEnd('/', '\\') + "/", normalizedRoots).TrimEnd('/');
            string key = folder.Length == 0 ? "." : folder;
            collapsedByFolder[key] = collapsedByFolder.TryGetValue(key, out var earlier) ? Merge(earlier, collapsed) : collapsed;
        }
        foreach (var (key, collapsed) in collapsedByFolder)
        {
            // After the folder's own listed line, when it has one: "src" then "src/" sort apart in that order.
            lines[key + "/"] = $"{key}/ · {CollapsedCounts(collapsed)}, not listed";
        }

        if (lines.Count == 0) return;
        sb.AppendLine(ListedFilesHeading);
        foreach (string line in lines.Values) sb.AppendLine(line);
    }

    /// <summary>Both folders' files as one: counts added, per extension too, most files first.</summary>
    private static CollapsedFolderSummary Merge(CollapsedFolderSummary a, CollapsedFolderSummary b)
    {
        var extensions = (a.Extensions ?? Array.Empty<FileExtensionCount>())
            .Concat(b.Extensions ?? Array.Empty<FileExtensionCount>())
            .GroupBy(e => e.Extension, StringComparer.OrdinalIgnoreCase)
            .Select(g => new FileExtensionCount(g.First().Extension, g.Sum(e => e.Count)))
            .OrderByDescending(e => e.Count)
            .ThenBy(e => e.Extension, StringComparer.Ordinal)
            .ToList();
        return new CollapsedFolderSummary(a.FolderPath, a.FileCount + b.FileCount, extensions);
    }

    /// <summary>"1,240 files (.png 1,180, .svg 60)": the four largest extensions, then how many files the rest hold.</summary>
    private static string CollapsedCounts(CollapsedFolderSummary folder)
    {
        static string N(int n) => n.ToString("N0", System.Globalization.CultureInfo.InvariantCulture);
        var extensions = (folder.Extensions ?? Array.Empty<FileExtensionCount>()).Where(e => e.Count > 0).ToList();
        string text = $"{N(folder.FileCount)} files";
        if (extensions.Count == 0) return text;

        var parts = extensions.Take(4).Select(e => $"{(e.Extension.Length == 0 ? "no extension" : e.Extension)} {N(e.Count)}").ToList();
        int rest = extensions.Skip(4).Sum(e => e.Count);
        if (rest > 0) parts.Add($"other {N(rest)}");
        return $"{text} ({string.Join(", ", parts)})";
    }

    /// <summary>Top-level declarations, looking through namespace/module containers.</summary>
    private static IEnumerable<string> TopLevelTypeNames(IReadOnlyList<OutlineSymbol> symbols) =>
        symbols.SelectMany(s => s.Kind.ToLowerInvariant() is "namespace" or "module" or "package" && s.Children is { Count: > 0 } children
                ? TopLevelTypeNames(children)
                : new[] { s.Name })
            .Distinct(StringComparer.Ordinal);

    /// <summary>Follows the path of a file the build writes from another source.</summary>
    public const string GeneratedFileTag = " (generated: change its source, not this file)";

    /// <summary>Explains the outline notation once per outline.</summary>
    public const string OutlineLegend =
        "Legend: [path] then the file's symbols, nested by containment; callables end in (). " +
        "In markup/scene files, view/control/style/template/scene/node are elements, and 'ref <kind>: <name>' names code the file binds to.";

    public static string FormatCompressedProjectInventory(
        IEnumerable<FileSymbolOutline> outlines,
        string? workspaceRoot = null,
        IReadOnlyList<string>? workspaceRoots = null)
    {
        ArgumentNullException.ThrowIfNull(outlines);

        var normalizedRoots = NormalizeRoots(workspaceRoot, workspaceRoots);
        var dirGroups = new SortedDictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);

        foreach (var outline in outlines)
        {
            string displayPath = ToDisplayPath(outline.FilePath, normalizedRoots);
            string dir = Path.GetDirectoryName(displayPath)?.Replace('\\', '/') ?? string.Empty;
            string fileName = Path.GetFileName(displayPath);

            if (string.IsNullOrEmpty(dir)) dir = ".";

            if (!dirGroups.TryGetValue(dir, out var list))
            {
                list = new List<string>();
                dirGroups[dir] = list;
            }
            if (!list.Contains(fileName, StringComparer.OrdinalIgnoreCase))
            {
                list.Add(fileName);
            }
        }

        if (dirGroups.Count == 0) return string.Empty;

        var sb = new StringBuilder();
        sb.AppendLine(WonderBuild.Core.Llm.PromptCache.RunContextSections.FileInventoryHeader);
        foreach (var kvp in dirGroups)
        {
            kvp.Value.Sort(StringComparer.OrdinalIgnoreCase);
            sb.Append(kvp.Key).Append(": ").AppendLine(string.Join(", ", kvp.Value));
        }
        sb.Append("==============================");
        return sb.ToString();
    }

    public static string ToDisplayPath(string filePath, string? normalizedRoot)
    {
        return ToDisplayPath(filePath, string.IsNullOrEmpty(normalizedRoot) ? Array.Empty<string>() : new[] { normalizedRoot });
    }

    public static string ToDisplayPath(string filePath, IReadOnlyList<string>? normalizedRoots)
    {
        string posix = filePath.Replace('\\', '/');
        if (normalizedRoots != null && normalizedRoots.Count > 0)
        {
            foreach (var root in normalizedRoots)
            {
                string normRoot = NormalizeRoot(root);
                if (posix.StartsWith(normRoot, StringComparison.OrdinalIgnoreCase))
                {
                    return posix.Substring(normRoot.Length).TrimStart('/');
                }
                if (posix.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                {
                    return posix.Substring(root.Length).TrimStart('/');
                }
            }
        }

        return posix;
    }

    public static List<string> NormalizeRoots(string? workspaceRoot, IReadOnlyList<string>? workspaceRoots)
    {
        var list = new List<string>();
        if (!string.IsNullOrWhiteSpace(workspaceRoot))
        {
            list.Add(NormalizeRoot(workspaceRoot));
        }

        if (workspaceRoots != null)
        {
            foreach (var r in workspaceRoots)
            {
                var n = NormalizeRoot(r);
                if (n.Length > 0 && !list.Contains(n, StringComparer.OrdinalIgnoreCase))
                {
                    list.Add(n);
                }
            }
        }

        return list;
    }

    public static string NormalizeRoot(string? workspaceRoot)
    {
        if (string.IsNullOrWhiteSpace(workspaceRoot)) return string.Empty;
        return workspaceRoot.Replace('\\', '/').TrimEnd('/') + "/";
    }

    private static void RenderSymbols(IReadOnlyList<OutlineSymbol>? symbols, StringBuilder sb, int indent, AstDetailLevel level)
    {
        if (symbols == null || symbols.Count == 0) return;

        if (level == AstDetailLevel.Discovery)
        {
            RenderPackedSymbols(symbols, sb, indent);
            return;
        }

        foreach (var sym in symbols)
        {
            sb.Append(' ', indent);
            if (IsInlineEnum(sym))
            {
                sb.Append("enum ").Append(sym.Name).Append(": ");
                AppendEnumMembers(sym.Children!, sb);
                sb.AppendLine();
                continue;
            }

            string line = FormatSymbolLine(sym, level);
            sb.AppendLine(line);
            RenderSymbols(sym.Children, sb, indent + 2, level);
        }
    }

    private static void RenderPackedSymbols(IReadOnlyList<OutlineSymbol> symbols, StringBuilder sb, int indent)
    {
        // Loose members (top-level functions/variables in TS/JS/Py sources) are packed
        // into one wrapped group; types render individually with their packed members.
        var looseMembers = new List<string>();
        var types = new List<OutlineSymbol>();

        foreach (var sym in symbols)
        {
            if (IsInlineEnum(sym))
            {
                types.Add(sym);
                continue;
            }

            if (IsTypeKind(sym.Kind))
            {
                types.Add(sym);
            }
            else
            {
                looseMembers.Add(PackedMemberText(sym));
            }
        }

        AppendWrappedMembers(looseMembers, sb, indent);

        foreach (var sym in types)
        {
            sb.Append(' ', indent);

            if (IsInlineEnum(sym))
            {
                sb.Append("enum ").Append(sym.Name).Append(": ");
                AppendEnumMembers(sym.Children!, sb);
                sb.AppendLine();
                continue;
            }

            sb.AppendLine(FormatSymbolLine(sym, AstDetailLevel.Discovery));

            if (sym.Children is { Count: > 0 })
            {
                var members = new List<string>(sym.Children.Count);
                var nestedTypes = new List<OutlineSymbol>();

                foreach (var child in sym.Children)
                {
                    if (IsInlineEnum(child))
                    {
                        var enumSb = new StringBuilder();
                        enumSb.Append("enum ").Append(child.Name).Append(": ");
                        AppendEnumMembers(child.Children!, enumSb);
                        members.Add(enumSb.ToString());
                    }
                    else if (IsTypeKind(child.Kind))
                    {
                        nestedTypes.Add(child);
                    }
                    else
                    {
                        members.Add(PackedMemberText(child));
                    }
                }

                AppendWrappedMembers(members, sb, indent + 2);
                RenderPackedSymbols(nestedTypes, sb, indent + 2);
            }
        }
    }

    private static string PackedMemberText(OutlineSymbol sym)
    {
        string kind = sym.Kind.ToLowerInvariant();
        return kind switch
        {
            MethodKind or FunctionKind => StripMethodParameters(sym.Name),
            ConstructorKind => FormatConstructor(sym.Name),
            _ => sym.Name
        };
    }

    private static void AppendWrappedMembers(List<string> members, StringBuilder sb, int indent)
    {
        if (members.Count == 0) return;

        const int WrapWidth = 110;
        string pad = new string(' ', indent);
        int currentWidth = 0;

        for (int i = 0; i < members.Count; i++)
        {
            string token = i == 0 ? members[i] : ", " + members[i];

            if (currentWidth > 0 && currentWidth + token.Length > WrapWidth)
            {
                sb.AppendLine(",");
                sb.Append(pad);
                currentWidth = 0;
                token = members[i];
            }

            if (currentWidth == 0)
            {
                sb.Append(pad);
            }

            sb.Append(token);
            currentWidth += token.Length;
        }

        sb.AppendLine();
    }

    private static bool IsTypeKind(string kind)
    {
        return kind?.ToLowerInvariant() is "class" or "struct" or "interface" or "enum" or "record" or "view" or "scene";
    }

    public static string FormatSymbolLine(OutlineSymbol sym, AstDetailLevel level)
    {
        string kind = sym.Kind.ToLowerInvariant();
        return kind switch
        {
            MethodKind or FunctionKind => level == AstDetailLevel.LeanPlus
                ? StripMethodParameters(sym.Name)
                : sym.Name,
            PropertyKind => sym.Name,
            ConstructorKind => FormatConstructor(sym.Name),
            EventKind => sym.Name.StartsWith("event ", StringComparison.OrdinalIgnoreCase) ? sym.Name : $"event {sym.Name}",
            // TS reference extractor already prefixes the name with 'ref '; printing the kind again duplicates it.
            "reference" => sym.Name,
            _ => $"{kind} {sym.Name}"
        };
    }

    public static string StripMethodParameters(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "()";
        int parenIdx = name.IndexOf('(');
        if (parenIdx == -1)
        {
            return name.EndsWith("()") ? name : name + "()";
        }

        string baseName = name[..parenIdx].TrimEnd();
        return baseName + "()";
    }

    public static string FormatConstructor(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "ctor()";
        int parenIdx = name.IndexOf('(');
        if (parenIdx == -1)
        {
            return "ctor " + name;
        }

        string paramList = name[(parenIdx + 1)..].TrimEnd().TrimEnd(')');
        if (string.IsNullOrWhiteSpace(paramList))
        {
            return "ctor()";
        }

        var types = new List<string>();
        foreach (string part in SplitTopLevelParameters(paramList))
        {
            types.Add(StripParameterName(part));
        }

        return "ctor(" + string.Join(", ", types) + ")";
    }

    private static List<string> SplitTopLevelParameters(string paramList)
    {
        var parts = new List<string>();
        int depth = 0;
        int start = 0;

        for (int i = 0; i < paramList.Length; i++)
        {
            char c = paramList[i];
            if (c is '(' or '<' or '[')
            {
                depth++;
            }
            else if (c is ')' or '>' or ']')
            {
                if (depth > 0) depth--;
            }
            else if (c == ',' && depth == 0)
            {
                parts.Add(paramList[start..i]);
                start = i + 1;
            }
        }

        parts.Add(paramList[start..]);
        return parts;
    }

    private static string StripParameterName(string rawParam)
    {
        string param = rawParam.Trim();
        if (param.Length == 0) return param;

        // Strip default value (= null, = 3, etc.) at the top nesting level
        int depth = 0;
        for (int i = 0; i < param.Length - 1; i++)
        {
            char c = param[i];
            if (c is '(' or '<' or '[') depth++;
            else if (c is ')' or '>' or ']') { if (depth > 0) depth--; }
            else if (c == '=' && depth == 0)
            {
                param = param[..i].Trim();
                break;
            }
        }

        if (param.Length == 0) return param;

        // Strip the trailing identifier (the parameter name), only when a whitespace separator exists
        int nameStart = param.Length;
        while (nameStart > 0 && (char.IsLetterOrDigit(param[nameStart - 1]) || param[nameStart - 1] == '_'))
        {
            nameStart--;
        }

        if (nameStart > 0 && nameStart < param.Length && char.IsWhiteSpace(param[nameStart - 1]))
        {
            return param[..nameStart].TrimEnd();
        }

        return param;
    }

    private static bool IsInlineEnum(OutlineSymbol sym)
    {
        if (!string.Equals(sym.Kind, EnumKind, StringComparison.OrdinalIgnoreCase)) return false;
        if (sym.Children == null || sym.Children.Count == 0) return false;

        foreach (var child in sym.Children)
        {
            if (!string.Equals(child.Kind, EnumMemberKind, StringComparison.OrdinalIgnoreCase)) return false;
        }

        return true;
    }

    private static void AppendEnumMembers(IReadOnlyList<OutlineSymbol> members, StringBuilder sb)
    {
        for (int i = 0; i < members.Count; i++)
        {
            if (i > 0) sb.Append(", ");
            sb.Append(members[i].Name);
        }
    }
}
