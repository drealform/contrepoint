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
    private sealed record RootMetrics(int TopLevelTypeCount, int ContractTypeCount)
    {
        public double ContractSymbolRatio => TopLevelTypeCount == 0 ? 0.0 : (double)ContractTypeCount / TopLevelTypeCount;
    }

    private sealed class EdgeAccumulator
    {
        public int TotalReferences { get; set; }
        public HashSet<string> TypeNames { get; } = new(StringComparer.Ordinal);
    }

    private static Dictionary<string, HashSet<string>> BuildTypeOwnershipIndex(
        Dictionary<string, List<(string RelPath, FileSymbolOutline Outline)>> filesByRoot)
    {
        var index = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var (root, files) in filesByRoot)
        {
            foreach (var (_, outline) in files)
            {
                foreach (var typeSym in ArchSymbolUtilities.EnumerateTopLevelTypes(outline.Symbols))
                {
                    string typeName = ArchSymbolUtilities.StripSignatureParameters(typeSym.Name);
                    if (typeName.Length < 2) continue;

                    if (!index.TryGetValue(typeName, out var roots))
                    {
                        roots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        index[typeName] = roots;
                    }
                    roots.Add(root);
                }
            }
        }
        return index;
    }

    private static Dictionary<string, RootMetrics> ComputeRootMetrics(
        Dictionary<string, List<(string RelPath, FileSymbolOutline Outline)>> filesByRoot)
    {
        var result = new Dictionary<string, RootMetrics>(StringComparer.OrdinalIgnoreCase);
        foreach (var (root, files) in filesByRoot)
        {
            int totalTypes = 0;
            int contractTypes = 0;
            foreach (var (_, outline) in files)
            {
                if (outline.IsGenerated) continue;
                foreach (var typeSym in ArchSymbolUtilities.EnumerateTopLevelTypes(outline.Symbols))
                {
                    totalTypes++;
                    if (ArchSymbolUtilities.IsContractOrDtoType(typeSym))
                    {
                        contractTypes++;
                    }
                }
            }
            result[root] = new RootMetrics(totalTypes, contractTypes);
        }
        return result;
    }

    private static Dictionary<(string Source, string Target), EdgeAccumulator> ComputeCrossRootEdges(
        Dictionary<string, List<(string RelPath, FileSymbolOutline Outline)>> filesByRoot,
        Dictionary<string, HashSet<string>> typeOwners,
        IReadOnlyDictionary<string, IReadOnlyList<string>>? additionalFileReferences,
        ArchProjectVisibility visibility)
    {
        var edges = new Dictionary<(string Source, string Target), EdgeAccumulator>();

        foreach (var (sourceRoot, files) in filesByRoot)
        {
            foreach (var (relPath, outline) in files)
            {
                var tokens = ArchSymbolUtilities.ExtractReferencedIdentifiers(outline);
                if (additionalFileReferences != null &&
                    additionalFileReferences.TryGetValue(relPath, out var extraRefs))
                {
                    foreach (var r in extraRefs)
                    {
                        if (!string.IsNullOrWhiteSpace(r)) tokens.Add(r.Trim());
                    }
                }

                foreach (var token in tokens)
                {
                    if (!typeOwners.TryGetValue(token, out var owners) || owners.Count != 1) continue;
                    string targetRoot = owners.First();
                    if (string.Equals(sourceRoot, targetRoot, StringComparison.OrdinalIgnoreCase)) continue;
                    if (!visibility.CanSee(sourceRoot, targetRoot)) continue;

                    var key = (sourceRoot, targetRoot);
                    if (!edges.TryGetValue(key, out var acc))
                    {
                        acc = new EdgeAccumulator();
                        edges[key] = acc;
                    }

                    acc.TotalReferences++;
                    acc.TypeNames.Add(token);
                }
            }
        }

        return edges;
    }

    private static bool IsTestSuiteRoot(string rootPath, List<(string RelPath, FileSymbolOutline Outline)> files)
    {
        if (rootPath.StartsWith("tests/", StringComparison.OrdinalIgnoreCase) ||
            rootPath.StartsWith("test/", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(rootPath, "tests", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(rootPath, "test", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        string leaf = DeriveLeafName(rootPath);
        foreach (var suffix in TestRootSuffixes)
        {
            if (leaf.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        if (files.Count == 0) return false;
        int fixtureFiles = files.Count(f => IsTestFixtureFileName(Path.GetFileName(f.RelPath)));
        return (double)fixtureFiles / files.Count > TestFixtureFileRatioThreshold;
    }

    private static bool IsTestFixtureFileName(string fileName)
    {
        string stem = Path.GetFileNameWithoutExtension(fileName);
        return stem.EndsWith("Tests", StringComparison.OrdinalIgnoreCase) ||
               stem.EndsWith("Test", StringComparison.OrdinalIgnoreCase) ||
               stem.EndsWith(".test", StringComparison.OrdinalIgnoreCase) ||
               stem.EndsWith(".spec", StringComparison.OrdinalIgnoreCase) ||
               stem.EndsWith("Specs", StringComparison.OrdinalIgnoreCase) ||
               stem.EndsWith("Benchmarks", StringComparison.OrdinalIgnoreCase);
    }

    private static Dictionary<string, ArchSubsystemTier> ClassifyTiers(
        Dictionary<string, List<(string RelPath, FileSymbolOutline Outline)>> filesByRoot,
        Dictionary<string, RootMetrics> rootStats,
        Dictionary<(string Source, string Target), EdgeAccumulator> rawEdges,
        HashSet<string> testRoots,
        List<string> nonTestRoots)
    {
        var tiers = new Dictionary<string, ArchSubsystemTier>(StringComparer.OrdinalIgnoreCase);
        foreach (var testRoot in testRoots)
        {
            tiers[testRoot] = ArchSubsystemTier.TestSuite;
        }

        // First mark zero-runtime build/analyzer roots
        var buildRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in nonTestRoots)
        {
            string leaf = DeriveLeafName(root);
            if (BuildOrAnalyzerTokens.Any(t => leaf.Contains(t, StringComparison.OrdinalIgnoreCase)))
            {
                tiers[root] = ArchSubsystemTier.SharedFoundation;
                buildRoots.Add(root);
            }
        }

        // Compute fan-in / fan-out among runtime non-test roots
        var runtimeRoots = nonTestRoots.Where(r => !buildRoots.Contains(r)).ToList();
        var runtimeSet = new HashSet<string>(runtimeRoots, StringComparer.OrdinalIgnoreCase);

        var fanIn = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var fanOut = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in runtimeRoots)
        {
            fanIn[root] = 0;
            fanOut[root] = 0;
        }

        foreach (var (source, target) in rawEdges.Keys)
        {
            if (!runtimeSet.Contains(source) || !runtimeSet.Contains(target)) continue;
            fanOut[source]++;
            fanIn[target]++;
        }

        int otherRuntimeCount = Math.Max(0, runtimeRoots.Count - 1);
        foreach (var root in runtimeRoots)
        {
            var stats = rootStats[root];
            string leaf = DeriveLeafName(root);
            double fanInRatio = otherRuntimeCount > 0 ? (double)fanIn[root] / otherRuntimeCount : 0.0;

            bool highFanIn = otherRuntimeCount >= 2 && fanInRatio >= SharedFoundationFanInThreshold;
            bool lowFanOut = fanOut[root] <= SharedFoundationMaxFanOut;
            bool contractHeavy = stats.TopLevelTypeCount > 0 && stats.ContractSymbolRatio >= SharedFoundationContractRatioThreshold;
            bool foundationName = IsFoundationLeafName(leaf);

            tiers[root] = highFanIn && lowFanOut && (contractHeavy || foundationName)
                ? ArchSubsystemTier.SharedFoundation
                : ArchSubsystemTier.Primary;
        }

        return tiers;
    }

    private static bool IsFoundationLeafName(string leaf)
    {
        foreach (var token in FoundationLeafNames)
        {
            if (string.Equals(leaf, token, StringComparison.OrdinalIgnoreCase) ||
                leaf.EndsWith("." + token, StringComparison.OrdinalIgnoreCase) ||
                leaf.EndsWith("-" + token, StringComparison.OrdinalIgnoreCase) ||
                leaf.EndsWith("_" + token, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    private static string DeriveLeafName(string rootPath)
    {
        int slash = rootPath.LastIndexOf('/');
        return slash >= 0 ? rootPath[(slash + 1)..] : rootPath;
    }

    private static string DeriveDisplayTitle(string rootPath)
    {
        if (rootPath == ".") return "Workspace Root";
        return DeriveLeafName(rootPath);
    }

    private static string DeriveSummary(ArchSubsystemTier tier, int fileCount, int typeCount, double contractRatio)
    {
        string role = tier switch
        {
            ArchSubsystemTier.SharedFoundation => "Shared foundation contracts & tooling",
            ArchSubsystemTier.TestSuite => "Automated test suite",
            _ => contractRatio >= 0.65 ? "Contracts & domain abstractions" : "Domain & runtime subsystem"
        };
        return $"{role} · {fileCount} files · {typeCount} types";
    }

    /// <summary>
    /// Where a card the map has no position for yet goes on Level 0: the top of a new column right of the placed cards
    /// (the next ones go <see cref="DefaultNewRootRowSpacingPx"/> lower). New projects and the plan's ghost cards use it.
    /// </summary>
    public static (double X, double Y) NewRootSpawnPoint(IReadOnlyList<ArchSubsystemNode>? existing) =>
        (ComputeNewColumnX(existing), ComputeNewColumnStartY(existing));

    private static double ComputeNewColumnX(IReadOnlyList<ArchSubsystemNode>? existing)
    {
        if (existing == null || existing.Count == 0) return 0.0;
        double maxRight = double.MinValue;
        const double DefaultCardWidth = 340.0;
        foreach (var node in existing)
        {
            if (node.SavedX.HasValue)
            {
                maxRight = Math.Max(maxRight, node.SavedX.Value + DefaultCardWidth);
            }
        }

        return maxRight == double.MinValue ? 0.0 : Math.Round(maxRight + NewRootColumnOffsetPx, 1);
    }

    private static double ComputeNewColumnStartY(IReadOnlyList<ArchSubsystemNode>? existing)
    {
        if (existing == null || existing.Count == 0) return 90.0;
        double minY = double.MaxValue;
        foreach (var node in existing)
        {
            if (node.SavedY.HasValue)
            {
                minY = Math.Min(minY, node.SavedY.Value);
            }
        }

        return minY == double.MaxValue ? 90.0 : Math.Round(minY, 1);
    }
}
