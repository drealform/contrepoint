using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using WonderBuild.Contracts.Workspace;
using WonderBuild.Core.Ipc;

namespace WonderBuild.Hands.Host.Core.Outline;

/// <summary>
/// What the workspace outline does with a file, by kind. The table is fileKinds.json (embedded once, in
/// WonderBuild.Contracts: <see cref="FileKindsJson"/>, the one source every reader takes: this host, and the app through
/// WonderBuild.Core).
/// </summary>
public enum FileKind
{
    /// <summary>Outlined from the editor's symbols (its language server; Roslyn for C#).</summary>
    Code,
    /// <summary>
    /// Outlined from its text: a XAML-style element skeleton (XML user-interface markup, or a file of another extension
    /// whose root element says it is such markup: <see cref="FileKinds.IsUiMarkup"/>), or a Godot scene's nodes.
    /// </summary>
    Markup,
    /// <summary>By extension (images, archives, fonts, media, compiled files): never read nor listed, only counted.</summary>
    Binary,
    /// <summary>Every other text file, named by its path alone, so the model knows it exists.</summary>
    Listed,
}

/// <summary>How a markup file is outlined.</summary>
public enum MarkupFormat
{
    Xaml,
    Tscn,
}

/// <summary>The file-kind table as <c>locator/fileKinds</c> answers it.</summary>
public sealed record FileKindsTable(
    IReadOnlyList<string> Code,
    IReadOnlyDictionary<string, MarkupFormat> Markup,
    IReadOnlyList<string> Binary,
    int MaxFileBytes,
    int SniffBytes,
    int MaxListedFilesPerFolder);

/// <summary>Files of one extension in a collapsed folder: lower case with its dot; '' for files without one.</summary>
public sealed record ExtensionCount(string Extension, int Count);

/// <summary>A folder the outline shows as one line instead of its listed-only files.</summary>
/// <param name="Folder">Relative to its workspace folder, '/'-separated, no trailing '/'; '' is the workspace folder itself.</param>
/// <param name="FileCount">Every listed-only and binary file under it, its subfolders included.</param>
/// <param name="Extensions">The counts per extension, most files first, then by extension.</param>
public sealed record CollapsedFolder(string Folder, int FileCount, IReadOnlyList<ExtensionCount> Extensions);

/// <summary>
/// The files directly in one folder, counted per extension: listed ones (they count toward the folder's limit) and
/// binary ones (counted only in a collapsed folder's line). What a host sends instead of every path.
/// </summary>
/// <param name="Folder">Relative to its workspace folder, '/'-separated, no trailing '/'; '' is the workspace folder itself.</param>
public sealed record FolderFileCounts(string Folder, IReadOnlyDictionary<string, int>? Listed = null, IReadOnlyDictionary<string, int>? Binary = null);

/// <summary>The outline's file kinds (core/outline/fileKinds.ts in WonderBuild.Hands).</summary>
public static class FileKinds
{
    private static readonly FileKindsTable Loaded = Load();
    private static readonly HashSet<string> CodeSet = new(Loaded.Code, StringComparer.Ordinal);
    private static readonly HashSet<string> BinarySet = new(Loaded.Binary, StringComparer.Ordinal);

    /// <summary>The table, as <c>locator/fileKinds</c> answers it.</summary>
    public static FileKindsTable Table => Loaded;

    /// <summary>Extensions (lower case, with the dot) whose symbols come from the editor's language service.</summary>
    public static IReadOnlyList<string> CodeExtensions => Loaded.Code;

    /// <summary>Extensions outlined from their text, with the format each takes.</summary>
    public static IReadOnlyDictionary<string, MarkupFormat> MarkupExtensions => Loaded.Markup;

    /// <summary>Extensions of binary files: never read (not even to sniff), never listed.</summary>
    public static IReadOnlyList<string> BinaryExtensions => Loaded.Binary;

    /// <summary>Files larger than this are neither outlined nor listed: generated data or bundles, not source.</summary>
    public static int MaxOutlineFileBytes => Loaded.MaxFileBytes;

    /// <summary>The bytes a host reads to tell a text file from a binary one (a NUL among them) and to sniff markup.</summary>
    public static int SniffBytes => Loaded.SniffBytes;

