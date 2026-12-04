using System;
using System.Collections.Generic;
using System.Linq;
using WonderBuild.Contracts.Workspace;
using WonderBuild.Core.History;
using WonderBuild.Core.Models;

using WonderBuild.Architecture.Level0;
using WonderBuild.Architecture.Level1;
using WonderBuild.Architecture.Runs;
namespace WonderBuild.Architecture.Anchors;

/// <summary>
/// Compact cross-tab context chip linking a staged file or planned task to its Architecture node.
/// <see cref="IsMapped"/> is false for a subsystem whose flow is not mapped yet: its chip says so, so a missing step
/// reads as "no map here" rather than "no step owns this". <see cref="IsFileLevel"/> is true for a step found only
/// because it anchors the same file (no changed symbol is one of its anchors): shown muted, it says "near this step"
/// rather than claiming the change is in it.
/// </summary>
public sealed record ArchContextChip(
    string SubsystemId,
    string SubsystemTitle,
    string? StepId,
    string? StepTitle,
    bool IsMapped = true,
    bool IsFileLevel = false)
{
    public string DisplayText => !string.IsNullOrWhiteSpace(StepTitle)
        ? $"▣ {SubsystemTitle} ▸ {StepTitle}"
        : IsMapped ? $"▣ {SubsystemTitle}" : $"▣ {SubsystemTitle} · not mapped";
}

/// <summary>Live execution overlay badges (Staged, Planned, Blast Radius, Active File) for one Arch Node.</summary>
public sealed record ArchLiveContextOverlay(
    string NodeId,
    int StagedChangeCount,
    int StagedFileCount,
    IReadOnlyList<int> PlannedTaskNumbers,
    int PlannedNewFileCount,
    bool IsBlastRadius,
    bool IsActiveFile,
    IReadOnlyList<string>? StagedFiles = null)
{
    /// <summary>The workspace-relative files of the staged changes that land on this node, sorted.</summary>
    public IReadOnlyList<string> StagedFileList => StagedFiles ?? Array.Empty<string>();

    public bool HasStaged => StagedChangeCount > 0;
    public bool HasPlanned => PlannedTaskNumbers.Count > 0;

    public string? StagedBadgeText => HasStaged
        ? $"Staged: {StagedChangeCount} {(StagedChangeCount == 1 ? "change" : "changes")} · {StagedFileCount} {(StagedFileCount == 1 ? "file" : "files")}"
        : null;

    public string? PlannedBadgeText
    {
        get
        {
            if (!HasPlanned) return null;
            string numbers = string.Join(", ", PlannedTaskNumbers.Select(n => $"#{n}"));
            return PlannedNewFileCount > 0
                ? $"Planned: {numbers} (+{PlannedNewFileCount} new)"
                : $"Planned: {numbers}";
        }
    }

    public ArchNodeAlertState ToAlertState(bool hasDivergence = false) =>
        new(HasStaged, IsBlastRadius, hasDivergence, HasPlanned, IsActiveFile);
}

/// <summary>
/// Pre-indexed reverse lookup from workspace-relative file paths and symbols back to Level 0 subsystems and Level 1
/// steps. Powers <c>Staging ↔ Architecture</c> chips and live Task/Plan overlays.
/// </summary>
public sealed class ReverseAnchorIndex
{
    private readonly WorkspaceArchitectureRecord _architecture;
    private readonly ArchSubsystemMembership _membership;
    private readonly Dictionary<string, ArchSubsystemNode> _subsystemsById;
    private readonly Dictionary<string, List<(ArchSubsystemNode Subsystem, ArchStepNode Step, ArchAnchor Anchor)>> _anchorsByFile;
    private readonly Dictionary<string, HashSet<string>> _subsystemNeighbors;

    public ReverseAnchorIndex(WorkspaceArchitectureRecord architecture)
        : this(architecture, null)
    {
    }

    /// <summary>
    /// Builds the index; un-anchored files fall back to the subsystem that owns them per <paramref name="membership"/>
    /// (the pass's shared <see cref="ArchSubsystemMembership"/>, or one built for <paramref name="architecture"/>).
    /// </summary>
    public ReverseAnchorIndex(WorkspaceArchitectureRecord architecture, ArchSubsystemMembership? membership)
    {
        _architecture = architecture ?? throw new ArgumentNullException(nameof(architecture));
        _membership = membership ?? ArchSubsystemMembership.For(architecture, symbolMap: null);
        _subsystemsById = new Dictionary<string, ArchSubsystemNode>(StringComparer.OrdinalIgnoreCase);
        _anchorsByFile = new Dictionary<string, List<(ArchSubsystemNode, ArchStepNode, ArchAnchor)>>(StringComparer.OrdinalIgnoreCase);
        _subsystemNeighbors = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);

