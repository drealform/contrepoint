using System;
using System.Collections.Generic;
using System.Linq;
using WonderBuild.Contracts.Workspace;
using WonderBuild.Core.Ipc;
using WonderBuild.Core.Models;

using WonderBuild.Architecture.Anchors;
using WonderBuild.Architecture.Level0;
using WonderBuild.Architecture.Level1;
namespace WonderBuild.Architecture.Runs;

/// <summary>Live execution / divergence alert flags that keep out-of-scope nodes visible at full opacity.</summary>
public sealed record ArchNodeAlertState(
    bool HasStaged = false,
    bool HasBlastRadius = false,
    bool HasDivergence = false,
    bool HasPlanned = false,
    bool IsActiveFile = false)
{
    public static ArchNodeAlertState None { get; } = new();
    public bool RequiresVisibilityGuardrail => HasStaged || HasBlastRadius || HasDivergence;
}

/// <summary>Per-node scope badge, opacity, and Split Scope warning.</summary>
public sealed record ArchScopeCoverageResult(
    string NodeId,
    ArchScopeCoverageKind CoverageKind,
    int MatchedCount,
    int TotalCount,
    string? ScopeBadgeText,
    string? WarningText,
    double CardOpacity,
    bool IsPinnedInScope,
    bool IsPinnedItself = false
);

/// <summary>Compact external portal stub surfaced when the <c>Scope</c> or <c>Task</c> canvas filter hides a 1-hop neighbor.</summary>
public sealed record ArchScopePortalStub(
    string TargetNodeId,
    string TargetTitle,
    bool IsIncoming,
    string Label,
    bool CanAddToScope
);

/// <summary>Unified 3-way (<c>All | Scope | Task</c>) canvas visibility result with safety guardrails and 1-hop portals.</summary>
public sealed record ArchCanvasFilterResult(
    ArchCanvasFilterMode Mode,
    IReadOnlySet<string> VisibleNodeIds,
    IReadOnlyDictionary<string, ArchScopeCoverageResult> CoverageByNodeId,
    IReadOnlyList<ArchScopePortalStub> ExternalPortals
);

/// <summary>
/// Deterministically maps classic Folder Scopes (<see cref="WorkspaceScopeDefinition"/>) and pinned Arch Nodes onto
/// Level 0 subsystems and Level 1 behavioral steps, and applies the unified <c>All | Scope | Task</c> canvas filter
/// with alert-preserving guardrails and 1-hop external portal stubs.
/// </summary>
public sealed class ArchScopeCoverageEvaluator
{
    public const double FullOpacity = 1.0;
    public const double DimmedOutOfScopeOpacity = 0.55;