    /// <summary>
    /// A folder holding more listed-only files than this (its subfolders included) is collapsed to one line with the
    /// count per extension (<see cref="CollapseLargeFolders"/>), so an asset folder cannot flood the outline.
    /// </summary>
    public static int MaxListedFilesPerFolder => Loaded.MaxListedFilesPerFolder;

    /// <summary>The format's name on the wire: "xaml" or "tscn".</summary>
    public static string WireName(MarkupFormat format) => format == MarkupFormat.Tscn ? "tscn" : "xaml";

    /// <summary>The file's extension in lower case with its dot; '' when it has none (a dot file such as ".gitignore" has none).</summary>
    public static string ExtensionOf(string filePath)
    {
        string name = filePath.Substring(Math.Max(filePath.LastIndexOf('/'), filePath.LastIndexOf('\\')) + 1);
        int dot = name.LastIndexOf('.');
        return dot > 0 ? JsText.ToLower(name.Substring(dot)) : string.Empty;
    }

    /// <summary>The kind the extension alone gives: listed for every extension the table does not name.</summary>
    public static FileKind KindByExtension(string filePath)
    {
        string extension = ExtensionOf(filePath);
        if (CodeSet.Contains(extension)) return FileKind.Code;
        if (Loaded.Markup.ContainsKey(extension)) return FileKind.Markup;
        return BinarySet.Contains(extension) ? FileKind.Binary : FileKind.Listed;
    }

    /// <summary>
    /// How the file is outlined from its text: by its extension, else, for a file the table does not name as code or
    /// binary, by its content (<see cref="IsUiMarkup"/>). Null: not markup.
    /// </summary>
    public static MarkupFormat? MarkupFormatOf(string filePath, string? text = null)
    {
        string extension = ExtensionOf(filePath);
        if (Loaded.Markup.TryGetValue(extension, out var byExtension)) return byExtension;
        if (CodeSet.Contains(extension) || BinarySet.Contains(extension) || text == null) return null;
        return IsUiMarkup(text) ? MarkupFormat.Xaml : null;
    }

    /// <summary>The markup file's skeleton in its format.</summary>
    public static IReadOnlyList<OutlineSymbol> ExtractMarkupSkeleton(MarkupFormat format, string text) =>
        format == MarkupFormat.Tscn ? SkeletonExtractors.ExtractTscnSkeleton(text) : SkeletonExtractors.ExtractXamlSkeleton(text);

    /// <summary>
    /// Whether the first bytes of a file say it is binary: a NUL among them, unless the file starts with a UTF-16
    /// byte-order mark (UTF-16 text is full of NULs). Such text is listed, never sniffed for markup.
    /// </summary>
    public static bool LooksBinary(ReadOnlySpan<byte> head) => !IsUtf16(head) && head.IndexOf((byte)0) >= 0;

    /// <summary>A UTF-16 byte-order mark (FF FE or FE FF) at the start.</summary>
    public static bool IsUtf16(ReadOnlySpan<byte> head) =>
        head.Length >= 2 && ((head[0] == 0xFF && head[1] == 0xFE) || (head[0] == 0xFE && head[1] == 0xFF));

    /// <summary>Namespaces (or their start) whose root element marks user-interface markup. Compared without case.</summary>
    public static IReadOnlyList<string> UiMarkupNamespaces { get; } = new[]
    {
        "http://schemas.microsoft.com/winfx/2006/xaml/presentation", // WPF, UWP, WinUI
        "http://schemas.microsoft.com/dotnet/2021/maui",            // .NET MAUI
        "http://xamarin.com/schemas/2014/forms",                    // Xamarin.Forms
        "https://github.com/avaloniaui",                            // Avalonia
        "http://javafx.com/javafx",                                 // JavaFX (versioned: .../javafx/21)
        "http://javafx.com/fxml",
    };

    private static readonly Regex RootStartTag = new(
        "^<([A-Za-z_][A-Za-z0-9_.:-]*)((?:[^>\"']|\"[^\"]*\"|'[^']*')*)/?>", RegexOptions.CultureInvariant);
    private static readonly Regex NamespaceDeclaration = new(
        JsText.Boundary + "xmlns(?::[A-Za-z0-9_.-]+)?" + JsText.Space + "*=" + JsText.Space + "*(?:\"([^\"]*)\"|'([^']*)')", RegexOptions.CultureInvariant);
    private static readonly Regex ClassAttribute = new("(?:^|" + JsText.Space + ")x:Class" + JsText.Space + "*=", RegexOptions.CultureInvariant);
    private static readonly Regex VersionAttribute = new("(?:^|" + JsText.Space + ")version" + JsText.Space + "*=", RegexOptions.CultureInvariant);

