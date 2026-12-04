using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using WonderBuild.Architecture;
using WonderBuild.Architecture.Anchors;
using WonderBuild.Architecture.Runs;
using WonderBuild.Contracts.Workspace;
using WonderBuild.Core.Ipc;

namespace WonderBuild.Presentation.Services;

/// <summary>
/// The test a run's staged changes are marked with: is a target file outside the scope the user set? The scope is the
/// run's folder scope plus the folders of its pinned architecture subsystems (and of the subsystems owning pinned steps).
/// Attached files are never outside: the user chose them. Marking only: nothing is blocked.
/// </summary>
public static class OutOfScopeFilter
{
    /// <summary>The test, or null when the run has no scope (nothing is marked then).</summary>
    public static Func<string, bool>? Create(
        IReadOnlyList<string>? folderScopePatterns,
        ArchScopeSelection? archSelection,
        string? workspaceRoot,
        IEnumerable<string>? attachedFileNames)
    {
        var patterns = (folderScopePatterns ?? Array.Empty<string>())
            .Concat(ArchRunScopeBuilder.PinnedFolderPatterns(archSelection))
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (patterns.Count == 0) return null;

        var inScope = ScopePatterns.MatchAny(patterns);
        var roots = string.IsNullOrWhiteSpace(workspaceRoot) ? null : WorkspaceSymbolFormatter.NormalizeRoots(workspaceRoot, null);
        var attached = new HashSet<string>(
            (attachedFileNames ?? Array.Empty<string>()).Where(n => !string.IsNullOrWhiteSpace(n)).Select(Path.GetFileName)!,
            StringComparer.OrdinalIgnoreCase);

        return file =>
        {
            if (string.IsNullOrWhiteSpace(file)) return false;
            string rel = ArchSymbolUtilities.NormalizeRelativePath(file, roots);
            // A drive-rooted path the workspace root cannot make relative is left unmarked. A UNC or "/" path outside
            // the workspace loses its leading slashes and is marked: it is outside the scope too.
            if (rel.Length == 0 || Path.IsPathRooted(rel)) return false;
            if (attached.Contains(Path.GetFileName(rel))) return false;
            return !inScope(rel);
        };
    }
}
