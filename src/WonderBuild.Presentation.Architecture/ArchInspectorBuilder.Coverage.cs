using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using WonderBuild.Architecture;
using WonderBuild.Architecture.Level1;
using WonderBuild.Architecture.Staleness;
using WonderBuild.Presentation.Common;

namespace WonderBuild.Presentation.Architecture;

/// <summary>
/// Coverage of a mapped subsystem in the inspector: one collapsible section, its summary line on top, its files in
/// groups by what to do about them (Areas to map, files Used by steps, New since mapping, Other).
/// </summary>
internal sealed partial class ArchInspectorBuilder
{
    public const string CoverageSectionTitle = "Coverage";
    public const string AreasGroup = "Areas";
    public const string UsedByStepsGroup = "Used by steps";
    public const string NewFilesGroup = "New since mapping";
    public const string OtherFilesGroup = "Other";

    /// <summary>The most files each Coverage group lists; the rest are counted on a last row.</summary>
    private const int MaxCoverageFilesShown = 12;

    /// <summary>The most unmapped areas the inspector lists and offers Map this area for.</summary>
    private const int MaxAreasShown = 3;

    /// <summary>
    /// For a mapped subsystem: the files no step anchors, grouped. Areas first (each with its paid Map on the row), then
    /// the uncovered files the mapped steps call or use (behavior the flow reaches but does not show), the files new
    /// since mapping, and the rest. Plumbing (records and types many files use) is counted, not listed. Empty without a
    /// flow or when every file is covered.
    /// </summary>
    private IReadOnlyList<ArchInspectorSection> CoverageSection(ArchSubsystemNode sub, ArchSubsystemStalenessResult? st)
    {
        if (sub.Level1Graph == null || st == null) return Array.Empty<ArchInspectorSection>();

        var signals = _llm.RoomSignalsOf(sub);
        var isNew = new HashSet<string>(st.UnmappedFiles, StringComparer.OrdinalIgnoreCase);
        var plumbing = new HashSet<string>(signals.Plumbing, StringComparer.OrdinalIgnoreCase);
        var uncovered = (st.UncoveredFiles ?? Array.Empty<string>()).Where(f => !isNew.Contains(f)).ToList();
        var behavior = uncovered.Where(f => !plumbing.Contains(f)).OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList();
        int plumbingCount = uncovered.Count - behavior.Count;
        var areas = signals.Areas;
        if (behavior.Count == 0 && plumbingCount == 0 && isNew.Count == 0 && areas.Count == 0) return Array.Empty<ArchInspectorSection>();

        var links = new List<ArchInspectorLink>();

        // Areas: code no step covers or reaches, each mapped as a room of its own by the Map on its row.
        var shownAreas = areas.Take(MaxAreasShown).ToList();
        var shownAreaFiles = new HashSet<string>(shownAreas.SelectMany(a => a.Files), StringComparer.OrdinalIgnoreCase);
        AddGroup(links, AreasGroup, shownAreas.Select(area =>
        {
            string first = area.Files[0];
            return new ArchInspectorLink(
                AreaRowTitle(sub, area),
                $"{ArchGraphProjector.Plural(area.Files.Count, "file")} · {ArchViewProjector.FormatLines(area.Lines)}",
                new AsyncRelayCommand(() => _actions.LocateAnchorAsync(first, string.Empty)))
            {
                Action = _llm.MapAreaAction(sub, area) is { } map
                    ? map with { ShortLabel = "Map", ToolTip = $"{map.Label}. {map.ToolTip}", IsInRow = true }
                    : null
            };
        }).ToList(), areas.Count - shownAreas.Count, "area");

        // Used by steps: uncovered files the mapped steps call or use.
        var calledBy = _connections.CalledUncovered(sub, behavior);
        var used = behavior.Where(calledBy.ContainsKey).ToList();
        AddFiles(links, UsedByStepsGroup, used, sub, f => $"used by {calledBy[f]}");

        AddFiles(links, NewFilesGroup, st.UnmappedFiles.OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList(), sub, null);

        var other = behavior.Where(f => !calledBy.ContainsKey(f) && !shownAreaFiles.Contains(f)).ToList();
        AddFiles(links, OtherFilesGroup, other, sub, null);

        var summary = new List<string>();
        if (isNew.Count > 0) summary.Add($"{isNew.Count} new");
        if (behavior.Count > 0) summary.Add($"{behavior.Count} not covered");
        if (areas.Count > 0) summary.Add(ArchGraphProjector.Plural(areas.Count, "area"));
        if (plumbingCount > 0) summary.Add($"{ArchGraphProjector.Plural(plumbingCount, "shared file")} left out");

        string tip = $"Steps anchor {st.CoveredFileCount} of {st.OwnedFileCount} files. A flow summarizes a project, so most files no step " +
                     "points at are expected: records and wiring.\n" +
                     $"{AreasGroup}: code no step covers or reaches, grouped by its references; Map maps one as a room beside the lobby (paid).\n" +
                     $"{UsedByStepsGroup}: behavior the flow reaches but does not show.\n" +
                     $"{NewFilesGroup}: files the flow has not seen; Update the flow to place them, or mark them as seen.";
        if (plumbingCount > 0) tip += "\nShared files (records and types many files use, with no behavior of their own) are never a room and never sent to the model.";

        return new[]
        {
            // Only shared files left out: the summary says it all, and there is no list to open.
            new ArchInspectorSection(CoverageSectionTitle, links, string.Join(" · ", summary)) { IsCollapsible = links.Count > 0, NoteToolTip = tip }
        };
    }

