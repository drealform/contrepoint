using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using WonderBuild.Core.Ipc;

using WonderBuild.Architecture.Anchors;
using WonderBuild.Architecture.Level1;
namespace WonderBuild.Architecture.Level0;

/// <summary>
/// Which files of one project reference which (0 tok): a file references another when its outline names a top-level
/// type only that file declares, or its markup loads the one file of that name (a scene, script or resource by path). The Files view's edges (<see cref="DeterministicLevel0Builder.BuildStructuralView"/>),
/// the room signals (<see cref="ArchRoomSignals"/>) and the reference-ranked outline read it.
/// </summary>
public sealed class ArchFileReferenceGraph
{
    private static readonly IReadOnlyDictionary<string, IReadOnlyList<string>> NoTargets = new Dictionary<string, IReadOnlyList<string>>();

    private readonly Dictionary<string, IReadOnlyDictionary<string, IReadOnlyList<string>>> _outgoing;
    private readonly Dictionary<string, int> _inDegree;

    private ArchFileReferenceGraph(
        IReadOnlyList<string> files,
        Dictionary<string, IReadOnlyDictionary<string, IReadOnlyList<string>>> outgoing,
        Dictionary<string, int> inDegree)
    {
        Files = files;
        _outgoing = outgoing;
        _inDegree = inDegree;
    }

    /// <summary>The project's files, sorted.</summary>
    public IReadOnlyList<string> Files { get; }

    /// <summary>The files <paramref name="file"/> references, each with the type names it uses there (sorted).</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>> TargetsOf(string file) =>
        _outgoing.TryGetValue(file, out var targets) ? targets : NoTargets;

    public int OutDegree(string file) => TargetsOf(file).Count;

    public int InDegree(string file) => _inDegree.TryGetValue(file, out var n) ? n : 0;

    /// <summary>The reference graph of <paramref name="files"/> (workspace-relative paths with their outlines).</summary>
    public static ArchFileReferenceGraph From(IEnumerable<(string RelPath, FileSymbolOutline Outline)> files)
    {
        var sorted = files
            .GroupBy(f => f.RelPath, StringComparer.OrdinalIgnoreCase).Select(g => g.First())
            .OrderBy(f => f.RelPath, StringComparer.OrdinalIgnoreCase)
            .ToList();

        // Unambiguous top-level types to their declaring file.
        var typeToFiles = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var (relPath, outline) in sorted)
        {
            foreach (var typeSym in ArchSymbolUtilities.EnumerateTopLevelTypes(outline.Symbols))
            {
                string typeName = ArchSymbolUtilities.StripSignatureParameters(typeSym.Name);
                if (typeName.Length < 2) continue;
                if (!typeToFiles.TryGetValue(typeName, out var owners))
                {
                    owners = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    typeToFiles[typeName] = owners;
                }
                owners.Add(relPath);
            }
        }

        // File names to their files, for markup that loads a file by its path ("res://Scenes/SessionBarView.tscn"):
        // resolved within these files only, and only when one file has that name.
        var nameToFiles = sorted
            .GroupBy(f => Path.GetFileName(f.RelPath), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Select(f => f.RelPath).ToList(), StringComparer.OrdinalIgnoreCase);

        var outgoing = new Dictionary<string, IReadOnlyDictionary<string, IReadOnlyList<string>>>(StringComparer.OrdinalIgnoreCase);
        var inDegree = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var (relPath, outline) in sorted)
        {
            var refsByTarget = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (var token in ArchSymbolUtilities.ExtractReferencedIdentifiers(outline))
            {
                if (!typeToFiles.TryGetValue(token, out var owners) || owners.Count != 1) continue;
                string target = owners.First();
                if (string.Equals(target, relPath, StringComparison.OrdinalIgnoreCase)) continue;
                if (!refsByTarget.TryGetValue(target, out var list))
                {
                    list = new HashSet<string>(StringComparer.Ordinal);
                    refsByTarget[target] = list;
                }
                list.Add(token);
            }
            foreach (string fileName in ArchSymbolUtilities.ExtractReferencedFileNames(outline))
            {
                if (!nameToFiles.TryGetValue(fileName, out var named) || named.Count != 1) continue;
                string target = named[0];
                if (string.Equals(target, relPath, StringComparison.OrdinalIgnoreCase)) continue;
                if (!refsByTarget.TryGetValue(target, out var list))
                {
                    list = new HashSet<string>(StringComparer.Ordinal);
                    refsByTarget[target] = list;
                }
                list.Add(fileName);
            }

            var targets = new SortedDictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (var (target, types) in refsByTarget)
            {
                targets[target] = types.OrderBy(t => t, StringComparer.Ordinal).ToList();
                inDegree[target] = inDegree.TryGetValue(target, out var n) ? n + 1 : 1;
            }
            outgoing[relPath] = targets;
        }

        return new ArchFileReferenceGraph(sorted.Select(f => f.RelPath).ToList(), outgoing, inDegree);
    }
}
