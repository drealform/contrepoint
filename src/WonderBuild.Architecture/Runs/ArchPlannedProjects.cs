using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using WonderBuild.Core.History;

using WonderBuild.Architecture.Anchors;
using WonderBuild.Architecture.Level0;
namespace WonderBuild.Architecture.Runs;

/// <summary>
/// A project the active plan creates where no subsystem owns the code yet, shown on Level 0 as a ghost card
/// ("New: src/Billing · #3"). <paramref name="RootPath"/> is workspace-relative ("src/Billing"),
/// <paramref name="TaskNumbers"/> the tasks' display numbers, <paramref name="NewFiles"/> the unowned new files under the
/// root, and <paramref name="HasProjectMarker"/> whether one of them is a project file (.csproj, package.json, …).
/// </summary>
public sealed record ArchPlannedProject(
    string RootPath,
    IReadOnlyList<int> TaskNumbers,
    IReadOnlyList<string> NewFiles,
    bool HasProjectMarker);

/// <summary>
/// Finds the ghost projects of a plan (pure): every task's new files that no subsystem owns, grouped by root.
/// <list type="bullet">
/// <item>A project marker among a task's unowned new files makes its folder a root (the marker list of
/// <see cref="DeterministicLevel0Builder"/>, so a ghost's root is the card the builder will create); the task's other
/// unowned files go to the deepest marker root above them.</item>
/// <item>The files under no marker root share one root: their longest common folder.</item>
/// <item>The workspace root is never a root (a ghost there would cover everything): files directly in it are skipped,
/// and the rest share the longest common folder.</item>
/// <item>One card per root across tasks; a root nested in another ghost's root joins the outer one, except a marker root
/// inside a markerless one.</item>
/// </list>
/// Nothing is stored: when the code lands, the next refresh builds the real card, the files resolve to it, and the
/// ghost is gone.
/// </summary>
public static class ArchPlannedProjects
{
    public static IReadOnlyList<ArchPlannedProject> From(PlanRecord? plan, ReverseAnchorIndex index)
    {
        if (plan == null || plan.Tasks.Count == 0) return Array.Empty<ArchPlannedProject>();

        // Root → (task numbers, files, has marker), merged across tasks.
        var byRoot = new Dictionary<string, (SortedSet<int> Tasks, List<string> Files, bool Marker)>(StringComparer.OrdinalIgnoreCase);
        foreach (var task in plan.Tasks)
        {
            int number = task.Order + 1;
            var unowned = (task.NewFiles ?? Array.Empty<string>())
                .Select(f => ArchSymbolUtilities.NormalizeRelativePath(f))
                .Where(f => f.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Where(f => index.ResolveChipsForFile(f).Count == 0)
                .ToList();
            if (unowned.Count == 0) continue;

            var markerRoots = unowned
                .Where(f => DeterministicLevel0Builder.IsProjectMarkerFileName(Path.GetFileName(f)))
                .Select(FolderOf)
                .Where(r => r.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderByDescending(r => r.Length)
                .ToList();

            var leftovers = new List<string>();
            foreach (var file in unowned)
            {
                string? root = markerRoots.FirstOrDefault(r => IsUnder(FolderOf(file), r));
                // A file at the workspace root can never be a root; leaving it out keeps the task's other files a ghost.
                if (root == null) { if (FolderOf(file).Length > 0) leftovers.Add(file); }
                else Add(byRoot, root, number, file, marker: true);
            }

            if (leftovers.Count > 0 && CommonFolder(leftovers) is { Length: > 0 } common)
            {
                foreach (var file in leftovers) Add(byRoot, common, number, file, marker: false);
            }
        }

        // A root nested inside another root joins the outer one (shortest roots first, so outer ones are kept); a
        // marker root never joins a markerless one, which is only a guess and would hide the real project. The deepest
        // outer root wins, so a root under a kept marker root joins that project, not the markerless guess around it.
        var merged = new List<(string Root, SortedSet<int> Tasks, List<string> Files, bool Marker)>();
        foreach (var (root, entry) in byRoot.OrderBy(p => p.Key.Length).ThenBy(p => p.Key, StringComparer.OrdinalIgnoreCase))
        {
            int outer = merged.FindLastIndex(m => IsUnder(root, m.Root) && (m.Marker || !entry.Marker));
            if (outer < 0)
            {
                merged.Add((root, new SortedSet<int>(entry.Tasks), new List<string>(entry.Files), entry.Marker));
                continue;
            }

            var target = merged[outer];
            target.Tasks.UnionWith(entry.Tasks);
            target.Files.AddRange(entry.Files);
            merged[outer] = (target.Root, target.Tasks, target.Files, target.Marker || entry.Marker);
        }

        return merged
            .Select(m => new ArchPlannedProject(
                m.Root,
                m.Tasks.ToList(),
                m.Files.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList(),
                m.Marker))
            .ToList();
    }

    /// <summary>"Planned: #3, #4 · 5 new files": the badge text of a ghost card.</summary>
    public static string BadgeText(ArchPlannedProject project) =>
        $"Planned: {string.Join(", ", project.TaskNumbers.Select(n => $"#{n}"))} · {project.NewFiles.Count} new file{(project.NewFiles.Count == 1 ? string.Empty : "s")}";

    private static void Add(
        Dictionary<string, (SortedSet<int> Tasks, List<string> Files, bool Marker)> byRoot, string root, int number, string file, bool marker)
    {
        if (!byRoot.TryGetValue(root, out var entry))
        {
            entry = (new SortedSet<int>(), new List<string>(), false);
        }
        entry.Tasks.Add(number);
        entry.Files.Add(file);
        byRoot[root] = (entry.Tasks, entry.Files, entry.Marker || marker);
    }

    private static string FolderOf(string relativeFile)
    {
        int slash = relativeFile.LastIndexOf('/');
        return slash < 0 ? string.Empty : relativeFile[..slash];
    }

    /// <summary>True when <paramref name="folder"/> is <paramref name="root"/> or inside it.</summary>
    private static bool IsUnder(string folder, string root) =>
        string.Equals(folder, root, StringComparison.OrdinalIgnoreCase) ||
        folder.StartsWith(root + "/", StringComparison.OrdinalIgnoreCase);

    /// <summary>The longest folder every file is in ("" when they only share the workspace root).</summary>
    private static string CommonFolder(IReadOnlyList<string> files)
    {
        var parts = FolderOf(files[0]).Split('/', StringSplitOptions.RemoveEmptyEntries).ToList();
        foreach (var file in files.Skip(1))
        {
            var other = FolderOf(file).Split('/', StringSplitOptions.RemoveEmptyEntries);
            int same = 0;
            while (same < parts.Count && same < other.Length && string.Equals(parts[same], other[same], StringComparison.OrdinalIgnoreCase)) same++;
            parts.RemoveRange(same, parts.Count - same);
        }
        return string.Join('/', parts);
    }
}