    /// <summary>The files of one Coverage group, one line each: the file name, and its folder only when it is not the project's own.</summary>
    private void AddFiles(List<ArchInspectorLink> links, string group, IReadOnlyList<string> files, ArchSubsystemNode sub, Func<string, string>? prefix)
    {
        AddGroup(links, group, files.Take(MaxCoverageFilesShown).Select(file =>
        {
            string? folder = FolderWithin(file, sub.RootPath);
            string? detail = prefix == null ? folder : folder == null ? prefix(file) : $"{prefix(file)} · {folder}";
            return new ArchInspectorLink(Path.GetFileName(file), detail, new AsyncRelayCommand(() => _actions.LocateAnchorAsync(file, string.Empty)));
        }).ToList(), files.Count - MaxCoverageFilesShown, "file");
    }

    /// <summary>Adds a group's rows, the heading on its first, and a "+N more" row when some were left out.</summary>
    private static void AddGroup(List<ArchInspectorLink> links, string group, IReadOnlyList<ArchInspectorLink> rows, int more, string noun)
    {
        if (rows.Count == 0) return;
        links.Add(rows[0] with { GroupHeading = group });
        links.AddRange(rows.Skip(1));
        if (more > 0) links.Add(new ArchInspectorLink($"+{ArchGraphProjector.Plural(more, "more " + noun, "more " + noun + "s")}", null, null));
    }

    /// <summary>
    /// <paramref name="file"/>'s folder relative to the project root ("Llm" for src/Core/Llm/X.cs in src/Core); null when
    /// the file sits in the root itself, so a row needs no second line. A file outside the root keeps its full folder.
    /// </summary>
    internal static string? FolderWithin(string file, string? root)
    {
        string folder = (Path.GetDirectoryName(file) ?? string.Empty).Replace('\\', '/');
        string r = (root ?? string.Empty).Replace('\\', '/').Trim('/');
        if (folder.Length == 0 || string.Equals(folder, r, StringComparison.OrdinalIgnoreCase)) return null;
        if (r.Length == 0 || r == ".") return folder;
        return folder.StartsWith(r + "/", StringComparison.OrdinalIgnoreCase) ? folder[(r.Length + 1)..] : folder;
    }

    /// <summary>An area's title on its row, without the project's name in front ("WonderBuild.Architecture · ArchRoom" → "ArchRoom").</summary>
    private static string AreaRowTitle(ArchSubsystemNode sub, ArchUnmappedArea area)
    {
        string prefix = sub.Title + " · ";
        return area.Title.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && area.Title.Length > prefix.Length
            ? area.Title[prefix.Length..]
            : area.Title;
    }

    /// <summary>Map this area for the largest unmapped areas (paid, one call each).</summary>
    private IEnumerable<ArchActionItem> AreaActions(ArchSubsystemNode sub) =>
        _llm.RoomSignalsOf(sub).Areas.Take(MaxAreasShown).Select(a => _llm.MapAreaAction(sub, a)).OfType<ArchActionItem>();
}
