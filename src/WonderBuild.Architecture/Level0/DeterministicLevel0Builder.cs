using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using WonderBuild.Contracts.Workspace;
using WonderBuild.Core.Ipc;

using WonderBuild.Architecture.Anchors;
using WonderBuild.Architecture.Level1;
namespace WonderBuild.Architecture.Level0;

/// <summary>
/// Deterministic, zero-token Level 0 subsystem topology builder and zero-token structural Classes &amp; Files drill-down
/// builder grounded in <see cref="WorkspaceSymbolMapPayload"/> and project markers.
/// </summary>
public sealed partial class DeterministicLevel0Builder
{
    public const double SharedFoundationContractRatioThreshold = 0.75;
    public const double SharedFoundationFanInThreshold = 0.50;
    public const int SharedFoundationMaxFanOut = 1;
    public const double TestFixtureFileRatioThreshold = 0.70;
    public const double NewRootColumnOffsetPx = 64.0;
    public const double DefaultNewRootRowSpacingPx = 220.0;

    private static readonly string[] ProjectMarkers =
    [
        "*.csproj", "*.fsproj", "*.vbproj",
        "package.json", "tsconfig.json", "deno.json",
        "project.godot",
        "pyproject.toml", "setup.py", "requirements.txt", "Pipfile",
        "Cargo.toml",
        "go.mod",
        "CMakeLists.txt", "compile_commands.json", "Makefile",
        "pom.xml", "build.gradle", "build.gradle.kts",
        "Package.swift", "Gemfile", "composer.json"
    ];

