using System;
using System.Collections.Generic;
using System.Linq;
using WonderBuild.Presentation.Staging.ViewModels.Graph;

namespace WonderBuild.Presentation.Architecture.Graph;

/// <summary>
/// Lays a project's Files view out in shared code so both shells draw the same map:
/// <list type="bullet">
/// <item>Up to <see cref="LayeredLimit"/> connected files: <see cref="ArchOverviewLayout"/> places the connected graph
/// left to right (keeping lines off cards, with each card's folder in its meta line), and any unlinked files sit in a
/// separate section below (grouped by folder when they span multiple folders) so they never lie over edges.</item>
/// <item>Above <see cref="LayeredLimit"/> connected files: a folder grid ordered by inter-folder dependency flow (with
/// edges hidden until hover or select by <see cref="ArchBusyLinks"/>), and unlinked files in their own section below.</item>
/// <item>With no links at all: a folder grid (the project's own folder first, then the rest by path).</item>
/// </list>
/// </summary>
public static class ArchFileGridLayout
{
    /// <summary>Above this many connected files, the view switches from the layered graph to the compact folder grid.</summary>
    public const int LayeredLimit = 40;

    /// <summary>Heading for the separate section of files with no in-project references.</summary>
    public const string UnlinkedHeading = "No links in this project";

    /// <summary>Heading for unlinked files inside a focused step's code view.</summary>
    public const string StepUnlinkedHeading = "No links here";

    // A cell fits the widest file card (WPF 270, Godot 240) with a horizontal gap.
    public const double CardWidth = 270;
    public const double CellWidth = 290;
    public const double RowGap = 18;
    private const double HeadingHeight = 34;
    private const double BlockGapX = 60;
    private const double BlockGapY = 64;
    private const double SectionGapY = 80;
    private const int MaxColumns = 6;
    private const double MaxShelfWidth = MaxColumns * CellWidth;

    /// <summary>Whether the graph has enough connected files to use the folder grid (hover-only links) over the layered layout.</summary>
    public static bool ShouldUseFolderGrid(StagingGraph graph)
    {
        ArgumentNullException.ThrowIfNull(graph);
        var files = graph.Vertices.OfType<ArchStructuralFileVertex>().ToList();
        var (connected, _) = PartitionByLinks(graph, files);
        return connected.Count > LayeredLimit;
    }

    /// <summary>
    /// A file card's drawn size, accounting for long filenames that wrap onto two or three lines and for right-docked
    /// badges (hidden-links or status) that narrow the title row in WPF.
    /// </summary>
    public static (double W, double H) CardSize(ArchStructuralFileVertex file)
    {
        ArgumentNullException.ThrowIfNull(file);
        int charsPerLine = 22;
        if (file.HasHiddenLinks) charsPerLine -= 6;
        if (file.HasStatusBadge) charsPerLine -= 6;
        charsPerLine = Math.Max(12, charsPerLine);
        int lines = Math.Clamp((int)Math.Ceiling(Math.Max(1, file.FileName.Length) / (double)charsPerLine), 1, 3);
        return (CardWidth, 72.0 + (lines - 1) * 22.0);
    }

    /// <summary>
    /// Positions every file card and adds any section or folder headings (<see cref="ArchFolderLabelVertex"/>).
    /// <paramref name="projectRoot"/> is the project's workspace-relative folder.
    /// </summary>
    public static void Arrange(StagingGraph graph, string? projectRoot, string unlinkedHeading = UnlinkedHeading)
    {
        ArgumentNullException.ThrowIfNull(graph);
        var files = graph.Vertices.OfType<ArchStructuralFileVertex>().ToList();
        if (files.Count == 0) return;

        string root = Normalize(projectRoot);
        var (connected, unlinked) = PartitionByLinks(graph, files);

        if (connected.Count == 0)
        {
            PlaceFolderGrid(graph, files, root, startY: 0, orderByDependencies: false, idPrefix: "folder");
            return;
        }

        double bottomY = connected.Count <= LayeredLimit
            ? PlaceLayered(graph, connected, root)
            : PlaceFolderGrid(graph, connected, root, startY: 0, orderByDependencies: true, idPrefix: "folder");

        if (unlinked.Count > 0)
        {
            PlaceUnlinkedSection(graph, unlinked, root, bottomY + SectionGapY, unlinkedHeading);
        }
    }