    /// <summary>
    /// Whether the text is XML user-interface markup: after the prolog (declaration, comments, doctype), its root element
    /// carries x:Class, or declares a namespace of <see cref="UiMarkupNamespaces"/>, or is a Qt Designer form
    /// (&lt;ui version=...&gt;). Plain XML data (project files, resources, SVG, configuration) is not.
    /// </summary>
    public static bool IsUiMarkup(string text)
    {
        string rest = text.Length > SniffBytes ? text.Substring(0, SniffBytes) : text;
        int at = rest.Length > 0 && rest[0] == '\uFEFF' ? 1 : 0;
        at = SkipProlog(rest, at);
        if (at > 0) rest = rest.Substring(at);

        var root = RootStartTag.Match(rest);
        if (!root.Success) return false;
        string name = root.Groups[1].Value;
        string attributes = root.Groups[2].Value;
        if (ClassAttribute.IsMatch(attributes)) return true;
        if (name == "ui" && VersionAttribute.IsMatch(attributes)) return true;
        for (var declaration = NamespaceDeclaration.Match(attributes); declaration.Success; declaration = declaration.NextMatch())
        {
            // One of the two quotes matched.
            string raw = declaration.Groups[1].Success ? declaration.Groups[1].Value : declaration.Groups[2].Value;
            string value = JsText.ToLower(JsText.Trim(raw));
            foreach (string ns in UiMarkupNamespaces)
            {
                if (value == ns || value.StartsWith(ns + "/", StringComparison.Ordinal)) return true;
            }
        }
        return false;
    }

    /// <summary>
    /// The prolog skipped, as <c>/^(?:\s+|&lt;\?[\s\S]*?\?&gt;|&lt;!--[\s\S]*?--&gt;|&lt;!DOCTYPE[^&gt;]*&gt;)/i</c> repeated:
    /// whitespace, processing instructions, comments and a doctype; the index of what follows.
    /// </summary>
    private static int SkipProlog(string s, int at)
    {
        while (at < s.Length)
        {
            if (JsText.IsSpace(s[at]))
            {
                while (at < s.Length && JsText.IsSpace(s[at])) at++;
                continue;
            }
            if (string.CompareOrdinal(s, at, "<?", 0, 2) == 0)
            {
                int end = s.IndexOf("?>", at + 2, StringComparison.Ordinal);
                if (end < 0) return at;
                at = end + 2;
                continue;
            }
            if (string.CompareOrdinal(s, at, "<!--", 0, 4) == 0)
            {
                int end = s.IndexOf("-->", at + 4, StringComparison.Ordinal);
                if (end < 0) return at;
                at = end + 3;
                continue;
            }
            if (IsDoctype(s, at))
            {
                int end = s.IndexOf('>', at + 9);
                if (end < 0) return at;
                at = end + 1;
                continue;
            }
            return at;
        }
        return at;
    }

    /// <summary>"&lt;!DOCTYPE" at <paramref name="at"/>, its letters in either case (ASCII only, as a JavaScript /i regex).</summary>
    private static bool IsDoctype(string s, int at)
    {
        const string doctype = "<!DOCTYPE";
        if (s.Length - at < doctype.Length) return false;
        for (int i = 0; i < doctype.Length; i++)
        {
            char c = s[at + i];
            if (c is >= 'a' and <= 'z') c = (char)(c - 32);
            if (c != doctype[i]) return false;
        }
        return true;
    }