    private static readonly HashSet<string> MonorepoContainerFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        "src", "source", "packages", "apps", "libs", "modules", "projects", "services", "plugins", "tests", "test"
    };

    private static readonly string[] BuildOrAnalyzerTokens =
    [
        "BuildTasks", "SourceGenerators", "SourceGenerator", "Analyzers", "Analyzer"
    ];

    private static readonly string[] FoundationLeafNames =
    [
        "Contracts", "Abstractions", "Primitives", "Shared", "Common"
    ];

    private static readonly string[] TestRootSuffixes =
    [
        ".Tests", ".Test", ".Specs", ".Spec", ".Benchmarks", ".Benchmark", ".Conformance"
    ];

    private static readonly HashSet<string> ProjectMarkerFileNames = new(
        ProjectMarkers.Where(m => !m.StartsWith("*.", StringComparison.Ordinal)),
        StringComparer.OrdinalIgnoreCase);

    private static readonly string[] ProjectMarkerExtensions = ProjectMarkers
        .Where(m => m.StartsWith("*.", StringComparison.Ordinal))
        .Select(m => m[1..])
        .ToArray();

    private readonly Func<string, string?, string>? _projectRootResolver;
    private readonly IProjectMarkerProbe _markerProbe;
    private readonly ArchProjectVisibility.IProjectFiles _projectFiles;

    public DeterministicLevel0Builder(Func<string, string?, string>? projectRootResolver = null)
        : this(projectRootResolver, FileSystemProjectMarkerProbe.Instance)
    {
    }

    /// <summary>
    /// Test seam: <paramref name="markerProbe"/> answers the file-system questions of project-root discovery, and
    /// <paramref name="projectFiles"/> those of which project can use which (<see cref="ArchProjectVisibility"/>).
    /// </summary>
    internal DeterministicLevel0Builder(Func<string, string?, string>? projectRootResolver, IProjectMarkerProbe markerProbe,
        ArchProjectVisibility.IProjectFiles? projectFiles = null)
    {
        _projectRootResolver = projectRootResolver;
        _markerProbe = markerProbe ?? throw new ArgumentNullException(nameof(markerProbe));
        _projectFiles = projectFiles ?? ArchProjectVisibility.FileSystem.Instance;
    }

    /// <summary>The file-system questions of project-root discovery, asked at most once per directory per build.</summary>
    internal interface IProjectMarkerProbe
    {
        /// <summary>True when the workspace root exists (asked once per build).</summary>
        bool DirectoryExists(string fullPath);

        /// <summary>True when <paramref name="fullDirectory"/> directly holds a project marker file.</summary>
        bool HasProjectMarker(string fullDirectory);
    }

    /// <summary>One directory enumeration per probed folder instead of one existence check per marker name.</summary>
    internal sealed class FileSystemProjectMarkerProbe : IProjectMarkerProbe
    {
        public static FileSystemProjectMarkerProbe Instance { get; } = new();

        public bool DirectoryExists(string fullPath) => Directory.Exists(fullPath);

        public bool HasProjectMarker(string fullDirectory)
        {
            try
            {
                foreach (var file in Directory.EnumerateFiles(fullDirectory))
                {
                    if (IsProjectMarkerFileName(Path.GetFileName(file))) return true;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                // Missing or unreadable folder: no marker.
            }
            return false;
        }
    }

    /// <summary>
    /// Whether a subsystem this symbol map has no files of is kept, by how much the map can tell:
    /// a mapped flow always is (paid work: its steps show Broken anchors if the code is gone);
    /// on a map that holds fewer outlines than the files the editor found (cut at its file cap, or files not outlined),
    /// so a missing project may still be there, everything the user put on it is kept: a pin or avoid rule naming it,
    /// a name or tier they set, a note or a map focus;
    /// on a map that does not say how many files it found, a pin or avoid rule naming it is (the user can remove those);
    /// on a complete map the project is gone, and so is what named it.
    /// </summary>
    private static bool KeptWithoutFiles(ArchSubsystemNode subsystem, IReadOnlySet<string> referencedIds, bool? mapComplete) =>
        subsystem.Level1Graph != null
        || (mapComplete != true && referencedIds.Contains(subsystem.Id))
        || (mapComplete == false && (subsystem.IsUserPinned
                                     || !string.IsNullOrWhiteSpace(subsystem.InvariantNote)
                                     || !string.IsNullOrWhiteSpace(subsystem.MapFocus)));

    /// <summary>
    /// Whether <paramref name="symbolMap"/> outlines every file the editor found: false when it holds fewer (cut, or files
    /// not outlined), null when the editor did not say how many it found.
    /// </summary>
    internal static bool? IsComplete(WorkspaceSymbolMapPayload symbolMap) =>
        symbolMap.MatchedFileCount is int found ? (symbolMap.Outlines?.Count ?? 0) >= found : null;

    /// <summary>The subsystem ids the record's pins (a room pin names its subsystem) and avoid rules name.</summary>
    private static HashSet<string> UserReferencedSubsystemIds(WorkspaceArchitectureRecord record)
    {
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string pin in record.SelectedNodeIds ?? Array.Empty<string>())
        {
            ids.Add(ArchRoomPins.TryParse(pin, out string roomSubsystem, out _) ? roomSubsystem : pin);
        }
        foreach (string rule in record.ForbiddenLevel0Edges ?? Array.Empty<string>())
        {
            int arrow = rule.IndexOf("->", StringComparison.Ordinal);
            if (arrow <= 0) continue;
            ids.Add(rule[..arrow]);
            ids.Add(rule[(arrow + 2)..]);
        }
        return ids;
    }

    internal static bool IsProjectMarkerFileName(string fileName)
    {
        if (string.IsNullOrEmpty(fileName)) return false;
        if (ProjectMarkerFileNames.Contains(fileName)) return true;
        foreach (var ext in ProjectMarkerExtensions)
        {
            if (fileName.Length > ext.Length && fileName.EndsWith(ext, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    /// <summary>
    /// Builds or deterministically refreshes the Level 0 subsystem graph for <paramref name="symbolMap"/>.
    /// Preserves <see cref="ArchSubsystemNode.IsUserPinned"/> metadata, <see cref="ArchSubsystemNode.Level1Graph"/>,
    /// <see cref="ArchSubsystemNode.SavedX"/>/<see cref="ArchSubsystemNode.SavedY"/>, and
    /// <see cref="WorkspaceArchitectureRecord.SubsystemGroups"/> (pruned to live Primary members).
    /// </summary>
    public WorkspaceArchitectureRecord Build(
        string workspaceKey,
        WorkspaceSymbolMapPayload symbolMap,
        WorkspaceArchitectureRecord? existing = null,
        IReadOnlyDictionary<string, IReadOnlyList<string>>? additionalFileReferences = null,
        string? headCommitSha = null,
        string? syncedBranch = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workspaceKey);
        ArgumentNullException.ThrowIfNull(symbolMap);

        var normalizedRoots = WorkspaceSymbolFormatter.NormalizeRoots(symbolMap.WorkspaceRoot, symbolMap.WorkspaceRoots);
        var resolvedByRoot = GroupFilesByProjectRoot(symbolMap.Outlines, symbolMap.WorkspaceRoot, normalizedRoots);

        // The first holder of an id: a map stored before ids were kept apart may hold one twice.
        var existingById = new Dictionary<string, ArchSubsystemNode>(StringComparer.OrdinalIgnoreCase);
        foreach (var known in existing?.Subsystems ?? Array.Empty<ArchSubsystemNode>()) existingById.TryAdd(known.Id, known);
        var existingByRoot = (existing?.Subsystems ?? Array.Empty<ArchSubsystemNode>())
            .Where(s => !string.IsNullOrWhiteSpace(s.RootPath))
            .GroupBy(s => s.RootPath, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        // Stable id + previous node per project root, resolved before membership so ties break on the final ids.
        var orderedRoots = resolvedByRoot.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase).ToList();
        var rootPathToId = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var prevByRoot = new Dictionary<string, ArchSubsystemNode?>(StringComparer.OrdinalIgnoreCase);
        // INVARIANT: one id per project root. Two folders can share a slug ("My App", "My_App"), so a root first keeps
        // the node the record has for it; then a new root takes the node of its slug id while no root has that id (a
        // renamed folder keeps its map), else a new id that counts up.
        var takenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var rootPath in orderedRoots)
        {
            if (!existingByRoot.TryGetValue(rootPath, out var byRoot) || !takenIds.Add(byRoot.Id)) continue;
            rootPathToId[rootPath] = byRoot.Id;
            prevByRoot[rootPath] = byRoot;
        }
        var reservedIds = new HashSet<string>(existingById.Keys, StringComparer.OrdinalIgnoreCase);
        foreach (var rootPath in orderedRoots)
        {
            if (rootPathToId.ContainsKey(rootPath)) continue;
            string slugId = ArchSymbolUtilities.CreateSlugId("sub", rootPath);
            ArchSubsystemNode? prev;
            string id;
            if (existingByRoot.TryGetValue(rootPath, out var sharedId))
            {
                // Its stored id is another root's now: it keeps its notes and position under a new id. The flow stored
                // under the shared id stays with the root that kept the id.
                prev = sharedId with { Level1Graph = null };
                id = ArchGraphIds.Unique(slugId, reservedIds);
            }
            else if (existingById.TryGetValue(slugId, out var bySlug) && takenIds.Add(bySlug.Id))
            {
                prev = bySlug;
                id = bySlug.Id;
            }
            else
            {
                prev = null;
                id = ArchGraphIds.Unique(slugId, reservedIds);
            }
            takenIds.Add(id);
            rootPathToId[rootPath] = id;
            prevByRoot[rootPath] = prev;
        }

        // Partition files with the same shared membership the evaluator, scope coverage and extraction use, so counts,
        // edges and tiers here can never disagree with ownership elsewhere (nested and root-level projects included).
        var (filesByRoot, membership) = PartitionFilesByRoot(resolvedByRoot, orderedRoots, rootPathToId);

        // Effective TestSuite set (a user-pinned tier wins over the computed one), matching the tiers the evaluator reads.
        var testRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (rootPath, files) in filesByRoot)
        {
            var prev = prevByRoot[rootPath];
            bool isTest = prev is { IsUserPinned: true }
                ? prev.Tier == ArchSubsystemTier.TestSuite
                : IsTestSuiteRoot(rootPath, files);
            if (isTest)
            {
                testRoots.Add(rootPath);
            }
        }

        // TestSuite roots own their files but take no part in Level 0 reference topology (see ArchSubsystemMembership).
        var topologyFiles = filesByRoot
            .Where(kvp => !testRoots.Contains(kvp.Key))
            .ToDictionary(kvp => kvp.Key, kvp => kvp.Value, StringComparer.OrdinalIgnoreCase);

        var typeOwners = BuildTypeOwnershipIndex(topologyFiles);
        var rootStats = ComputeRootMetrics(filesByRoot);
        // A type name used where its project cannot be referenced (no <ProjectReference> path) is another type of that name.
        var visibility = ArchProjectVisibility.From(
            topologyFiles.Keys,
            normalizedRoots.Select(r => r.TrimEnd('/')).Where(r => r.Length > 0),
            _projectFiles);
        var rawEdges = ComputeCrossRootEdges(topologyFiles, typeOwners, additionalFileReferences, visibility);

        var nonTestRoots = filesByRoot.Keys.Where(r => !testRoots.Contains(r)).ToList();
        var tiers = ClassifyTiers(filesByRoot, rootStats, rawEdges, testRoots, nonTestRoots);

        bool hasExistingLayout = existing?.Subsystems.Any(s => s.SavedX.HasValue && s.SavedY.HasValue) == true;
        double spawnX = ComputeNewColumnX(existing?.Subsystems);
        double spawnY = ComputeNewColumnStartY(existing?.Subsystems);
        int newRootIndex = 0;

        var subsystems = new List<ArchSubsystemNode>();

        foreach (var rootPath in orderedRoots)
        {
            var files = filesByRoot[rootPath];
            string id = rootPathToId[rootPath];
            var prev = prevByRoot[rootPath];
            var metrics = rootStats[rootPath];
            var computedTier = tiers[rootPath];
            string folderPattern = FolderPatternFor(rootPath);

            double? savedX = prev?.SavedX;
            double? savedY = prev?.SavedY;
            if (prev == null && hasExistingLayout)
            {
                savedX = spawnX;
                savedY = spawnY + (newRootIndex * DefaultNewRootRowSpacingPx);
                newRootIndex++;
            }

            string defaultTitle = DeriveDisplayTitle(rootPath);
            string defaultSummary = DeriveSummary(computedTier, files.Count, metrics.TopLevelTypeCount, metrics.ContractSymbolRatio);

            subsystems.Add(new ArchSubsystemNode(
                Id: id,
                Title: prev is { IsUserPinned: true } ? prev.Title : defaultTitle,
                Summary: prev is { IsUserPinned: true } && !string.IsNullOrWhiteSpace(prev.Summary) ? prev.Summary : defaultSummary,
                FolderPatterns: new[] { folderPattern },
                RootPath: rootPath,
                Tier: prev is { IsUserPinned: true } ? prev.Tier : computedTier,
                FileCount: files.Count,
                ContractSymbolRatio: Math.Round(metrics.ContractSymbolRatio, 3),
                InvariantNote: prev?.InvariantNote,
                IsUserPinned: prev?.IsUserPinned ?? false,
                SavedX: savedX,
                SavedY: savedY,
                Level1Graph: prev?.Level1Graph,
                MapFocus: prev?.MapFocus));
        }

        bool keptWithoutFiles = false;
        if (existing?.Subsystems != null)
        {
            // A subsystem this symbol map has none of the files of (an editor still indexing, a file cap, a folder not
            // open, or a project really gone) is kept, with no file count, while it holds the user's work and the map
            // cannot show it is gone (KeptWithoutFiles): dropping it would drop that work for good, since the pins and
            // avoid rules naming it are pruned below.
            var builtIds = new HashSet<string>(subsystems.Select(s => s.Id), StringComparer.OrdinalIgnoreCase);
            var userWork = UserReferencedSubsystemIds(existing);
            bool? mapComplete = IsComplete(symbolMap);
            foreach (var mapped in existing.Subsystems.Where(s => !builtIds.Contains(s.Id) && KeptWithoutFiles(s, userWork, mapComplete)))
            {
                subsystems.Add(mapped with { FileCount = 0 });
                keptWithoutFiles = true;
            }
        }

        // INVARIANT: Level 0 dependencies are what the code references now; every one is allowed unless an avoid rule
        // names it. There is no approved snapshot to drift from: the tab reports a dependency a refresh adds instead
        // (ArchNewDependencies).
        var validSubsystemIds = new HashSet<string>(subsystems.Select(s => s.Id), StringComparer.OrdinalIgnoreCase);
        var existingEdgeLookup = (existing?.SubsystemEdges ?? Array.Empty<ArchSubsystemEdge>())
            .GroupBy(e => $"{e.SourceId}->{e.TargetId}", StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var edges = new List<ArchSubsystemEdge>();
        var builtEdgeKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var (pair, contracts) in rawEdges.OrderBy(kvp => $"{kvp.Key.Source}->{kvp.Key.Target}", StringComparer.OrdinalIgnoreCase))
        {
            if (!rootPathToId.TryGetValue(pair.Source, out var srcId) || !rootPathToId.TryGetValue(pair.Target, out var tgtId)) continue;
            string edgeKey = $"{srcId}->{tgtId}";
            if (!builtEdgeKeys.Add(edgeKey)) continue;

            existingEdgeLookup.TryGetValue(edgeKey, out var prevEdge);
            edges.Add(new ArchSubsystemEdge(
                Id: prevEdge?.Id ?? $"edge:{srcId}->{tgtId}",
                SourceId: srcId,
                TargetId: tgtId,
                ReferenceCount: contracts.TotalReferences,
                ReferencedContracts: contracts.TypeNames.OrderBy(n => n, StringComparer.Ordinal).Take(12).ToList()));
        }

        // Pins of projects, steps or rooms that are gone go.
        var prunedSelectedNodeIds = ArchRoomPins.Prune(subsystems, existing?.SelectedNodeIds);

        // A pair an avoid rule names is never drawn as a plain edge: the evaluator reports it as a hint instead. Rules whose
        // subsystems are gone are dropped.
        var forbidden = ArchForbiddenEdges.KeysOf(existing);
        if (forbidden.Count > 0)
        {
            edges.RemoveAll(e => forbidden.Contains(ArchForbiddenEdges.Key(e.SourceId, e.TargetId)));
        }
        var keptForbidden = (existing?.ForbiddenLevel0Edges ?? Array.Empty<string>())
            .Where(k =>
            {
                int arrow = k.IndexOf("->", StringComparison.Ordinal);
                return arrow > 0 && validSubsystemIds.Contains(k[..arrow]) && validSubsystemIds.Contains(k[(arrow + 2)..]);
            })
            .ToList();

        var record = new WorkspaceArchitectureRecord(
            WorkspaceKey: workspaceKey,
            WorkspaceRoot: symbolMap.WorkspaceRoot ?? existing?.WorkspaceRoot,
            Subsystems: subsystems,
            SubsystemEdges: edges,
            SelectedNodeIds: prunedSelectedNodeIds,
            NodeScopeMode: existing?.NodeScopeMode ?? ArchNodeScopeMode.Seeded,
            // Level 0's own sync stamp: deterministic Level 0 legitimately re-syncs to HEAD on every refresh. Branch and
            // history notices read each ArchLevel1Graph's own SyncedBranch/SyncedCommitSha, never these.
            LastSyncedCommitSha: headCommitSha ?? existing?.LastSyncedCommitSha,
            UpdatedAtUtc: DateTime.UtcNow,
            SchemaVersion: 1,
            SyncedBranch: syncedBranch ?? existing?.SyncedBranch,
            ForbiddenLevel0Edges: keptForbidden,
            // Groups are an overlay: members that are gone or no longer Primary leave, groups under two members go,
            // and new subsystems stay ungrouped until Auto-group or Refine Subsystems places them.
            SubsystemGroups: ArchSubsystemGrouping.PreserveOnRefresh(existing?.SubsystemGroups, subsystems));

        // The partition above has the record's file-owning subsystems (same ids and patterns)
        // over every file of the map: the evaluator, scope coverage and extraction of this refresh reuse it. Not when a
        // mapped subsystem was kept without files (the editor still indexing): the partition does not know it, so a
        // file in its folder would resolve to another owner. Membership is then built from the record on first use.
        if (!keptWithoutFiles) ArchSubsystemMembership.Prime(record, symbolMap, membership);
        return record;
    }
}