    public ArchCanvasFilterResult EvaluateLevel0(
        WorkspaceArchitectureRecord architecture,
        WorkspaceSymbolMapPayload? symbolMap,
        IReadOnlyList<WorkspaceScopeDefinition>? activeFolderScopes,
        ArchCanvasFilterMode filterMode,
        IReadOnlyDictionary<string, ArchNodeAlertState>? alertsByNodeId = null,
        IReadOnlySet<string>? activeTaskNodeIds = null,
        IReadOnlyList<ArchDivergenceEdge>? divergences = null,
        ArchSubsystemMembership? membership = null)
    {
        ArgumentNullException.ThrowIfNull(architecture);

        var pinnedSet = new HashSet<string>(ArchRoomPins.Expand(architecture, architecture.SelectedNodeIds), StringComparer.OrdinalIgnoreCase);
        var scopePatterns = CollectScopePatterns(activeFolderScopes);
        string scopeLabel = BuildScopeLabel(activeFolderScopes, pinnedSet.Count);
        bool hasAnyScope = scopePatterns.Count > 0 || pinnedSet.Count > 0;
        Func<string, bool>? scopeMatcher = scopePatterns.Count > 0 ? ScopePatterns.MatchAny(scopePatterns) : null;

        // Shared partition: a subsystem's files are the ones it owns, never those of a nested or enclosed project. Since
        // it is a partition, the per-subsystem count below matches every workspace file against the scopes once in all.
        membership ??= ArchSubsystemMembership.For(architecture, symbolMap);

        var divergenceNodes = CollectDivergenceNodeIds(divergences);
        var coverage = new Dictionary<string, ArchScopeCoverageResult>(StringComparer.OrdinalIgnoreCase);
        var inScopeIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var alertGuardedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var sub in architecture.Subsystems)
        {
            var alert = MergeAlert(alertsByNodeId, sub.Id, divergenceNodes.Contains(sub.Id));
            if (alert.RequiresVisibilityGuardrail)
            {
                alertGuardedIds.Add(sub.Id);
            }

            bool isPinned = pinnedSet.Contains(sub.Id);
            var subFiles = membership.FilesOf(sub.Id);
            int total = subFiles.Count;

            ArchScopeCoverageResult cov;
            if (!hasAnyScope)
            {
                cov = new ArchScopeCoverageResult(sub.Id, ArchScopeCoverageKind.NoActiveScope, total, total, null, null, FullOpacity, isPinned);
                inScopeIds.Add(sub.Id);
            }
            else if (isPinned)
            {
                cov = new ArchScopeCoverageResult(sub.Id, ArchScopeCoverageKind.Full, total, total, $"☌ {sub.Title}", null, FullOpacity, true);
                inScopeIds.Add(sub.Id);
            }
            else
            {
                // A pinned step (or a pinned room, expanded above) puts its project partly in scope, as the run scope
                // and the live overlays count it: the step's own files are the matched part.
                var pinnedStepFiles = PinnedStepFiles(sub, pinnedSet);
                int matched = 0, inFolders = 0;
                if (scopeMatcher != null || pinnedStepFiles != null)
                {
                    foreach (var f in subFiles)
                    {
                        bool inFolder = scopeMatcher != null && scopeMatcher(f);
                        if (inFolder) inFolders++;
                        if (inFolder || pinnedStepFiles?.Contains(f) == true) matched++;
                    }
                }
                bool folderCoversAll = total > 0 && inFolders == total;

                if (folderCoversAll)
                {
                    cov = new ArchScopeCoverageResult(sub.Id, ArchScopeCoverageKind.Full, total, total, $"☌ {scopeLabel}", null, FullOpacity, false);
                    inScopeIds.Add(sub.Id);
                }
                else if (matched > 0)
                {
                    cov = new ArchScopeCoverageResult(sub.Id, ArchScopeCoverageKind.Partial, matched, total, $"Partial {matched}/{total} files", null, FullOpacity, false);
                    inScopeIds.Add(sub.Id);
                }
                else if (pinnedStepFiles != null && sub.Level1Graph is { } flow)
                {
                    // INVARIANT: a pinned step (or room) puts its project in scope even when none of its files is in the
                    // outline: on this canvas the project's card is all there is of the step, so hiding or dimming it
                    // would show the pin as outside its own scope. Its steps are what the badge counts then.
                    int pinnedSteps = flow.Steps.Count(s => pinnedSet.Contains(s.Id));
                    cov = new ArchScopeCoverageResult(sub.Id, ArchScopeCoverageKind.Partial, pinnedSteps, flow.Steps.Count,
                        $"Partial {pinnedSteps}/{flow.Steps.Count} steps", null, FullOpacity, false);
                    inScopeIds.Add(sub.Id);
                }
                else
                {
                    // Out of every folder scope, or only Arch Nodes pinned and none of them is this node or one of its steps.
                    double opacity = alert.RequiresVisibilityGuardrail ? FullOpacity : DimmedOutOfScopeOpacity;
                    cov = new ArchScopeCoverageResult(sub.Id, ArchScopeCoverageKind.OutOfScope, 0, total, null, null, opacity, false);
                }
            }


            coverage[sub.Id] = cov;
        }

