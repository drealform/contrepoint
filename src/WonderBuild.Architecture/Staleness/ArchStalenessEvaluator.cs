using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WonderBuild.Contracts.Workspace;
using WonderBuild.Core.Ipc;
using WonderBuild.Core.Vcs;

using WonderBuild.Architecture.Anchors;
using WonderBuild.Architecture.Level0;
namespace WonderBuild.Architecture.Staleness;

/// <summary>
/// Staleness of one anchor. <see cref="RebaselinedAnchor"/> is set when the anchor's
/// <see cref="ArchAnchor.HashVersion"/> predates <see cref="ArchSymbolUtilities.CurrentHashVersion"/>: its hashes were
/// recomputed under the current rules (not compared), and a caller that persists the graph should store this anchor in
/// place of <see cref="Anchor"/>. It is null for a legacy anchor whose file text could not be read (the hashes are then
/// not trustworthy), so that anchor is re-baselined by a later pass that can read it. <see cref="IsUnsaved"/> is set when the anchor is <see cref="ArchNodeStaleness.Edited"/>
/// only because its file has unsaved edits in the editor (what is on disk is otherwise clean). <see cref="IsUncommitted"/>
/// is set when the anchor is <see cref="ArchNodeStaleness.Edited"/> on disk and its file has uncommitted changes in the
/// working tree (file-level: some of the change since the sync may already be committed).
/// </summary>
public sealed record ArchAnchorStalenessResult(
    ArchAnchor Anchor,
    ArchNodeStaleness Staleness,
    string? Reason = null,
    ArchAnchor? RebaselinedAnchor = null,
    bool IsUnsaved = false,
    bool IsUncommitted = false
);

/// <summary>
/// Staleness of one step. <see cref="IsUnsaved"/> is set when the step is <see cref="ArchNodeStaleness.Edited"/> and any
/// edited anchor's file has unsaved editor changes (<see cref="ArchAnchorStalenessResult.IsUnsaved"/>).
/// <see cref="IsUncommitted"/> is set when the step is Edited, not <see cref="IsUnsaved"/>, and any edited anchor is
/// uncommitted (<see cref="ArchAnchorStalenessResult.IsUncommitted"/>): some of the edit is still work in progress.
/// </summary>
public sealed record ArchStepStalenessResult(
    string StepId,
    ArchNodeStaleness Staleness,
    IReadOnlyList<ArchAnchorStalenessResult> Anchors,
    bool IsUnsaved = false,
    bool IsUncommitted = false
);

/// <summary>
/// Staleness of one subsystem. <see cref="IsBranchMismatch"/> and <see cref="IsHistoryRewritten"/> describe its Level 1
/// graph's own sync stamp (<see cref="ArchLevel1Graph.SyncedBranch"/> / <see cref="ArchLevel1Graph.SyncedCommitSha"/>).
/// Coverage is separate from staleness: <see cref="UnmappedFiles"/> are files added since the flow was mapped (they make
/// it Drifted), while <see cref="UncoveredFiles"/> are all owned files no step anchors, including files the extraction
/// saw and left out (they never make it stale). Both are empty for a subsystem without a flow.
/// </summary>
public sealed record ArchSubsystemStalenessResult(
    string SubsystemId,
    ArchNodeStaleness OverallStaleness,
    int BrokenStepCount,
    int DriftedStepCount,
    int EditedStepCount,
    IReadOnlyList<string> UnmappedFiles,
    IReadOnlyDictionary<string, ArchStepStalenessResult> StepResults,
    IReadOnlyList<ArchDivergenceEdge> Level1Divergences,
    bool IsBranchMismatch = false,
    bool IsHistoryRewritten = false,
    string? SyncedBranch = null,
    IReadOnlyList<string>? UncoveredFiles = null,
    int OwnedFileCount = 0
)
{
    /// <summary>Owned files at least one step anchors.</summary>
    public int CoveredFileCount => OwnedFileCount - (UncoveredFiles?.Count ?? 0);

    /// <summary>Edited steps whose change is only in unsaved editor buffers.</summary>
    public int UnsavedStepCount => StepResults.Values.Count(s => s.IsUnsaved);

    /// <summary>Edited steps whose change is still uncommitted (not counting the unsaved-only ones).</summary>
    public int UncommittedStepCount => StepResults.Values.Count(s => s.IsUncommitted);
}

