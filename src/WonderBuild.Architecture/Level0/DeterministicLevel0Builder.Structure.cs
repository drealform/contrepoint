using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using WonderBuild.Contracts.Workspace;
using WonderBuild.Core.Ipc;

using WonderBuild.Architecture.Anchors;
namespace WonderBuild.Architecture.Level0;

public sealed partial class DeterministicLevel0Builder
{
    /// <summary>
    /// Zero-token structural Classes &amp; Files drill-down for a subsystem (for the <c>Classes &amp; Files (0 tok)</c> button).
    /// <paramref name="membership"/> (e.g. <see cref="ArchSubsystemMembership.For"/>) keeps files of nested or root-level
    /// projects from being listed twice.
    /// </summary>
    public ArchStructuralSubsystemView BuildStructuralView(
        ArchSubsystemNode subsystem,
        WorkspaceSymbolMapPayload symbolMap,
        ArchSubsystemMembership membership)
    {
        ArgumentNullException.ThrowIfNull(subsystem);
        ArgumentNullException.ThrowIfNull(symbolMap);
        ArgumentNullException.ThrowIfNull(membership);

        var normalizedRoots = WorkspaceSymbolFormatter.NormalizeRoots(symbolMap.WorkspaceRoot, symbolMap.WorkspaceRoots);
        var matcher = ArchSubsystemMembership.FileFilterFor(subsystem, membership);

        var matchedFiles = new List<(string RelPath, FileSymbolOutline Outline)>();
        foreach (var outline in symbolMap.Outlines)
        {
            string relPath = ArchSymbolUtilities.NormalizeRelativePath(outline.FilePath, normalizedRoots);
            if (relPath.Length > 0 && matcher(relPath))
            {
                matchedFiles.Add((relPath, outline));
            }
        }

        matchedFiles.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.RelPath, b.RelPath));
        var references = ArchFileReferenceGraph.From(matchedFiles);

        var fileNodes = new List<ArchStructuralFileNode>(matchedFiles.Count);
        var fileEdges = new List<ArchStructuralFileEdge>();

        foreach (var (relPath, outline) in matchedFiles)
        {
            var types = new List<ArchStructuralSymbol>();
            foreach (var typeSym in ArchSymbolUtilities.EnumerateTopLevelTypes(outline.Symbols))
            {
                var members = (typeSym.Children ?? Array.Empty<OutlineSymbol>())
                    .Select(c => c.Name)
                    .ToList();
                types.Add(new ArchStructuralSymbol(
                    Name: typeSym.Name,
                    Kind: typeSym.Kind,
                    StartLine: typeSym.StartLine,
                    EndLine: typeSym.EndLine,
                    Members: members));
            }

            var targets = references.TargetsOf(relPath);
            var referencedFiles = targets.Keys.ToList();
            fileNodes.Add(new ArchStructuralFileNode(relPath, types, referencedFiles));

            foreach (var (targetFile, referencedTypes) in targets)
            {
                fileEdges.Add(new ArchStructuralFileEdge(
                    SourceFile: relPath,
                    TargetFile: targetFile,
                    ReferencedTypes: referencedTypes));
            }
        }

        return new ArchStructuralSubsystemView(subsystem.Id, fileNodes, fileEdges);
    }

    /// <summary>The persisted folder pattern of a project root: <c>**</c> for the workspace root, else <c>root/**</c>.</summary>
    private static string FolderPatternFor(string rootPath) => rootPath == "." ? "**" : $"{rootPath}/**";

    /// <summary>
    /// Re-groups the resolver's files through <see cref="ArchSubsystemMembership"/> over the roots' folder patterns, so
    /// every file lands in the most specific root exactly as the evaluator will later see it. Every root keeps an entry.
    /// </summary>
    private static (Dictionary<string, List<(string RelPath, FileSymbolOutline Outline)>> Partition, ArchSubsystemMembership Membership) PartitionFilesByRoot(
        Dictionary<string, List<(string RelPath, FileSymbolOutline Outline)>> resolvedByRoot,
        IReadOnlyList<string> orderedRoots,
        IReadOnlyDictionary<string, string> rootPathToId)
    {
        var provisional = orderedRoots
            .Select(root => new ArchSubsystemNode(
                Id: rootPathToId[root],
                Title: root,
                Summary: string.Empty,
                FolderPatterns: new[] { FolderPatternFor(root) },
                RootPath: root))
            .ToList();
        var rootById = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in orderedRoots)
        {
            rootById.TryAdd(rootPathToId[root], root);
        }

        var allFiles = resolvedByRoot.Values.SelectMany(list => list).ToList();
        var membership = ArchSubsystemMembership.Build(provisional, allFiles.Select(f => f.RelPath));

        var partition = new Dictionary<string, List<(string RelPath, FileSymbolOutline Outline)>>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in orderedRoots)
        {
            partition[root] = new List<(string, FileSymbolOutline)>();
        }

        foreach (var file in allFiles)
        {
            string? ownerId = membership.OwnerOf(file.RelPath);
            if (ownerId != null && rootById.TryGetValue(ownerId, out var root))
            {
                partition[root].Add(file);
            }
        }

        return (partition, membership);
    }

    /// <summary>
    /// Groups files by project root in three passes, with no file-system call in a per-file loop: (1) per file, the
    /// custom resolver's answer or the file's directory; (2) per distinct directory, the nearest folder with a project
    /// marker, walking up with a memo so every folder is probed at most once; (3) per file, that folder or the folder
    /// convention.
    /// </summary>
    private Dictionary<string, List<(string RelPath, FileSymbolOutline Outline)>> GroupFilesByProjectRoot(
        IReadOnlyList<FileSymbolOutline> outlines,
        string? workspaceRoot,
        IReadOnlyList<string> normalizedRoots)
    {
        // Asked once per root per build, not once per file. Longest root first, so the most specific root wins.
        var fullRoots = new List<string>();
        foreach (var root in normalizedRoots)
        {
            string trimmed = root.TrimEnd('/');
            if (trimmed.Length > 0 && _markerProbe.DirectoryExists(trimmed))
            {
                string full = NormalizeFullPath(trimmed);
                if (!fullRoots.Contains(full, StringComparer.OrdinalIgnoreCase)) fullRoots.Add(full);
            }
        }
        fullRoots.Sort((x, y) => y.Length.CompareTo(x.Length));
        // Files given as relative paths belong to the primary root.
        string? basePath = !string.IsNullOrWhiteSpace(workspaceRoot) ? workspaceRoot : normalizedRoots.Count > 0 ? normalizedRoots[0] : null;

        // Pass 1: per file, string work only.
        var entries = new List<(string RelPath, FileSymbolOutline Outline, string? Root, string? DirKey)>(outlines.Count);
        var dirKeyByRawDir = new Dictionary<string, (string? Key, string? Root)>(StringComparer.OrdinalIgnoreCase);
        var rootByDirKey = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var outline in outlines)
        {
            string relPath = ArchSymbolUtilities.NormalizeRelativePath(outline.FilePath, normalizedRoots);
            if (relPath.Length == 0) continue;

            if (_projectRootResolver != null)
            {
                string? custom = _projectRootResolver(relPath, workspaceRoot);
                if (!string.IsNullOrWhiteSpace(custom))
                {
                    entries.Add((relPath, outline, custom.Trim().Replace('\\', '/').Trim('/'), null));
                    continue;
                }
            }

            string? dirKey = null;
            if (fullRoots.Count > 0 && basePath != null)
            {
                var (key, owner) = DirectoryKeyOf(relPath, outline.FilePath, basePath, fullRoots, dirKeyByRawDir);
                dirKey = key;
                if (key != null && owner != null) rootByDirKey[key] = owner;
            }
            entries.Add((relPath, outline, null, dirKey));
        }

        // Pass 2: per distinct directory, memoized over every visited ancestor.
        var markerRootByDir = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var (dirKey, owner) in rootByDirKey)
        {
            ResolveMarkerRoot(dirKey, owner, markerRootByDir);
        }

        // Pass 3: per file, lookups only.
        var grouped = new Dictionary<string, List<(string RelPath, FileSymbolOutline Outline)>>(StringComparer.OrdinalIgnoreCase);
        var conventionByRelDir = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (relPath, outline, customRoot, dirKey) in entries)
        {
            string root = customRoot
                ?? (dirKey != null && markerRootByDir.TryGetValue(dirKey, out var markerRoot) ? markerRoot : null)
                ?? ConventionRootOf(relPath, conventionByRelDir);

            if (!grouped.TryGetValue(root, out var list))
            {
                list = new List<(string, FileSymbolOutline)>();
                grouped[root] = list;
            }
            list.Add((relPath, outline));
        }

        return grouped;
    }

    private static string NormalizeFullPath(string path) => Path.GetFullPath(path).Replace('\\', '/').TrimEnd('/');

    /// <summary>
    /// The normalized full directory of a file and the root containing it (string work only), memoized per raw
    /// directory. Longest matching root wins; roots are given longest first.
    /// </summary>
    private static (string? Key, string? Root) DirectoryKeyOf(
        string relativePath,
        string originalPath,
        string basePath,
        IReadOnlyList<string> fullRootsLongestFirst,
        Dictionary<string, (string? Key, string? Root)> dirKeyByRawDir)
    {
        string candidateFull = Path.IsPathRooted(originalPath)
            ? originalPath
            : Path.Combine(basePath, relativePath.Replace('/', Path.DirectorySeparatorChar));
        string? rawDir = Path.GetDirectoryName(candidateFull);
        if (string.IsNullOrEmpty(rawDir)) return (null, null);

        if (!dirKeyByRawDir.TryGetValue(rawDir, out var known))
        {
            string normalized = NormalizeFullPath(rawDir);
            // Only folders strictly inside a workspace root can be a project root of their own: a marker at the
            // root itself, or no marker at all, both resolve by folder convention.
            known = (null, null);
            foreach (var root in fullRootsLongestFirst)
            {
                if (normalized.StartsWith(root + "/", StringComparison.OrdinalIgnoreCase))
                {
                    known = (normalized, root);
                    break;
                }
            }
            dirKeyByRawDir[rawDir] = known;
        }
        return known;
    }

    /// <summary>
    /// The workspace-relative nearest folder (the directory itself or an ancestor strictly inside the workspace root)
    /// holding a project marker, or null. Every folder visited is memoized with the answer, so each is probed once.
    /// </summary>
    private string? ResolveMarkerRoot(string dirKey, string fullRoot, Dictionary<string, string?> memo)
    {
        var visited = new List<string>();
        string current = dirKey;
        string? result = null;
        string rootPrefix = fullRoot + "/";

        while (true)
        {
            if (memo.TryGetValue(current, out var known))
            {
                result = known;
                break;
            }

            if (!current.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
            {
                // Reached the workspace root (or left it): resolve by folder convention.
                break;
            }

            visited.Add(current);
            if (_markerProbe.HasProjectMarker(current))
            {
                result = current[rootPrefix.Length..];
                break;
            }

            int slash = current.LastIndexOf('/');
            if (slash <= 0) break;
            current = current[..slash];
        }

        foreach (var dir in visited)
        {
            memo[dir] = result;
        }
        return result;
    }

    private static string ConventionRootOf(string relativePath, Dictionary<string, string> conventionByRelDir)
    {
        int lastSlash = relativePath.LastIndexOf('/');
        string relDir = lastSlash > 0 ? relativePath[..lastSlash] : string.Empty;
        if (!conventionByRelDir.TryGetValue(relDir, out var root))
        {
            root = ResolveViaFolderConvention(relativePath);
            conventionByRelDir[relDir] = root;
        }
        return root;
    }

    private static string ResolveViaFolderConvention(string relativePath)
    {
        var parts = relativePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length <= 1) return ".";
        if (parts.Length >= 3 && MonorepoContainerFolders.Contains(parts[0]))
        {
            return $"{parts[0]}/{parts[1]}";
        }
        return parts[0];
    }
}