    /// <summary>The files counted per folder (<see cref="FolderFileCounts"/>), from relative '/'-separated paths.</summary>
    public static IReadOnlyList<FolderFileCounts> CountFilesByFolder(IReadOnlyList<string> listedPaths, IReadOnlyList<string>? binaryPaths = null)
    {
        var order = new List<string>();
        var byFolder = new Dictionary<string, (Dictionary<string, int>? Listed, Dictionary<string, int>? Binary)>(StringComparer.Ordinal);
        void Add(string raw, bool binary)
        {
            string posix = raw.Replace('\\', '/').Trim('/');
            if (posix.Length == 0) return;
            int slash = posix.LastIndexOf('/');
            string folder = slash < 0 ? string.Empty : posix.Substring(0, slash);
            if (!byFolder.TryGetValue(folder, out var counts)) order.Add(folder);
            Dictionary<string, int> map;
            if (binary) map = counts.Binary ??= new Dictionary<string, int>(StringComparer.Ordinal);
            else map = counts.Listed ??= new Dictionary<string, int>(StringComparer.Ordinal);
            byFolder[folder] = counts;
            string extension = ExtensionOf(posix);
            map[extension] = map.TryGetValue(extension, out int n) ? n + 1 : 1;
        }
        foreach (string path in listedPaths) Add(path, binary: false);
        foreach (string path in binaryPaths ?? Array.Empty<string>()) Add(path, binary: true);
        return order.Select(folder => new FolderFileCounts(folder, byFolder[folder].Listed, byFolder[folder].Binary)).ToList();
    }

    /// <summary>
    /// The folders to collapse among the listed-only files (paths relative to one workspace folder, '/'-separated): no
    /// folder that stays open holds more than <paramref name="limit"/> of them, its subfolders included, so neither does
    /// the workspace. Deepest folders first: a folder over the limit has its largest subfolders collapsed until it is
    /// under it, and is collapsed itself when its own files alone are still over. A collapsed folder's line counts every
    /// file under it, binary files included; binary files never count toward the limit. Sorted by folder path. Code and
    /// markup files are never passed: they are outlined wherever they are.
    /// </summary>
    public static IReadOnlyList<CollapsedFolder> CollapseLargeFolders(IReadOnlyList<string> relativePaths, int? limit = null, IReadOnlyList<string>? binaryPaths = null) =>
        CollapseFolderCounts(CountFilesByFolder(relativePaths, binaryPaths), limit);

    /// <summary><see cref="CollapseLargeFolders"/> on files already counted per folder (one entry per folder).</summary>
    public static IReadOnlyList<CollapsedFolder> CollapseFolderCounts(IReadOnlyList<FolderFileCounts> counts, int? limit = null)
    {
        int max = limit ?? MaxListedFilesPerFolder;
        var root = new FolderNode(string.Empty);
        foreach (var entry in counts)
        {
            var node = root;
            foreach (string key in (entry.Folder ?? string.Empty).Replace('\\', '/').Split('/'))
            {
                if (key.Length == 0) continue;
                if (!node.Children.TryGetValue(key, out var child))
                {
                    child = new FolderNode(node.Path.Length > 0 ? $"{node.Path}/{key}" : key);
                    node.Children.Add(key, child);
                    node.ChildOrder.Add(child);
                }
                node = child;
            }
            foreach (var (extension, count) in entry.Listed ?? Empty)
            {
                if (!(count > 0)) continue;
                node.AddDirect(extension, count);
                node.DirectCount += count;
            }
            foreach (var (extension, count) in entry.Binary ?? Empty)
            {
                if (count > 0) node.AddDirect(extension, count);
            }
        }

        CollapseOver(root, max);

        var summaries = new List<CollapsedFolder>();
        CollectCollapsed(root, summaries);
        return summaries.OrderBy(s => s.Folder, StringComparer.Ordinal).ToList();
    }

    /// <summary>
    /// <c>locator/collapseFolders</c> on counts: <see cref="CollapseFolderCounts"/> with the request's limit, the table's
    /// when it is missing or not positive.
    /// </summary>
    public static IReadOnlyList<CollapsedFolder> CollapseFolders(IReadOnlyList<FolderFileCounts> counts, int? limit) =>
        CollapseFolderCounts(counts, limit is > 0 ? limit : MaxListedFilesPerFolder);

    /// <summary><c>locator/collapseFolders</c> on paths: <see cref="CollapseLargeFolders"/> with the request's limit, as above.</summary>
    public static IReadOnlyList<CollapsedFolder> CollapseFolders(IReadOnlyList<string> files, IReadOnlyList<string>? binary, int? limit) =>
        CollapseLargeFolders(files, limit is > 0 ? limit : MaxListedFilesPerFolder, binary);

