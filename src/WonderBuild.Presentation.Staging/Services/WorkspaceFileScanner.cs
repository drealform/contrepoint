using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using WonderBuild.Core.Configuration;

namespace WonderBuild.Presentation.Staging.Services;

/// <summary>
/// Finds files with an exact name under a folder, off the calling thread. The name is compared literally ('*' and '?' are
/// ordinary characters), folders matched by <see cref="ScanFolderRules"/> or by the workspace's exclusion patterns and
/// linked folders are not entered, excluded files are not returned, and folders that cannot be read are passed over.
/// </summary>
public static class WorkspaceFileScanner
{
    private static readonly EnumerationOptions FolderOptions = new()
    {
        IgnoreInaccessible = true,
        AttributesToSkip = FileAttributes.ReparsePoint,
        RecurseSubdirectories = false
    };

    private static readonly EnumerationOptions FileOptions = new()
    {
        IgnoreInaccessible = true,
        AttributesToSkip = 0,
        RecurseSubdirectories = false
    };

    /// <param name="exclusions">The workspace's exclusion patterns (as used for the symbol outline), matched against
    /// workspace-relative POSIX paths; folders are matched with a trailing '/'.</param>
    public static Task<IReadOnlyList<string>> FindByNameAsync(string root, string fileName, IReadOnlyList<string>? exclusions = null, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);

        return Task.Run(() => FindByName(root, fileName, exclusions, ct), ct);
    }

    private static IReadOnlyList<string> FindByName(string root, string fileName, IReadOnlyList<string>? exclusions, CancellationToken ct)
    {
        var matches = new List<string>();
        if (!Directory.Exists(root)) return matches;

        bool IsExcluded(string fullPath, bool isFolder)
        {
            if (exclusions is not { Count: > 0 }) return false;
            string relative = Path.GetRelativePath(root, fullPath).Replace('\\', '/');
            return ExclusionPatternMatcher.IsExcluded(isFolder ? relative + "/" : relative, exclusions);
        }

        var pending = new Stack<DirectoryInfo>();
        pending.Push(new DirectoryInfo(root));
        while (pending.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var folder = pending.Pop();

            try
            {
                foreach (var file in folder.EnumerateFiles("*", FileOptions))
                {
                    if (string.Equals(file.Name, fileName, StringComparison.OrdinalIgnoreCase) && !IsExcluded(file.FullName, isFolder: false))
                    {
                        matches.Add(file.FullName);
                    }
                }

                foreach (var child in folder.EnumerateDirectories("*", FolderOptions))
                {
                    if (!ScanFolderRules.ShouldSkip(child) && !IsExcluded(child.FullName, isFolder: true)) pending.Push(child);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // A folder that vanished or cannot be read is passed over; the rest of the search goes on.
            }
        }

        return matches;
    }
}
