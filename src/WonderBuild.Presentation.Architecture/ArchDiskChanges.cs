using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using WonderBuild.Architecture.Anchors;
using WonderBuild.Core.Ipc;

namespace WonderBuild.Presentation.Architecture;

/// <summary>
/// Whether the disk moved on since a symbol map was read: the cheap check that lets a stamp skip asking the editor for
/// its files again. Only last-write times are compared; no file is opened.
/// </summary>
internal static class ArchDiskChanges
{
    /// <summary>A time this close before the read counts as after it: coarse file systems round to two seconds.</summary>
    internal static readonly TimeSpan Margin = TimeSpan.FromSeconds(2);

    /// <summary>
    /// True when one of <paramref name="relativeFiles"/> was written since <paramref name="readAtUtc"/>, or is not on
    /// disk under any root of <paramref name="map"/>. With null, every file of the map is checked, and every folder
    /// from a file up to its root: a folder's time moves when a file or folder is added, removed or renamed in it,
    /// which is how a file the map does not list yet is noticed.
    /// </summary>
    /// <param name="lastWriteUtc">When a file or folder was last written; null when it is not there.</param>
    public static bool AnySince(
        WorkspaceSymbolMapPayload map,
        IReadOnlyCollection<string>? relativeFiles,
        DateTime readAtUtc,
        Func<string, DateTime?> lastWriteUtc)
    {
        var roots = WorkspaceSymbolFormatter.NormalizeRoots(map.WorkspaceRoot, map.WorkspaceRoots);
        if (roots.Count == 0) return true;

        DateTime changedFrom = readAtUtc - Margin;
        var folders = relativeFiles == null ? new HashSet<string>(StringComparer.OrdinalIgnoreCase) : null;
        IEnumerable<string> files = relativeFiles ?? map.Outlines.Select(o => o.FilePath);
        foreach (string file in files)
        {
            string relative = ArchSymbolUtilities.NormalizeRelativePath(file, roots);
            if (relative.Length == 0) continue;

            var (root, written) = OnDisk(roots, relative, lastWriteUtc);
            if (root == null || written >= changedFrom) return true;
            if (folders != null) AddFoldersUpToRoot(folders, root, relative);
        }

        return folders != null && folders.Any(folder => lastWriteUtc(folder) is not { } written || written >= changedFrom);
    }

    /// <summary>
    /// The latest time one of <paramref name="relativeFiles"/> was written after <paramref name="readAtUtc"/>; null
    /// when none was. For what is shown, not what is stamped, so it is strict where <see cref="AnySince"/> is
    /// cautious: no margin, and a file that is not there is not a write (the map shows it missing already).
    /// </summary>
    public static DateTime? LatestWriteAfter(
        WorkspaceSymbolMapPayload map,
        IEnumerable<string> relativeFiles,
        DateTime readAtUtc,
        Func<string, DateTime?> lastWriteUtc)
    {
        var roots = WorkspaceSymbolFormatter.NormalizeRoots(map.WorkspaceRoot, map.WorkspaceRoots);
        DateTime? latest = null;
        foreach (string file in relativeFiles)
        {
            string relative = ArchSymbolUtilities.NormalizeRelativePath(file, roots);
            if (relative.Length == 0) continue;
            if (OnDisk(roots, relative, lastWriteUtc).Written is { } written && written > readAtUtc && !(written <= latest)) latest = written;
        }
        return latest;
    }

    /// <summary>The first root that holds the file, as the stamp reads it (ArchAnchorFactory.ReadFileTextCached), and its time.</summary>
    private static (string? Root, DateTime? Written) OnDisk(IReadOnlyList<string> roots, string relative, Func<string, DateTime?> lastWriteUtc)
    {
        foreach (string root in roots)
        {
            if (lastWriteUtc(root + relative) is { } written) return (root, written);
        }
        return (null, null);
    }

    /// <summary>The root (without its trailing slash) and every folder between it and the file.</summary>
    private static void AddFoldersUpToRoot(HashSet<string> folders, string root, string relative)
    {
        folders.Add(root.TrimEnd('/'));
        for (int slash = relative.LastIndexOf('/'); slash > 0; slash = relative.LastIndexOf('/', slash - 1))
        {
            // A folder already listed brought its parents with it.
            if (!folders.Add(root + relative[..slash])) return;
        }
    }

    /// <summary>The last write of a file or folder on disk (UTC); null when it is not there or cannot be read.</summary>
    public static DateTime? LastWriteOnDisk(string path)
    {
        try
        {
            // Answers for folders too; a path that is not there comes back as the year 1601.
            DateTime written = File.GetLastWriteTimeUtc(path);
            return written.Year <= 1601 ? null : written;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }
}