        foreach (var sub in architecture.Subsystems)
        {
            _subsystemsById.TryAdd(sub.Id, sub);

            if (sub.Level1Graph != null)
            {
                foreach (var step in sub.Level1Graph.Steps)
                {
                    foreach (var anchor in step.SafeAnchors)
                    {
                        string rel = ArchSymbolUtilities.NormalizeRelativePath(anchor.RelativeFilePath);
                        if (rel.Length == 0) continue;

                        if (!_anchorsByFile.TryGetValue(rel, out var list))
                        {
                            list = new List<(ArchSubsystemNode, ArchStepNode, ArchAnchor)>();
                            _anchorsByFile[rel] = list;
                        }
                        list.Add((sub, step, anchor));
                    }
                }
            }
        }

        foreach (var edge in architecture.SubsystemEdges)
        {
            AddNeighbor(edge.SourceId, edge.TargetId);
            AddNeighbor(edge.TargetId, edge.SourceId);
        }
    }

    private void AddNeighbor(string a, string b)
    {
        if (!_subsystemNeighbors.TryGetValue(a, out var set))
        {
            set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            _subsystemNeighbors[a] = set;
        }
        set.Add(b);
    }

    /// <summary>
    /// Resolves clickable <c>▣ Subsystem ▸ Step</c> chips for a file (and optional target symbol), most precise first:
    /// <list type="number">
    /// <item>the steps anchoring <paramref name="targetSymbol"/> itself, when any does (only those);</item>
    /// <item>else every step anchoring the file, marked <see cref="ArchContextChip.IsFileLevel"/>;</item>
    /// <item>else the subsystem owning the file, marked <see cref="ArchContextChip.IsMapped"/> false when its flow is
    /// not mapped yet.</item>
    /// </list>
    /// </summary>
    public IReadOnlyList<ArchContextChip> ResolveChipsForFile(string relativeFilePath, string? targetSymbol = null) =>
        ResolveChipsForFile(relativeFilePath, string.IsNullOrWhiteSpace(targetSymbol) ? Array.Empty<string>() : new[] { targetSymbol });

    /// <summary>
    /// As <see cref="ResolveChipsForFile(string, string?)"/> for a file changed in several symbols: the steps anchoring
    /// any of <paramref name="targetSymbols"/> when one does (only those), else the file-level and subsystem fallbacks.
    /// </summary>
    public IReadOnlyList<ArchContextChip> ResolveChipsForFile(string relativeFilePath, IEnumerable<string?> targetSymbols)
    {
        string rel = ArchSymbolUtilities.NormalizeRelativePath(relativeFilePath);
        if (rel.Length == 0) return Array.Empty<ArchContextChip>();

        var chips = new List<ArchContextChip>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (_anchorsByFile.TryGetValue(rel, out var anchored))
        {
            var targets = (targetSymbols ?? Array.Empty<string?>())
                .Where(s => !string.IsNullOrWhiteSpace(s))
                .Select(s => ArchSymbolUtilities.StripSignatureParameters(s!))
                .Where(s => s.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            // A change to one symbol of a file several steps anchor belongs to the step(s) anchoring that symbol.
            var exact = anchored.Where(a => targets.Any(t => IsSymbolMatch(a.Anchor.SymbolPath, t))).ToList();
            bool fileLevel = exact.Count == 0;
            foreach (var (sub, step, _) in fileLevel ? anchored : exact)
            {
                if (seen.Add($"{sub.Id}:{step.Id}"))
                {
                    chips.Add(new ArchContextChip(sub.Id, sub.Title, step.Id, step.Title, IsFileLevel: fileLevel));
                }
            }
        }

        if (chips.Count == 0 &&
            _membership.OwnerOf(rel) is { } ownerId &&
            _subsystemsById.TryGetValue(ownerId, out var owner) &&
            seen.Add(owner.Id))
        {
            chips.Add(new ArchContextChip(owner.Id, owner.Title, null, null, IsMapped: ArchRunScopeBuilder.HasMappedFlow(owner)));
        }

        return chips;
    }

    /// <summary>Returns 1-hop neighbor subsystem titles for Focus View neighbor pills.</summary>
    public IReadOnlyList<(string SubsystemId, string Title)> ResolveNeighborSubsystems(string subsystemId)
    {
        if (!_subsystemNeighbors.TryGetValue(subsystemId, out var neighbors) || neighbors.Count == 0)
        {
            return Array.Empty<(string, string)>();
        }

        return neighbors
            .Where(_subsystemsById.ContainsKey)
            .Select(id => (id, _subsystemsById[id].Title))
            .OrderBy(p => p.Title, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>
    /// Computes live <c>Staged</c>, <c>Planned</c>, <c>Blast Radius</c>, and <c>● Active File</c> overlays across all
    /// Level 0 subsystems and Level 1 steps.
    /// </summary>
    public IReadOnlyDictionary<string, ArchLiveContextOverlay> ComputeOverlays(
        ChangeSet? activeChangeSet = null,
        PlanRecord? activePlan = null,
        string? activeEditorRelativePath = null,
        IReadOnlyList<WorkspaceScopeDefinition>? activeFolderScopes = null)
    {
        var stagedChanges = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var stagedFiles = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        var plannedTasks = new Dictionary<string, SortedSet<int>>(StringComparer.OrdinalIgnoreCase);
        var plannedNewFiles = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        var activeFileNodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var pinnedSet = new HashSet<string>(ArchRoomPins.Expand(_architecture, _architecture.SelectedNodeIds), StringComparer.OrdinalIgnoreCase);
        var scopePatterns = (activeFolderScopes ?? Array.Empty<WorkspaceScopeDefinition>())
            .SelectMany(s => s.FolderPatterns ?? (IEnumerable<string>)Array.Empty<string>())
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .ToList();
        bool hasScope = pinnedSet.Count > 0 || scopePatterns.Count > 0;
        // Each staged file is matched against the folder scopes once, however many nodes it touches.
        Func<string, bool>? folderMatcher = scopePatterns.Count > 0
            ? ArchSymbolUtilities.MemoizePerPath(ScopePatterns.MatchAny(scopePatterns))
            : null;

        // Nodes with at least one staged touch inside the pinned scope or an active folder scope. A subsystem is in the
        // pinned scope for a touch that lands on one of its pinned steps (the pinned descendant is the touched node).
        var inScopeTouchedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // 1. Staged ChangeSet targets
        if (activeChangeSet != null)
        {
            var targets = EnumerateActiveTargets(activeChangeSet);
            foreach (var target in targets)
            {
                string rel = ArchSymbolUtilities.NormalizeRelativePath(target.FilePath);
                if (rel.Length == 0) continue;

                var chips = ResolveChipsForFile(rel, target.TargetSymbol);
                foreach (var nodeId in CollectNodeIds(chips))
                {
                    stagedChanges[nodeId] = stagedChanges.GetValueOrDefault(nodeId) + 1;
                    AddToSet(stagedFiles, nodeId, rel);
                }

                if (!hasScope) continue;
                bool fileInFolderScope = folderMatcher != null && folderMatcher(rel);
                foreach (var chip in chips)
                {
                    bool hasStep = !string.IsNullOrWhiteSpace(chip.StepId);
                    if (fileInFolderScope || (hasStep && pinnedSet.Contains(chip.StepId!)))
                    {
                        inScopeTouchedIds.Add(chip.SubsystemId);
                    }
                    if (hasStep && fileInFolderScope)
                    {
                        inScopeTouchedIds.Add(chip.StepId!);
                    }
                }
            }
        }

        // 2. Active Plan tasks (ExpectedFiles, ActualFiles, and NewFiles)
        if (activePlan != null)
        {
            foreach (var task in activePlan.Tasks)
            {
                int displayOrder = task.Order + 1;
                var files = Enumerable.Empty<string>()
                    .Concat(task.ExpectedFiles ?? Array.Empty<string>())
                    .Concat(task.ActualFiles ?? Array.Empty<string>())
                    .Concat(task.NewFiles ?? Array.Empty<string>())
                    .Select(f => ArchSymbolUtilities.NormalizeRelativePath(f))
                    .Where(f => f.Length > 0)
                    .Distinct(StringComparer.OrdinalIgnoreCase);

                var newFileSet = new HashSet<string>(
                    (task.NewFiles ?? Array.Empty<string>()).Select(f => ArchSymbolUtilities.NormalizeRelativePath(f)),
                    StringComparer.OrdinalIgnoreCase);

                foreach (var rel in files)
                {
                    var chips = ResolveChipsForFile(rel);
                    bool isNew = newFileSet.Contains(rel);
                    foreach (var nodeId in CollectNodeIds(chips))
                    {
                        AddToSortedSet(plannedTasks, nodeId, displayOrder);
                        if (isNew) AddToSet(plannedNewFiles, nodeId, rel);
                    }
                }
            }
        }

        // 3. Active open editor file
        if (!string.IsNullOrWhiteSpace(activeEditorRelativePath))
        {
            var chips = ResolveChipsForFile(activeEditorRelativePath);
            foreach (var nodeId in CollectNodeIds(chips))
            {
                activeFileNodes.Add(nodeId);
            }
        }

        // Assemble overlays
        var allTouchedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        allTouchedIds.UnionWith(stagedChanges.Keys);
        allTouchedIds.UnionWith(plannedTasks.Keys);
        allTouchedIds.UnionWith(activeFileNodes);

        var stepParentById = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var sub in _architecture.Subsystems)
        {
            if (sub.Level1Graph == null) continue;
            foreach (var step in sub.Level1Graph.Steps)
            {
                stepParentById[step.Id] = sub.Id;
            }
        }

        var overlays = new Dictionary<string, ArchLiveContextOverlay>(StringComparer.OrdinalIgnoreCase);
        foreach (var nodeId in allTouchedIds)
        {
            int changes = stagedChanges.GetValueOrDefault(nodeId);
            var files = stagedFiles.TryGetValue(nodeId, out var fSet) ? fSet : null;
            int fileCount = files?.Count ?? 0;
            var planned = plannedTasks.TryGetValue(nodeId, out var pSet) ? pSet.ToList() : new List<int>();
            int newCount = plannedNewFiles.TryGetValue(nodeId, out var nSet) ? nSet.Count : 0;
            bool isActive = activeFileNodes.Contains(nodeId);

            // Blast Radius: a staged node outside every pinned node (itself, its parent, or a pinned step of it that the
            // change touched) and every active folder scope.
            bool isBlastRadius = false;
            if (changes > 0 && hasScope)
            {
                bool pinnedHit = pinnedSet.Contains(nodeId) ||
                                 (stepParentById.TryGetValue(nodeId, out var parentId) && pinnedSet.Contains(parentId));
                isBlastRadius = !pinnedHit && !inScopeTouchedIds.Contains(nodeId);
            }

            overlays[nodeId] = new ArchLiveContextOverlay(
                NodeId: nodeId,
                StagedChangeCount: changes,
                StagedFileCount: fileCount,
                PlannedTaskNumbers: planned,
                PlannedNewFileCount: newCount,
                IsBlastRadius: isBlastRadius,
                IsActiveFile: isActive,
                StagedFiles: files?.OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList());
        }

        return overlays;
    }

    private static IEnumerable<MutationTarget> EnumerateActiveTargets(ChangeSet changeSet)
    {
        if (changeSet.DirectTargets is { Count: > 0 })
        {
            return changeSet.DirectTargets;
        }

        if (changeSet.Alternatives is { Count: > 0 })
        {
            var recommended = changeSet.Alternatives.FirstOrDefault(a => a.IsRecommended) ?? changeSet.Alternatives[0];
            return recommended.Targets ?? Array.Empty<MutationTarget>();
        }

        return Array.Empty<MutationTarget>();
    }

    private static IEnumerable<string> CollectNodeIds(IReadOnlyList<ArchContextChip> chips)
    {
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var chip in chips)
        {
            ids.Add(chip.SubsystemId);
            if (!string.IsNullOrWhiteSpace(chip.StepId))
            {
                ids.Add(chip.StepId);
            }
        }
        return ids;
    }

    private static bool IsSymbolMatch(string anchorSymbolPath, string normalizedTarget)
    {
        if (string.IsNullOrWhiteSpace(anchorSymbolPath) || string.IsNullOrWhiteSpace(normalizedTarget)) return false;
        string anchorBase = ArchSymbolUtilities.StripSignatureParameters(anchorSymbolPath);
        return string.Equals(anchorBase, normalizedTarget, StringComparison.OrdinalIgnoreCase) ||
               anchorBase.EndsWith("." + normalizedTarget, StringComparison.OrdinalIgnoreCase) ||
               normalizedTarget.EndsWith("." + anchorBase, StringComparison.OrdinalIgnoreCase);
    }

    private static void AddToSet(Dictionary<string, HashSet<string>> dict, string key, string value)
    {
        if (!dict.TryGetValue(key, out var set))
        {
            set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            dict[key] = set;
        }
        set.Add(value);
    }

    private static void AddToSortedSet(Dictionary<string, SortedSet<int>> dict, string key, int value)
    {
        if (!dict.TryGetValue(key, out var set))
        {
            set = new SortedSet<int>();
            dict[key] = set;
        }
        set.Add(value);
    }
}