    private static double PlaceLayered(StagingGraph graph, List<ArchStructuralFileVertex> connected, string root)
    {
        // Seed column ties by folder and name so files from the same folder stay neighbours vertically.
        var ordered = connected
            .OrderBy(f => FolderOf(f.RelativeFilePath, root), StringComparer.OrdinalIgnoreCase)
            .ThenBy(f => f.FileName, StringComparer.OrdinalIgnoreCase)
            .ToList();

        foreach (var file in ordered) AddFolderToMeta(file, root);

        var slots = ArchOverviewLayout.Calculate(graph, ordered);
        double bottomY = 0;
        foreach (var file in ordered)
        {
            if (!slots.TryGetValue(file, out var pos)) continue;
            file.SavedX = pos.X;
            file.SavedY = pos.Y;
            bottomY = Math.Max(bottomY, pos.Y + CardSize(file).H);
        }
        return bottomY;
    }

    private static double PlaceFolderGrid(
        StagingGraph graph,
        List<ArchStructuralFileVertex> files,
        string root,
        double startY,
        bool orderByDependencies,
        string idPrefix)
    {
        var grouped = files
            .GroupBy(f => FolderOf(f.RelativeFilePath, root), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.OrderBy(f => f.FileName, StringComparer.OrdinalIgnoreCase).ToList(), StringComparer.OrdinalIgnoreCase);

        var folderOrder = orderByDependencies
            ? OrderFoldersByDependencies(graph, grouped.Keys, root)
            : grouped.Keys.OrderBy(k => k.Length == 0 ? 0 : 1).ThenBy(k => k, StringComparer.OrdinalIgnoreCase).ToList();

        double x = 0, y = startY, shelfHeight = 0;
        foreach (string folder in folderOrder)
        {
            var members = grouped[folder];
            int columns = ColumnsFor(members.Count);
            double width = columns * CellWidth;
            double blockHeight = HeadingHeight + MeasureRowsHeight(members, columns);

            if (x > 0 && x + width > MaxShelfWidth)
            {
                x = 0;
                y += shelfHeight + BlockGapY;
                shelfHeight = 0;
            }

            graph.AddVertex(new ArchFolderLabelVertex
            {
                NodeId = $"{idPrefix}:{root}/{folder}",
                FolderPath = folder.Length == 0 ? "./" : folder + "/",
                FileCount = members.Count,
                SavedX = Math.Round(x, 1),
                SavedY = Math.Round(y, 1)
            });

            PlaceBlockRows(members, columns, x, y + HeadingHeight);
            x += width + BlockGapX;
            shelfHeight = Math.Max(shelfHeight, blockHeight);
        }

        return y + shelfHeight;
    }

    private static void PlaceUnlinkedSection(
        StagingGraph graph,
        List<ArchStructuralFileVertex> unlinked,
        string root,
        double startY,
        string headingText)
    {
        graph.AddVertex(new ArchFolderLabelVertex
        {
            NodeId = $"folder:{root}/__unlinked",
            FolderPath = headingText,
            KindLabel = "Unlinked files",
            Summary = "Files with no references to or from other shown files.",
            FileCount = unlinked.Count,
            SavedX = 0,
            SavedY = Math.Round(startY, 1)
        });

        int distinctFolders = unlinked.Select(f => FolderOf(f.RelativeFilePath, root)).Distinct(StringComparer.OrdinalIgnoreCase).Count();
        if (distinctFolders > 1)
        {
            // Group by folder so large unlinked sets stay scannable (no folder prefix repeated on cards).
            PlaceFolderGrid(graph, unlinked, root, startY + HeadingHeight + RowGap, orderByDependencies: false, idPrefix: "unlinked-folder");
            return;
        }

        var ordered = unlinked.OrderBy(f => f.FileName, StringComparer.OrdinalIgnoreCase).ToList();
        foreach (var file in ordered) AddFolderToMeta(file, root);
        int columns = Math.Min(MaxColumns, Math.Max(1, ordered.Count));
        PlaceBlockRows(ordered, columns, 0, Math.Round(startY + HeadingHeight, 1));
    }