/// <summary>
/// Result of one evaluation pass. <see cref="IsBranchMismatch"/>, <see cref="HasUnreachableBaseCommit"/> and
/// <see cref="GitBaselineNotice"/> summarize the per-subsystem Level 1 graph stamps (never the record-level Level 0 stamp).
/// <see cref="HasUnreachableBaseCommit"/> is true when any Level 1 baseline commit no longer resolves or is no longer an
/// ancestor of HEAD. <see cref="MultiRootCollisions"/> lists anchored workspace-relative paths that exist in more than
/// one workspace root: they are never marked Edited (it cannot be told which root's change applies), and
/// <see cref="MultiRootNotice"/> says so for the toolbar.
/// </summary>
public sealed record ArchEvaluationReport(
    bool IsEnabled,
    IReadOnlyDictionary<string, ArchSubsystemStalenessResult> SubsystemResults,
    IReadOnlyList<ArchDivergenceEdge> Level0Divergences,
    bool HasUnreachableBaseCommit = false,
    string? CurrentBranch = null,
    bool IsBranchMismatch = false,
    string? GitBaselineNotice = null,
    IReadOnlyList<string>? BranchMismatchSubsystemIds = null,
    IReadOnlyList<string>? HistoryRewrittenSubsystemIds = null,
    IReadOnlyList<string>? MultiRootCollisions = null,
    string? MultiRootNotice = null
)
{
    public static ArchEvaluationReport Disabled { get; } = new(
        IsEnabled: false,
        SubsystemResults: new Dictionary<string, ArchSubsystemStalenessResult>(),
        Level0Divergences: Array.Empty<ArchDivergenceEdge>());
}

/// <summary>
/// Deterministic, zero-token invalidation and Reflexion Divergence evaluator (<c>L0</c>, <c>L1-Lite</c>, and optional
/// <c>L1-Exact</c> call-edge verification). Strictly no-ops when <c>EnableArchitectureDag</c> is false.
/// </summary>
public sealed partial class ArchStalenessEvaluator
{
    private const int DefaultMaxReferencesPerTarget = 50;

    private readonly IWorkspaceGit? _git;
    private readonly IEditorPeripheral? _peripheral;

    public ArchStalenessEvaluator(IWorkspaceGit? git = null, IEditorPeripheral? peripheral = null)
    {
        _git = git;
        _peripheral = peripheral;
    }

    /// <summary><see cref="BaseHistoryRewritten"/>: the base commit no longer resolves or is no longer an ancestor of HEAD.</summary>
    private sealed record CachedGitDiff(HashSet<string> ChangedFiles, bool BaseHistoryRewritten);

