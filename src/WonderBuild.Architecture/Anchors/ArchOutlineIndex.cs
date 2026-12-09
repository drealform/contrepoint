using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using WonderBuild.Core.Ipc;

namespace WonderBuild.Architecture.Anchors;

/// <summary>
/// A symbol map's outlines by workspace-relative path ('/'-separated, any case): the one lookup every reader of the
/// map uses, built once per map and dropped with it.
/// </summary>
public static class ArchOutlineIndex
{
    private static readonly Dictionary<string, FileSymbolOutline> Empty = new(StringComparer.OrdinalIgnoreCase);

    // Keyed by the map itself, held weakly: a map no longer used takes its index with it.
    private static readonly ConditionalWeakTable<WorkspaceSymbolMapPayload, Dictionary<string, FileSymbolOutline>> ByMap = new();

    /// <summary>The outlines of <paramref name="symbolMap"/> by relative path; empty without a map. Read only.</summary>
    public static IReadOnlyDictionary<string, FileSymbolOutline> For(WorkspaceSymbolMapPayload? symbolMap) =>
        symbolMap == null ? Empty : ByMap.GetValue(symbolMap, Build);

    /// <summary>
    /// INVARIANT: when two workspace roots hold the same relative path, the outline kept is the earlier root's, the one
    /// the file text is read from (<see cref="ArchAnchorFactory.ReadFileTextCached"/>), so an outline's line spans and
    /// the text they are applied to are the same file's. A path listed twice under one root keeps its first outline.
    /// </summary>
    private static Dictionary<string, FileSymbolOutline> Build(WorkspaceSymbolMapPayload symbolMap)
    {
        var index = new Dictionary<string, FileSymbolOutline>(StringComparer.OrdinalIgnoreCase);
        if (symbolMap.Outlines is not { Count: > 0 } outlines) return index;

        var roots = WorkspaceSymbolFormatter.NormalizeRoots(symbolMap.WorkspaceRoot, symbolMap.WorkspaceRoots);
        var rootOf = roots.Count > 1 ? new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase) : null;
        foreach (var outline in outlines)
        {
            string relative = ArchSymbolUtilities.NormalizeRelativePath(outline.FilePath, roots);
            if (relative.Length == 0) continue;
            if (rootOf == null)
            {
                index.TryAdd(relative, outline);
                continue;
            }

            int root = RootOf(outline.FilePath, roots);
            if (rootOf.TryGetValue(relative, out int held) && held <= root) continue;
            index[relative] = outline;
            rootOf[relative] = root;
        }
        return index;
    }

    /// <summary>Which root the path is under; past the last one when it names none (a path already relative).</summary>
    private static int RootOf(string filePath, IReadOnlyList<string> normalizedRoots)
    {
        string posix = filePath.Replace('\\', '/');
        for (int i = 0; i < normalizedRoots.Count; i++)
        {
            if (posix.StartsWith(normalizedRoots[i], StringComparison.OrdinalIgnoreCase)) return i;
        }
        return normalizedRoots.Count;
    }
}