        var edgePairs = architecture.SubsystemEdges
            .Select(e => (e.SourceId, e.TargetId))
            .Concat((divergences ?? Array.Empty<ArchDivergenceEdge>()).Select(d => (d.SourceNodeId, d.TargetNodeId)))
            .ToList();
        var titleById = architecture.Subsystems.ToDictionary(s => s.Id, s => s.Title, StringComparer.OrdinalIgnoreCase);

        return ApplyCanvasFilter(
            filterMode,
            architecture.Subsystems.Select(s => s.Id),
            inScopeIds,
            alertGuardedIds,
            activeTaskNodeIds,
            edgePairs,
            titleById,
            coverage,
            hasAnyScope);
    }

    public ArchCanvasFilterResult EvaluateLevel1(
        ArchLevel1Graph level1,
        IReadOnlyList<string>? selectedNodeIds,
        IReadOnlyList<WorkspaceScopeDefinition>? activeFolderScopes,
        ArchCanvasFilterMode filterMode,
        IReadOnlyDictionary<string, ArchNodeAlertState>? alertsByStepId = null,
        IReadOnlySet<string>? activeTaskStepIds = null,
        IReadOnlyList<ArchDivergenceEdge>? divergences = null)
    {
        ArgumentNullException.ThrowIfNull(level1);

        var pinnedSet = new HashSet<string>(selectedNodeIds ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase);
        bool subsystemPinned = pinnedSet.Contains(level1.SubsystemId);
        var scopePatterns = CollectScopePatterns(activeFolderScopes);
        string scopeLabel = BuildScopeLabel(activeFolderScopes, pinnedSet.Count);
        bool hasAnyScope = scopePatterns.Count > 0 || pinnedSet.Count > 0;
        // Steps often anchor the same file: match each file against the folder scopes once.
        Func<string, bool>? scopeMatcher = scopePatterns.Count > 0
            ? ArchSymbolUtilities.MemoizePerPath(ScopePatterns.MatchAny(scopePatterns))
            : null;

        var divergenceNodes = CollectDivergenceNodeIds(divergences);
        var coverage = new Dictionary<string, ArchScopeCoverageResult>(StringComparer.OrdinalIgnoreCase);
        var inScopeIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var alertGuardedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var step in level1.Steps)
        {
            var alert = MergeAlert(alertsByStepId, step.Id, divergenceNodes.Contains(step.Id));
            if (alert.RequiresVisibilityGuardrail)
            {
                alertGuardedIds.Add(step.Id);
            }

            bool isPinned = pinnedSet.Contains(step.Id) || subsystemPinned;
            var anchors = step.SafeAnchors;
            int total = anchors.Count;

            ArchScopeCoverageResult cov;
            if (!hasAnyScope)
            {
                cov = new ArchScopeCoverageResult(step.Id, ArchScopeCoverageKind.NoActiveScope, total, total, null, null, FullOpacity, isPinned, pinnedSet.Contains(step.Id));
                inScopeIds.Add(step.Id);
            }
            else if (isPinned)
            {
                cov = new ArchScopeCoverageResult(step.Id, ArchScopeCoverageKind.Full, total, total, $"☌ {step.Title}", null, FullOpacity, true, pinnedSet.Contains(step.Id));
                inScopeIds.Add(step.Id);
            }
            else if (scopeMatcher != null)
            {
                int matched = anchors.Count(a => scopeMatcher(a.RelativeFilePath));

                if (total == 0)
                {
                    // INVARIANT: no code is not "out of scope": dimming a step whose anchors were stripped reads as a
                    // scope verdict the map cannot make.
                    cov = new ArchScopeCoverageResult(step.Id, ArchScopeCoverageKind.NoCode, 0, 0, null, null, FullOpacity, false);
                    inScopeIds.Add(step.Id);
                }
                else if (matched == total)
                {
                    cov = new ArchScopeCoverageResult(step.Id, ArchScopeCoverageKind.Full, matched, total, $"☌ {scopeLabel}", null, FullOpacity, false);
                    inScopeIds.Add(step.Id);
                }
                else if (matched > 0)
                {
                    string warning = $"⚠ Split Scope ({matched}/{total} anchors in '{scopeLabel}')";
                    cov = new ArchScopeCoverageResult(step.Id, ArchScopeCoverageKind.SplitScope, matched, total, warning, warning, FullOpacity, false);
                    inScopeIds.Add(step.Id);
                }
                else
                {
                    double opacity = alert.RequiresVisibilityGuardrail ? FullOpacity : DimmedOutOfScopeOpacity;
                    cov = new ArchScopeCoverageResult(step.Id, ArchScopeCoverageKind.OutOfScope, 0, total, null, null, opacity, false);
                }
            }
            else
            {
                double opacity = alert.RequiresVisibilityGuardrail ? FullOpacity : DimmedOutOfScopeOpacity;
                cov = new ArchScopeCoverageResult(step.Id, ArchScopeCoverageKind.OutOfScope, 0, total, null, null, opacity, false);
            }

            coverage[step.Id] = cov;
        }

        var edgePairs = level1.Edges
            .Select(e => (e.SourceStepId, e.TargetStepId))
            .Concat((divergences ?? Array.Empty<ArchDivergenceEdge>()).Select(d => (d.SourceNodeId, d.TargetNodeId)))
            .ToList();
        var titleById = level1.Steps.ToDictionary(s => s.Id, s => s.Title, StringComparer.OrdinalIgnoreCase);

        return ApplyCanvasFilter(
            filterMode,
            level1.Steps.Select(s => s.Id),
            inScopeIds,
            alertGuardedIds,
            activeTaskStepIds,
            edgePairs,
            titleById,
            coverage,
            hasAnyScope);
    }

    private static ArchCanvasFilterResult ApplyCanvasFilter(
        ArchCanvasFilterMode mode,
        IEnumerable<string> allNodeIds,
        HashSet<string> inScopeIds,
        HashSet<string> alertGuardedIds,
        IReadOnlySet<string>? activeTaskNodeIds,
        IReadOnlyList<(string SourceId, string TargetId)> edgePairs,
        IReadOnlyDictionary<string, string> titleById,
        Dictionary<string, ArchScopeCoverageResult> coverage,
        bool hasAnyScope)
    {
        var allSet = new HashSet<string>(allNodeIds, StringComparer.OrdinalIgnoreCase);
        var portals = new List<ArchScopePortalStub>();

        if (mode == ArchCanvasFilterMode.All)
        {
            return new ArchCanvasFilterResult(mode, allSet, coverage, portals);
        }

        if (mode == ArchCanvasFilterMode.Scope)
        {
            if (!hasAnyScope)
            {
                return new ArchCanvasFilterResult(mode, allSet, coverage, portals);
            }

            var visible = new HashSet<string>(inScopeIds, StringComparer.OrdinalIgnoreCase);
            foreach (var guarded in alertGuardedIds)
            {
                if (allSet.Contains(guarded)) visible.Add(guarded);
            }

            // Build 1-hop external portal stubs for hidden out-of-scope neighbors
            var seenPortals = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (src, tgt) in edgePairs)
            {
                bool srcVis = visible.Contains(src);
                bool tgtVis = visible.Contains(tgt);
                if (srcVis && !tgtVis && allSet.Contains(tgt))
                {
                    if (seenPortals.Add($"out:{tgt}"))
                    {
                        string title = titleById.TryGetValue(tgt, out var t) ? t : tgt;
                        portals.Add(new ArchScopePortalStub(tgt, title, IsIncoming: false, $"↗ {title} · Outside Scope", CanAddToScope: true));
                    }
                }
                else if (!srcVis && tgtVis && allSet.Contains(src))
                {
                    if (seenPortals.Add($"in:{src}"))
                    {
                        string title = titleById.TryGetValue(src, out var t) ? t : src;
                        portals.Add(new ArchScopePortalStub(src, title, IsIncoming: true, $"↙ {title} · Outside Scope", CanAddToScope: true));
                    }
                }
            }

            return new ArchCanvasFilterResult(mode, visible, coverage, portals);
        }

        // Task mode: active Task/Plan slice + 1-hop edges/portals, preserving Blast Radius & Divergence touching the slice
        var taskVisible = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (activeTaskNodeIds != null)
        {
            foreach (var id in activeTaskNodeIds)
            {
                if (allSet.Contains(id)) taskVisible.Add(id);
            }
        }

        foreach (var guarded in alertGuardedIds)
        {
            if (allSet.Contains(guarded)) taskVisible.Add(guarded);
        }

        var seenTaskPortals = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (src, tgt) in edgePairs)
        {
            bool srcIn = taskVisible.Contains(src);
            bool tgtIn = taskVisible.Contains(tgt);
            if (srcIn && !tgtIn && allSet.Contains(tgt) && seenTaskPortals.Add($"out:{tgt}"))
            {
                string title = titleById.TryGetValue(tgt, out var t) ? t : tgt;
                portals.Add(new ArchScopePortalStub(tgt, title, IsIncoming: false, $"↗ {title}", CanAddToScope: false));
            }
            else if (!srcIn && tgtIn && allSet.Contains(src) && seenTaskPortals.Add($"in:{src}"))
            {
                string title = titleById.TryGetValue(src, out var t) ? t : src;
                portals.Add(new ArchScopePortalStub(src, title, IsIncoming: true, $"↙ {title}", CanAddToScope: false));
            }
        }

        return new ArchCanvasFilterResult(mode, taskVisible, coverage, portals);
    }

    /// <summary>
    /// The anchor files of <paramref name="sub"/>'s pinned steps (<paramref name="pinnedSet"/> has room pins expanded);
    /// null when none of its steps is pinned.
    /// </summary>
    private static HashSet<string>? PinnedStepFiles(ArchSubsystemNode sub, HashSet<string> pinnedSet)
    {
        if (pinnedSet.Count == 0 || sub.Level1Graph is not { } graph) return null;
        HashSet<string>? files = null;
        foreach (var step in graph.Steps)
        {
            if (!pinnedSet.Contains(step.Id)) continue;
            files ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var anchor in step.SafeAnchors)
            {
                string rel = ArchSymbolUtilities.NormalizeRelativePath(anchor.RelativeFilePath);
                if (rel.Length > 0) files.Add(rel);
            }
        }
        return files;
    }

    private static List<string> CollectScopePatterns(IReadOnlyList<WorkspaceScopeDefinition>? scopes)
    {
        if (scopes == null || scopes.Count == 0) return new List<string>();
        return scopes
            .SelectMany(s => s.FolderPatterns ?? (IEnumerable<string>)Array.Empty<string>())
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static string BuildScopeLabel(IReadOnlyList<WorkspaceScopeDefinition>? scopes, int pinnedCount)
    {
        if (scopes is { Count: 1 }) return scopes[0].Name;
        if (scopes is { Count: > 1 }) return string.Join(", ", scopes.Select(s => s.Name));
        return pinnedCount > 0 ? "Pinned Scope" : string.Empty;
    }

    private static HashSet<string> CollectDivergenceNodeIds(IReadOnlyList<ArchDivergenceEdge>? divergences)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (divergences == null) return set;
        foreach (var d in divergences)
        {
            set.Add(d.SourceNodeId);
            set.Add(d.TargetNodeId);
        }
        return set;
    }

    private static ArchNodeAlertState MergeAlert(
        IReadOnlyDictionary<string, ArchNodeAlertState>? alertsByNodeId,
        string nodeId,
        bool hasDivergence)
    {
        var baseAlert = alertsByNodeId != null && alertsByNodeId.TryGetValue(nodeId, out var a)
            ? a
            : ArchNodeAlertState.None;
        return hasDivergence && !baseAlert.HasDivergence
            ? baseAlert with { HasDivergence = true }
            : baseAlert;
    }
}