    private static readonly IReadOnlyDictionary<string, int> Empty = new Dictionary<string, int>();

    private sealed class FolderNode
    {
        public FolderNode(string path) => Path = path;

        public string Path { get; }
        public Dictionary<string, FolderNode> Children { get; } = new(StringComparer.Ordinal);
        public List<FolderNode> ChildOrder { get; } = new();
        /// <summary>Extensions of every file directly in this folder (listed and binary), with their counts.</summary>
        public Dictionary<string, int> Direct { get; } = new(StringComparer.Ordinal);
        public List<string> DirectOrder { get; } = new();
        /// <summary>The listed files directly in this folder: what counts toward the limit.</summary>
        public int DirectCount { get; set; }
        public bool Collapsed { get; set; }

        public void AddDirect(string extension, int count)
        {
            if (Direct.TryGetValue(extension, out int n)) Direct[extension] = n + count;
            else
            {
                Direct[extension] = count;
                DirectOrder.Add(extension);
            }
        }
    }

    /// <summary>Collapses what keeps the folder at or under the limit; returns the files left open under it.</summary>
    private static int CollapseOver(FolderNode node, int limit)
    {
        int open = node.DirectCount;
        var openChildren = new List<(FolderNode Child, int Open)>();
        foreach (var child in node.ChildOrder)
        {
            int childOpen = CollapseOver(child, limit);
            if (childOpen > 0) openChildren.Add((child, childOpen));
            open += childOpen;
        }
        if (open <= limit) return open;

        foreach (var (child, childOpen) in openChildren.OrderByDescending(c => c.Open).ThenBy(c => c.Child.Path, StringComparer.Ordinal))
        {
            if (open <= limit) return open;
            child.Collapsed = true;
            open -= childOpen;
        }
        if (open <= limit) return open;
        node.Collapsed = true;
        return 0;
    }

    private static void CollectCollapsed(FolderNode node, List<CollapsedFolder> into)
    {
        if (!node.Collapsed)
        {
            foreach (var child in node.ChildOrder) CollectCollapsed(child, into);
            return;
        }
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        var order = new List<string>();
        CountFiles(node, counts, order);
        var extensions = order
            .Select(extension => new ExtensionCount(extension, counts[extension]))
            .OrderByDescending(e => e.Count).ThenBy(e => e.Extension, StringComparer.Ordinal)
            .ToList();
        into.Add(new CollapsedFolder(node.Path, extensions.Sum(e => e.Count), extensions));
    }

    private static void CountFiles(FolderNode node, Dictionary<string, int> counts, List<string> order)
    {
        foreach (string extension in node.DirectOrder)
        {
            if (counts.TryGetValue(extension, out int n)) counts[extension] = n + node.Direct[extension];
            else
            {
                counts[extension] = node.Direct[extension];
                order.Add(extension);
            }
        }
        foreach (var child in node.ChildOrder) CountFiles(child, counts, order);
    }

    /// <summary>
    /// Whether the relative path is inside one of the collapsed folders ('' holds every path): its folder and each folder
    /// above it are looked up, so the cost is the path's depth, not the number of folders.
    /// </summary>
    public static bool IsInCollapsedFolder(string relativePath, IReadOnlySet<string> folders)
    {
        if (folders.Count == 0) return false;
        if (folders.Contains(string.Empty)) return true;
        string posix = relativePath.Replace('\\', '/');
        for (int slash = posix.IndexOf('/'); slash > 0; slash = posix.IndexOf('/', slash + 1))
        {
            if (folders.Contains(posix.Substring(0, slash))) return true;
        }
        return false;
    }

    private static FileKindsTable Load()
    {
        var json = FileKindsJson.Table;
        var markup = new Dictionary<string, MarkupFormat>(StringComparer.Ordinal);
        foreach (var (extension, format) in json.Markup)
        {
            markup[extension] = format switch
            {
                "xaml" => MarkupFormat.Xaml,
                "tscn" => MarkupFormat.Tscn,
                var other => throw new InvalidDataException($"fileKinds.json: unknown markup format '{other}' for {extension}."),
            };
        }
        return new FileKindsTable(json.Code.ToArray(), markup, json.Binary.ToArray(), json.MaxFileBytes, json.SniffBytes, json.MaxListedFilesPerFolder);
    }
}