    /// <summary>
    /// Per-pass inputs and caches shared by every subsystem and step: the workspace roots (index 0 is the primary root
    /// that baselines are stamped from), the editor's unsaved files, and the multi-root resolution of anchored paths.
    /// A single-root workspace never probes the disk for root resolution and has no collisions.
    /// </summary>
    private sealed class PassContext
    {
        public required IReadOnlyList<string?> GitRoots { get; init; }
        public required HashSet<string> UnsavedFiles { get; init; }
        /// <summary>Multi-root only: each relative path's outlines by the index of the root they came from.</summary>
        public required Dictionary<string, Dictionary<int, FileSymbolOutline>> OutlineRootsByRelPath { get; init; }
        public Dictionary<string, CachedGitDiff> GitChangedCache { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, string?> FileTextCache { get; } = new(StringComparer.OrdinalIgnoreCase);
        private Dictionary<string, (int RootIndex, bool Collides)> RootByRelPath { get; } = new(StringComparer.OrdinalIgnoreCase);
        public SortedSet<string> Collisions { get; } = new(StringComparer.OrdinalIgnoreCase);

        public bool IsMultiRoot => GitRoots.Count > 1;
        public string? PrimaryRoot => GitRoots.Count > 0 ? GitRoots[0] : null;

        public string? RootAt(int index) => index >= 0 && index < GitRoots.Count ? GitRoots[index] : PrimaryRoot;

        /// <summary>
        /// The root an anchored relative path belongs to: the first root (in order) holding the file on disk, as the
        /// call-edge resolver does; else the root its outline came from; else the primary root. The path collides when
        /// it exists (on disk or in the outlines) in more than one root.
        /// </summary>
        public (int RootIndex, bool Collides) Resolve(string relPath)
        {
            if (!IsMultiRoot) return (0, false);
            if (RootByRelPath.TryGetValue(relPath, out var cached)) return cached;

            var present = new SortedSet<int>();
            if (OutlineRootsByRelPath.TryGetValue(relPath, out var fromOutlines)) present.UnionWith(fromOutlines.Keys);
            int firstOnDisk = -1;
            for (int i = 0; i < GitRoots.Count; i++)
            {
                string? root = GitRoots[i];
                if (string.IsNullOrWhiteSpace(root)) continue;
                try
                {
                    if (File.Exists(Path.Combine(root, relPath.Replace('/', Path.DirectorySeparatorChar))))
                    {
                        present.Add(i);
                        if (firstOnDisk < 0) firstOnDisk = i;
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
                {
                }
            }

            int index = firstOnDisk >= 0 ? firstOnDisk : present.Count > 0 ? present.Min : 0;
            bool collides = present.Count > 1;
            if (collides) Collisions.Add(relPath);
            RootByRelPath[relPath] = (index, collides);
            return (index, collides);
        }

        /// <summary>
        /// The outline describing the file an anchor's text is read from: in a multi-root workspace the outline listed
        /// under <paramref name="rootIndex"/> (the root <see cref="Resolve"/> picked), else <paramref name="fallback"/>.
        /// <paramref name="ofResolvedRoot"/> is false when a multi-root path has outlines, but none from that root.
        /// </summary>
        public FileSymbolOutline? OutlineAt(string relPath, int rootIndex, FileSymbolOutline? fallback, out bool ofResolvedRoot)
        {
            ofResolvedRoot = true;
            if (!IsMultiRoot || !OutlineRootsByRelPath.TryGetValue(relPath, out var byRoot)) return fallback;
            if (byRoot.TryGetValue(rootIndex, out var exact)) return exact;
            ofResolvedRoot = false;
            return fallback;
        }
    }

    /// <summary>
    /// Runs the synchronous pass. Subsystem file ownership comes from <paramref name="membership"/> (built once per pass
    /// via <see cref="ArchSubsystemMembership.For"/> when not supplied). Branch-switch and history-rewritten notices are
    /// computed per Level 1 graph from its own <see cref="ArchLevel1Graph.SyncedBranch"/> /
    /// <see cref="ArchLevel1Graph.SyncedCommitSha"/>; the record-level <see cref="WorkspaceArchitectureRecord.SyncedBranch"/>
    /// is Level 0's sync stamp and is deliberately ignored.
    /// </summary>
    public async Task<ArchEvaluationReport> EvaluateAsync(
        bool enableArchitectureDag,
        WorkspaceArchitectureRecord? architecture,
        WorkspaceSymbolMapPayload? symbolMap,
        string? workspaceRoot = null,
        IReadOnlyDictionary<string, IReadOnlyList<ArchSymbolCallEdge>>? exactCallEdgesBySubsystem = null,
        CancellationToken ct = default,
        Func<string, string?>? fileTextProvider = null,
        bool includeLiveExactIpc = true,
        ArchSubsystemMembership? membership = null,
        IReadOnlySet<string>? unsavedFiles = null)
    {
        if (!enableArchitectureDag || architecture == null || symbolMap == null)
        {
            return ArchEvaluationReport.Disabled;
        }

        ct.ThrowIfCancellationRequested();

        string? effectiveRoot = workspaceRoot ?? architecture.WorkspaceRoot ?? symbolMap.WorkspaceRoot;
        var normalizedRoots = WorkspaceSymbolFormatter.NormalizeRoots(symbolMap.WorkspaceRoot, symbolMap.WorkspaceRoots);
        var outlineByRelPath = IndexOutlines(symbolMap.Outlines, normalizedRoots);
        membership ??= ArchSubsystemMembership.For(architecture, symbolMap);

        // Git changed-file queries are cached per (root, SyncedCommitSha), file text per relative path. Index 0 is the
        // primary root (baselines, branch and history checks); the other roots of a multi-root workspace only supply
        // the changed files of the anchors that resolve to them.
        var gitRoots = new List<string?> { effectiveRoot ?? (normalizedRoots.Count > 0 ? normalizedRoots[0].TrimEnd('/') : null) };
        for (int i = 1; i < normalizedRoots.Count; i++)
        {
            gitRoots.Add(normalizedRoots[i].TrimEnd('/'));
        }

        var pass = new PassContext
        {
            GitRoots = gitRoots,
            UnsavedFiles = new HashSet<string>(
                (unsavedFiles ?? (IEnumerable<string>)Array.Empty<string>())
                    .Select(f => ArchSymbolUtilities.NormalizeRelativePath(f, normalizedRoots))
                    .Where(f => f.Length > 0),
                StringComparer.OrdinalIgnoreCase),
            OutlineRootsByRelPath = gitRoots.Count > 1
                ? IndexOutlineRoots(symbolMap.Outlines, normalizedRoots)
                : new Dictionary<string, Dictionary<int, FileSymbolOutline>>(StringComparer.OrdinalIgnoreCase)
        };
        var gitChangedCache = pass.GitChangedCache;
        var historyRewrittenIds = new List<string>();
        var mismatchedBranchBySubsystem = new List<(string SubsystemId, string SyncedBranch)>();
        bool anyRewrittenOnCurrentBranch = false;

        string? currentBranch = null;
        if (_git != null && !string.IsNullOrWhiteSpace(effectiveRoot))
        {
            try
            {
                currentBranch = await _git.GetCurrentBranchAsync(effectiveRoot, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is GitCommandException or DirectoryNotFoundException)
            {
                currentBranch = null;
            }
        }

        var subsystemResults = new Dictionary<string, ArchSubsystemStalenessResult>(StringComparer.OrdinalIgnoreCase);
        foreach (var subsystem in architecture.Subsystems)
        {
            ct.ThrowIfCancellationRequested();
            if (subsystem.Level1Graph == null)
            {
                subsystemResults[subsystem.Id] = new ArchSubsystemStalenessResult(
                    SubsystemId: subsystem.Id,
                    OverallStaleness: ArchNodeStaleness.Clean,
                    BrokenStepCount: 0,
                    DriftedStepCount: 0,
                    EditedStepCount: 0,
                    UnmappedFiles: Array.Empty<string>(),
                    StepResults: new Dictionary<string, ArchStepStalenessResult>(),
                    Level1Divergences: Array.Empty<ArchDivergenceEdge>());
                continue;
            }

            IReadOnlyList<ArchSymbolCallEdge>? exactEdges = null;
            if (exactCallEdgesBySubsystem != null && exactCallEdgesBySubsystem.TryGetValue(subsystem.Id, out var supplied))
            {
                exactEdges = supplied;
            }
            else if (includeLiveExactIpc)
            {
                exactEdges = await TryFetchExactCallEdgesAsync(subsystem.Level1Graph, normalizedRoots, ct);
            }

            var level1 = subsystem.Level1Graph;
            var (subResult, baseRewritten) = await EvaluateSubsystemLevel1Async(
                subsystem,
                level1,
                outlineByRelPath,
                membership,
                pass,
                fileTextProvider,
                exactEdges,
                ct);

            // The graph's own baseline commit, also when no anchor carries it.
            if (!string.IsNullOrWhiteSpace(level1.SyncedCommitSha))
            {
                var graphDiff = await GetChangedFilesCachedAsync(effectiveRoot, level1.SyncedCommitSha, gitChangedCache, ct);
                baseRewritten |= graphDiff.BaseHistoryRewritten;
            }

            bool branchMismatch = !string.IsNullOrWhiteSpace(currentBranch) &&
                                  !string.IsNullOrWhiteSpace(level1.SyncedBranch) &&
                                  !string.Equals(currentBranch, level1.SyncedBranch, StringComparison.OrdinalIgnoreCase);

            if (branchMismatch)
            {
                mismatchedBranchBySubsystem.Add((subsystem.Id, level1.SyncedBranch!));
            }

            if (baseRewritten)
            {
                historyRewrittenIds.Add(subsystem.Id);
                // On another branch a non-ancestor baseline is expected; the branch notice explains it better.
                anyRewrittenOnCurrentBranch |= !branchMismatch;
            }

            subsystemResults[subsystem.Id] = subResult with
            {
                IsBranchMismatch = branchMismatch,
                IsHistoryRewritten = baseRewritten,
                SyncedBranch = level1.SyncedBranch
            };
        }

        string? notice = null;
        if (anyRewrittenOnCurrentBranch)
        {
            notice = "History rewritten · Re-sync baseline";
        }
        else if (mismatchedBranchBySubsystem.Count > 0)
        {
            notice = FormatBranchNotice(mismatchedBranchBySubsystem, currentBranch!);
        }

        // Project references are read only when an avoid rule needs them.
        var visibility = ArchForbiddenEdges.KeysOf(architecture).Count > 0
            ? ArchProjectVisibility.From(
                architecture.Subsystems.Select(s => s.RootPath),
                normalizedRoots.Select(r => r.TrimEnd('/')).Where(r => r.Length > 0 && Directory.Exists(r)),
                ArchProjectVisibility.FileSystem.Instance)
            : null;
        var level0Divergences = EvaluateLevel0Divergences(architecture, outlineByRelPath, membership, visibility);
        var collisions = pass.Collisions.ToList();
        return new ArchEvaluationReport(
            IsEnabled: true,
            SubsystemResults: subsystemResults,
            Level0Divergences: level0Divergences,
            HasUnreachableBaseCommit: historyRewrittenIds.Count > 0,
            CurrentBranch: currentBranch,
            IsBranchMismatch: mismatchedBranchBySubsystem.Count > 0,
            GitBaselineNotice: notice,
            BranchMismatchSubsystemIds: mismatchedBranchBySubsystem.Select(m => m.SubsystemId).ToList(),
            HistoryRewrittenSubsystemIds: historyRewrittenIds,
            MultiRootCollisions: collisions,
            MultiRootNotice: collisions.Count > 0
                ? $"{collisions.Count} anchored path(s) exist in several workspace roots — staleness may be inaccurate"
                : null);
    }

    /// <summary>Toolbar notice for Level 1 graphs mapped on another branch, e.g. "2 subsystems mapped on 'main' (now 'feature') · Re-sync baseline".</summary>
    private static string FormatBranchNotice(IReadOnlyList<(string SubsystemId, string SyncedBranch)> mismatched, string currentBranch)
    {
        int count = mismatched.Count;
        string subject = count == 1 ? "1 subsystem" : $"{count} subsystems";
        var branches = mismatched
            .Select(m => m.SyncedBranch)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(b => b, StringComparer.OrdinalIgnoreCase)
            .ToList();
        string where = branches.Count == 1
            ? $"on '{branches[0]}'"
            : $"on other branches ({string.Join(", ", branches.Select(b => $"'{b}'"))})";
        return $"{subject} mapped {where} (now '{currentBranch}') · Re-sync baseline";
    }

    /// <summary>
    /// Fetches live <c>L1-Exact</c> call edges from the connected Hands host for one mapped Level 1 graph.
    /// Intended for background async verification after synchronous <c>L1-Lite</c> rendering. Edges from a partial
    /// answer (Hands' budget ran out) are returned too; <see cref="FetchLevel1ExactCallEdgesWithStatusAsync"/> says so.
    /// </summary>
    public async Task<IReadOnlyList<ArchSymbolCallEdge>?> FetchLevel1ExactCallEdgesAsync(
        ArchLevel1Graph level1,
        WorkspaceSymbolMapPayload symbolMap,
        CancellationToken ct = default) =>
        (await FetchLevel1ExactCallEdgesWithStatusAsync(level1, symbolMap, ct).ConfigureAwait(false)).Edges;

    /// <summary>
    /// Fetches live <c>L1-Exact</c> call edges like <see cref="FetchLevel1ExactCallEdgesAsync"/>, and whether the answer
    /// is complete: Hands bounds the query by a time budget and returns what it found when the budget runs out.
    /// </summary>
    public Task<ArchExactCallEdgesResult> FetchLevel1ExactCallEdgesWithStatusAsync(
        ArchLevel1Graph level1,
        WorkspaceSymbolMapPayload symbolMap,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(level1);
        ArgumentNullException.ThrowIfNull(symbolMap);

        var normalizedRoots = WorkspaceSymbolFormatter.NormalizeRoots(symbolMap.WorkspaceRoot, symbolMap.WorkspaceRoots);
        return TryFetchExactCallEdgesWithStatusAsync(level1, normalizedRoots, ct);
    }

    private async Task<IReadOnlyList<ArchSymbolCallEdge>?> TryFetchExactCallEdgesAsync(
        ArchLevel1Graph level1,
        IReadOnlyList<string> normalizedRoots,
        CancellationToken ct) =>
        (await TryFetchExactCallEdgesWithStatusAsync(level1, normalizedRoots, ct).ConfigureAwait(false)).Edges;

    private async Task<ArchExactCallEdgesResult> TryFetchExactCallEdgesWithStatusAsync(
        ArchLevel1Graph level1,
        IReadOnlyList<string> normalizedRoots,
        CancellationToken ct)
    {
        if (_peripheral is not { IsConnected: true }) return ArchExactCallEdgesResult.None(isComplete: false);

        var targets = new List<ArchCallEdgeTarget>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var step in level1.Steps)
        {
            foreach (var anchor in step.SafeAnchors)
            {
                if (string.IsNullOrWhiteSpace(anchor.RelativeFilePath) || string.IsNullOrWhiteSpace(anchor.SymbolPath))
                {
                    continue;
                }

                string relFile = ArchSymbolUtilities.NormalizeRelativePath(anchor.RelativeFilePath, normalizedRoots);
                string key = $"{relFile}::{anchor.SymbolPath}";
                if (seen.Add(key))
                {
                    targets.Add(new ArchCallEdgeTarget(relFile, anchor.SymbolPath));
                }
            }
        }

        // No anchor to ask about: a complete answer with no edges (empty, never null, so it is cached as final).
        if (targets.Count == 0) return new ArchExactCallEdgesResult(Array.Empty<ArchSymbolCallEdge>(), IsComplete: true, Array.Empty<string>());

        try
        {
            var payload = await _peripheral.GetSymbolCallEdgesAsync(
                new ArchCallEdgesRequest(targets, DefaultMaxReferencesPerTarget),
                ct).ConfigureAwait(false);
            if (payload == null) return ArchExactCallEdgesResult.None(isComplete: false);

            IReadOnlyList<string> skipped = payload.SkippedTargets ?? Array.Empty<string>();
            bool isComplete = !payload.Truncated && skipped.Count == 0;
            if (!isComplete)
            {
                Serilog.Log.Debug("[Architecture] L1-Exact call edges for subsystem '{SubsystemId}' are partial: {Skipped} of {Total} target(s) skipped.",
                    level1.SubsystemId, skipped.Count, targets.Count);
            }

            // A complete answer with no edge is an answer (empty), cached as final. A partial one with no edge found
            // nothing in time: null, as for no answer (L1-Lite fallback), so earlier call data is not dropped for it.
            if (payload.Edges is not { Count: > 0 })
            {
                return new ArchExactCallEdgesResult(isComplete ? Array.Empty<ArchSymbolCallEdge>() : null, isComplete, skipped);
            }

            var edges = payload.Edges
                .Select(e => new ArchSymbolCallEdge(
                    CallerFile: ArchSymbolUtilities.NormalizeRelativePath(e.CallerFile, normalizedRoots),
                    CallerSymbol: e.CallerSymbol,
                    TargetFile: ArchSymbolUtilities.NormalizeRelativePath(e.TargetFile, normalizedRoots),
                    TargetSymbol: e.TargetSymbol,
                    Line: e.Line))
                .ToList();
            return new ArchExactCallEdgesResult(edges, isComplete, skipped);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "[Architecture] L1-Exact call edge query failed for subsystem '{SubsystemId}'; falling back to L1-Lite.", level1.SubsystemId);
            return ArchExactCallEdgesResult.None(isComplete: false);
        }
    }

    private async Task<(ArchSubsystemStalenessResult Result, bool BaseUnreachable)> EvaluateSubsystemLevel1Async(
        ArchSubsystemNode subsystem,
        ArchLevel1Graph level1,
        Dictionary<string, FileSymbolOutline> outlineByRelPath,
        ArchSubsystemMembership membership,
        PassContext pass,
        Func<string, string?>? fileTextProvider,
        IReadOnlyList<ArchSymbolCallEdge>? exactCallEdges,
        CancellationToken ct)
    {
        var stepResults = new Dictionary<string, ArchStepStalenessResult>(StringComparer.OrdinalIgnoreCase);
        int broken = 0;
        int drifted = 0;
        int edited = 0;
        bool anyBaseUnreachable = false;

        foreach (var step in level1.Steps)
        {
            ct.ThrowIfCancellationRequested();
            var (stepResult, baseUnreachable) = await EvaluateStepAsync(
                step, level1.SyncedCommitSha, outlineByRelPath, pass, fileTextProvider, ct);
            anyBaseUnreachable |= baseUnreachable;
            stepResults[step.Id] = stepResult;

            switch (stepResult.Staleness)
            {
                case ArchNodeStaleness.Broken: broken++; break;
                case ArchNodeStaleness.Drifted: drifted++; break;
                case ArchNodeStaleness.Edited: edited++; break;
            }
        }

        var unmappedFiles = FindUnmappedSubsystemFiles(subsystem, level1, membership);
        var (uncoveredFiles, ownedFileCount) = FindUncoveredSubsystemFiles(subsystem, level1, membership);
        var divergences = EvaluateLevel1Divergences(level1, outlineByRelPath, exactCallEdges);

        ArchNodeStaleness overall = ArchNodeStaleness.Clean;
        if (broken > 0) overall = ArchNodeStaleness.Broken;
        else if (drifted > 0 || unmappedFiles.Count > 0) overall = ArchNodeStaleness.Drifted;
        else if (edited > 0) overall = ArchNodeStaleness.Edited;

        var result = new ArchSubsystemStalenessResult(
            SubsystemId: subsystem.Id,
            OverallStaleness: overall,
            BrokenStepCount: broken,
            DriftedStepCount: drifted,
            EditedStepCount: edited,
            UnmappedFiles: unmappedFiles,
            StepResults: stepResults,
            Level1Divergences: divergences,
            UncoveredFiles: uncoveredFiles,
            OwnedFileCount: ownedFileCount);
        return (result, anyBaseUnreachable);
    }
}