    private static void AddFolderToMeta(ArchStructuralFileVertex file, string root)
    {
        string folder = FolderOf(file.RelativeFilePath, root);
        if (folder.Length == 0) return;
        string prefix = folder + " · ";
        if (file.CardMetaText.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return;
        file.CardMetaText = string.IsNullOrEmpty(file.CardMetaText) ? folder : prefix + file.CardMetaText;
    }

    private static void PlaceBlockRows(List<ArchStructuralFileVertex> members, int columns, double startX, double startY)
    {
        double y = startY;
        for (int rowStart = 0; rowStart < members.Count; rowStart += columns)
        {
            int count = Math.Min(columns, members.Count - rowStart);
            double rowHeight = 0;
            for (int c = 0; c < count; c++)
            {
                var file = members[rowStart + c];
                file.SavedX = Math.Round(startX + c * CellWidth, 1);
                file.SavedY = Math.Round(y, 1);
                rowHeight = Math.Max(rowHeight, CardSize(file).H);
            }
            y += rowHeight + RowGap;
        }
    }

    private static double MeasureRowsHeight(List<ArchStructuralFileVertex> members, int columns)
    {
        double total = 0;
        for (int rowStart = 0; rowStart < members.Count; rowStart += columns)
        {
            int count = Math.Min(columns, members.Count - rowStart);
            double rowHeight = 0;
            for (int c = 0; c < count; c++) rowHeight = Math.Max(rowHeight, CardSize(members[rowStart + c]).H);
            total += rowHeight + (rowStart + count < members.Count ? RowGap : 0);
        }
        return total;
    }

    private static (List<ArchStructuralFileVertex> Connected, List<ArchStructuralFileVertex> Unlinked) PartitionByLinks(
        StagingGraph graph,
        List<ArchStructuralFileVertex> files)
    {
        var linked = new HashSet<IStagingVertex>(ReferenceEqualityComparer.Instance);
        foreach (var edge in graph.Edges.OfType<StagingEdge>())
        {
            if (edge.Kind == StagingEdgeKind.Divergence || ReferenceEquals(edge.Source, edge.Target)) continue;
            if (edge.Source is ArchStructuralFileVertex && edge.Target is ArchStructuralFileVertex)
            {
                linked.Add(edge.Source);
                linked.Add(edge.Target);
            }
        }
        var connected = new List<ArchStructuralFileVertex>();
        var unlinked = new List<ArchStructuralFileVertex>();
        foreach (var file in files)
        {
            if (linked.Contains(file)) connected.Add(file);
            else unlinked.Add(file);
        }
        return (connected, unlinked);
    }

    /// <summary>Orders folder blocks by cross-folder dependency chains (callers before callees), breaking loops via DFS.</summary>
    private static List<string> OrderFoldersByDependencies(StagingGraph graph, IEnumerable<string> folders, string root)
    {
        var list = folders.OrderBy(k => k.Length == 0 ? 0 : 1).ThenBy(k => k, StringComparer.OrdinalIgnoreCase).ToList();
        var set = new HashSet<string>(list, StringComparer.OrdinalIgnoreCase);
        var outgoing = list.ToDictionary(k => k, _ => new HashSet<string>(StringComparer.OrdinalIgnoreCase), StringComparer.OrdinalIgnoreCase);
        foreach (var edge in graph.Edges.OfType<StagingEdge>())
        {
            if (edge.Kind == StagingEdgeKind.Divergence || edge.Source is not ArchStructuralFileVertex src || edge.Target is not ArchStructuralFileVertex tgt) continue;
            string from = FolderOf(src.RelativeFilePath, root);
            string to = FolderOf(tgt.RelativeFilePath, root);
            if (!string.Equals(from, to, StringComparison.OrdinalIgnoreCase) && set.Contains(from) && set.Contains(to))
            {
                outgoing[from].Add(to);
            }
        }

        var state = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var incoming = list.ToDictionary(k => k, _ => new List<string>(), StringComparer.OrdinalIgnoreCase);
        void Visit(string folder)
        {
            state[folder] = 1;
            foreach (string next in outgoing[folder])
            {
                state.TryGetValue(next, out int s);
                if (s == 1) continue; // back edge (loop)
                incoming[next].Add(folder);
                if (s == 0) Visit(next);
            }
            state[folder] = 2;
        }
        foreach (string folder in list)
        {
            if (!state.ContainsKey(folder)) Visit(folder);
        }

        var layer = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        int LayerOf(string folder)
        {
            if (layer.TryGetValue(folder, out int cached)) return cached;
            int value = incoming[folder].Count == 0 ? 0 : incoming[folder].Max(LayerOf) + 1;
            layer[folder] = value;
            return value;
        }
        foreach (string folder in list) LayerOf(folder);

        return list
            .OrderBy(f => layer[f])
            .ThenBy(f => f.Length == 0 ? 0 : 1)
            .ThenBy(f => f, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>About twice as wide as tall, at most <see cref="MaxColumns"/>.</summary>
    internal static int ColumnsFor(int count) => Math.Clamp((int)Math.Ceiling(Math.Sqrt(count * 2.0)), 1, MaxColumns);

    /// <summary>The file's folder inside the project ("Context/Sources"), empty for the project's own folder.</summary>
    internal static string FolderOf(string relativeFilePath, string? projectRoot)
    {
        string root = Normalize(projectRoot);
        string path = Normalize(relativeFilePath);
        int slash = path.LastIndexOf('/');
        string folder = slash < 0 ? string.Empty : path[..slash];
        if (root.Length == 0 || root == ".") return folder;
        if (string.Equals(folder, root, StringComparison.OrdinalIgnoreCase)) return string.Empty;
        return folder.StartsWith(root + "/", StringComparison.OrdinalIgnoreCase) ? folder[(root.Length + 1)..] : folder;
    }

    private static string Normalize(string? path) => (path ?? string.Empty).Replace('\\', '/').Trim('/');
}
