using System;
using System.Collections.Generic;
using System.Linq;
using WonderBuild.Presentation.Staging.ViewModels.Graph;

namespace WonderBuild.Presentation.Architecture.Graph;

/// <summary>
/// Lays a project's Files view out as a grid by folder when it has more than <see cref="GridThreshold"/> files: the
/// layered layout puts files without references between them into one long row. Each folder becomes a block (a heading
/// card, then its files by name in rows), the project's own folder first, then the rest by path; blocks are packed
/// left to right in shelves. Positions are set before either shell draws (both place a card at its saved top-left).
/// </summary>
public static class ArchFileGridLayout
{
    /// <summary>At most this many files keep the layered layout (it shows their references best).</summary>
    public const int GridThreshold = 12;

    // A cell fits the widest file card (WPF 270, Godot 240) and its two lines, with a gap.
    public const double CellWidth = 290;
    public const double CellHeight = 80;
    private const double HeadingHeight = 34;
    private const double BlockGapX = 60;
    private const double BlockGapY = 50;
    private const int MaxColumns = 6;
    private const double MaxShelfWidth = MaxColumns * CellWidth;

    /// <summary>
    /// Adds a <see cref="ArchFolderLabelVertex"/> per folder and positions every file card; does nothing at or under
    /// <see cref="GridThreshold"/> files. <paramref name="projectRoot"/> is the project's workspace-relative folder.
    /// </summary>
    public static void Arrange(StagingGraph graph, string? projectRoot)
    {
        ArgumentNullException.ThrowIfNull(graph);
        var files = graph.Vertices.OfType<ArchStructuralFileVertex>().ToList();
        if (files.Count <= GridThreshold) return;

        string root = Normalize(projectRoot);
        var blocks = files
            .GroupBy(f => FolderOf(f.RelativeFilePath, root), StringComparer.OrdinalIgnoreCase)
            .OrderBy(g => g.Key.Length == 0 ? 0 : 1)
            .ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
            .ToList();

        double x = 0, y = 0, shelfHeight = 0;
        foreach (var block in blocks)
        {
            var members = block.OrderBy(f => f.FileName, StringComparer.OrdinalIgnoreCase).ToList();
            int columns = ColumnsFor(members.Count);
            int rows = (members.Count + columns - 1) / columns;
            double width = columns * CellWidth;
            double height = HeadingHeight + rows * CellHeight;

            if (x > 0 && x + width > MaxShelfWidth)
            {
                x = 0;
                y += shelfHeight + BlockGapY;
                shelfHeight = 0;
            }

            var heading = new ArchFolderLabelVertex
            {
                NodeId = $"folder:{root}/{block.Key}",
                FolderPath = block.Key.Length == 0 ? "./" : block.Key + "/",
                FileCount = members.Count,
                SavedX = x,
                SavedY = y
            };
            graph.AddVertex(heading);

            for (int i = 0; i < members.Count; i++)
            {
                members[i].SavedX = x + (i % columns) * CellWidth;
                members[i].SavedY = y + HeadingHeight + (i / columns) * CellHeight;
            }

            x += width + BlockGapX;
            shelfHeight = Math.Max(shelfHeight, height);
        }
    }

    /// <summary>About twice as wide as tall, at most <see cref="MaxColumns"/>.</summary>
    internal static int ColumnsFor(int count) => Math.Clamp((int)Math.Ceiling(Math.Sqrt(count * 2.0)), 1, MaxColumns);

    /// <summary>The file's folder inside the project ("Context/Sources"), empty for the project's own folder.</summary>
    internal static string FolderOf(string relativeFilePath, string projectRoot)
    {
        string path = Normalize(relativeFilePath);
        int slash = path.LastIndexOf('/');
        string folder = slash < 0 ? string.Empty : path[..slash];
        if (projectRoot.Length == 0 || projectRoot == ".") return folder;
        if (string.Equals(folder, projectRoot, StringComparison.OrdinalIgnoreCase)) return string.Empty;
        return folder.StartsWith(projectRoot + "/", StringComparison.OrdinalIgnoreCase) ? folder[(projectRoot.Length + 1)..] : folder;
    }

    private static string Normalize(string? path) => (path ?? string.Empty).Replace('\\', '/').Trim('/');
}
