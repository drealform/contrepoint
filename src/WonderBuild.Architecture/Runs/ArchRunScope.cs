using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using WonderBuild.Contracts.Workspace;
using WonderBuild.Core.Ipc;

using WonderBuild.Architecture.Anchors;
using WonderBuild.Architecture.Level0;
using WonderBuild.Architecture.Level1;
namespace WonderBuild.Architecture.Runs;

/// <summary>
/// What the user pinned for one run: a snapshot of the architecture record, the pinned node ids, the requested mode and
/// the focus node ids (Plan here / Task here: one-shot, never stored; they scope the run like pins). Built by the shell without any workspace I/O; the pipeline resolves it
/// against the run's symbol map with <see cref="ArchRunScopeBuilder.Resolve"/>, so file checks always see the live
/// workspace. Null when <c>UserSettings.EnableArchitectureDag</c> is false or nothing is pinned.
/// </summary>
public sealed record ArchScopeSelection(
    WorkspaceArchitectureRecord Architecture,
    IReadOnlyList<string> NodeIds,
    ArchNodeScopeMode Mode,
    IReadOnlyList<string>? FocusNodeIds = null)
{
    /// <summary>The pins and the focus ids together, distinct, a pinned room as its steps: every node that scopes this run.</summary>
    public IReadOnlyList<string> ScopedNodeIds => ArchRoomPins.Expand(Architecture, NodeIds.Concat(FocusNodeIds ?? Array.Empty<string>()));
}

/// <summary>
/// A pinned scope resolved against one symbol map: the anchored files (capped at
/// <see cref="ArchRunScopeBuilder.MaxSeededFiles"/>; Strict Node loads them in full, Seeded only names them in the T1
/// text and lets Phase 0 pick), the T1 <c>ArchitecturalScope</c> text, and why Strict Node, if
/// requested, has to run as Seeded. <see cref="ContractOutlinePaths"/> are the 1-hop contract files Strict Node shows as
/// outlines only (never full text), capped at <see cref="ArchRunScopeBuilder.MaxContractOutlineFiles"/>.
/// <see cref="CodeGenScopeText"/> is the compact part code generation gets: only the pinned invariants and the
/// avoid rules (null when there are none), because that tail repeats, uncached, on every per-change call.
/// </summary>
public sealed record ArchRunScope(
    IReadOnlyList<string> SelectedNodeIds,
    ArchNodeScopeMode RequestedMode,
    IReadOnlyList<string> SeededFilePaths,
    string? ArchitecturalScopeText,
    string? StrictNodeDowngradeReason = null,
    int TrimmedFileCount = 0,
    IReadOnlyList<string>? ContractOutlinePaths = null,
    int TrimmedContractOutlineCount = 0,
    string? CodeGenScopeText = null)
{
    public IReadOnlyList<string> SafeContractOutlinePaths => ContractOutlinePaths ?? Array.Empty<string>();

    public ArchNodeScopeMode EffectiveMode =>
        RequestedMode == ArchNodeScopeMode.StrictNode && !string.IsNullOrWhiteSpace(StrictNodeDowngradeReason)
            ? ArchNodeScopeMode.Seeded
            : RequestedMode;

    public bool WasDowngradedFromStrict =>
        RequestedMode == ArchNodeScopeMode.StrictNode && EffectiveMode == ArchNodeScopeMode.Seeded;

    /// <summary>
    /// What a log line or hint says before <see cref="StrictNodeDowngradeReason"/> (the reasons alone) when Only these
    /// (Strict Node) could not be used and the run looked around (Seeded) instead.
    /// </summary>
    public const string OnlyTheseFallbackPrefix = "Only these isn't possible, so the run looks around:";
}

/// <summary>
/// Resolves pinned (and focused) Arch Nodes into an <see cref="ArchRunScope"/>.
/// <para>
/// A pin works as a folder scope: every pinned subsystem's folders (a pinned step's: its subsystem's) become part of the
/// run's folder scope (<see cref="FolderScopeFor"/>, applied by the shell), so Phase 0 searches there. Seeded adds no
/// files of its own: T1 names each pinned step's anchored files, and Phase 0 picks what the task needs. Files come only
/// from Level 1 step anchors: a pinned step's own, a pinned subsystem's mapped steps'. Strict Node loads them in full and
/// needs them, so a subsystem without a Level 1 map runs as Seeded.
/// </para>
/// <para>
/// 1-hop contracts, for Strict Node's outline-only hydration: a pinned step contributes the anchored files of its Level 1
/// neighbor steps; a pinned subsystem contributes the files declaring its Level 0 edges' contract type names (a name
/// declared in several files is skipped) and its portals' target step anchors. Only files the symbol map holds count,
/// seeded files are left out, and the list is capped at <see cref="MaxContractOutlineFiles"/>.
/// </para>
/// <para>
/// Strict Node runs as Seeded, visibly, when any pinned node has no anchors, has a Broken anchor
/// (file or symbol missing from the symbol map), or when nothing resolves to a file.
/// </para>
/// </summary>
public static class ArchRunScopeBuilder
{
    /// <summary>The most anchored files one pinned scope may seed into a run.</summary>
    public const int MaxSeededFiles = 16;

    /// <summary>The most 1-hop contract files one pinned scope may add to a Strict Node run as outlines.</summary>
    public const int MaxContractOutlineFiles = 12;

    /// <summary>The most mapped steps a pinned subsystem lists, with their files, in the scope text.</summary>
    public const int MaxListedSteps = 24;

    /// <summary>Resolves <paramref name="selection"/> against <paramref name="symbolMap"/> (null: no file checks).</summary>
    public static ArchRunScope? Resolve(ArchScopeSelection? selection, WorkspaceSymbolMapPayload? symbolMap) =>
        selection == null
            ? null
            : Build(true, selection.Architecture, symbolMap, selection.NodeIds, selection.Mode, selection.FocusNodeIds);

    /// <summary>
    /// Builds an <see cref="ArchRunScope"/> for a Task or Plan run. Returns null when
    /// <paramref name="enableArchitectureDag"/> is false or when no nodes are selected.
    /// </summary>
    public static ArchRunScope? Build(
        bool enableArchitectureDag,
        WorkspaceArchitectureRecord? architecture,
        WorkspaceSymbolMapPayload? symbolMap,
        IReadOnlyList<string>? selectedNodeIds = null,
        ArchNodeScopeMode? modeOverride = null,
        IReadOnlyList<string>? focusNodeIds = null)
    {
        if (!enableArchitectureDag || architecture == null)
        {
            return null;
        }

        var rawPins = (selectedNodeIds ?? architecture.SelectedNodeIds ?? Array.Empty<string>())
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        // A pinned room is its steps as they are now (ArchRoomPins), so a room remapped since pinning stays whole.
        var pinnedRooms = rawPins.Where(ArchRoomPins.IsRoomPin).Select(id => ArchRoomPins.Resolve(architecture, id)).OfType<(ArchSubsystemNode Subsystem, ArchRoomTree Tree, ArchRoom Room)>().ToList();
        var pinnedIds = ArchRoomPins.Expand(architecture, rawPins).ToList();
        var focusIds = ArchRoomPins.Expand(architecture, focusNodeIds).ToList();

        var forbiddenRules = ArchForbiddenEdges.Describe(architecture);
        if (pinnedIds.Count == 0 && focusIds.Count == 0)
        {
            // Forbidden dependencies apply to every run, pinned or not: a rules-only scope that adds nothing to discovery
            // or planning and only the rule lines to code generation.
            return forbiddenRules.Count == 0
                ? null
                : new ArchRunScope(
                    SelectedNodeIds: Array.Empty<string>(),
                    RequestedMode: ArchNodeScopeMode.Seeded,
                    SeededFilePaths: Array.Empty<string>(),
                    ArchitecturalScopeText: null,
                    CodeGenScopeText: BuildCodeGenText(Array.Empty<string>(), new(), new(), forbiddenRules));
        }

        var requestedMode = modeOverride ?? architecture.NodeScopeMode;
        var subById = new Dictionary<string, ArchSubsystemNode>(StringComparer.OrdinalIgnoreCase);
        var stepById = new Dictionary<string, (ArchSubsystemNode Subsystem, ArchStepNode Step)>(StringComparer.OrdinalIgnoreCase);
        foreach (var sub in architecture.Subsystems)
        {
            subById.TryAdd(sub.Id, sub);
            if (sub.Level1Graph == null) continue;
            foreach (var step in sub.Level1Graph.Steps)
            {
                stepById.TryAdd(step.Id, (sub, step));
            }
        }

        var ctx = new ResolveContext(architecture, BuildOutlineIndex(symbolMap), stepById);
        ctx.Text.AppendLine("=== ARCHITECTURAL SCOPE & INVARIANTS ===");
        // A pinned room is named once, so its steps below read as one part of the project.
        foreach (var (roomSub, _, room) in pinnedRooms)
        {
            ctx.Text.AppendLine($"Room: {roomSub.Title} ▸ {room.Title} ({room.StepCount} step{(room.StepCount == 1 ? string.Empty : "s")}, listed below)");
        }

        var resolvedIds = new List<string>();
        var scopedIds = pinnedIds.Concat(focusIds).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        foreach (var id in scopedIds)
        {
            if (subById.TryGetValue(id, out var sub))
            {
                resolvedIds.Add(sub.Id);
                AppendSubsystemSection(ctx, sub);
            }
            else if (stepById.TryGetValue(id, out var pair))
            {
                resolvedIds.Add(pair.Step.Id);
                AppendStepSection(ctx, pair.Subsystem, pair.Step);
            }
        }

        if (resolvedIds.Count == 0)
        {
            return forbiddenRules.Count == 0
                ? null
                : new ArchRunScope(
                    SelectedNodeIds: Array.Empty<string>(),
                    RequestedMode: ArchNodeScopeMode.Seeded,
                    SeededFilePaths: Array.Empty<string>(),
                    ArchitecturalScopeText: null,
                    CodeGenScopeText: BuildCodeGenText(Array.Empty<string>(), new(), new(), forbiddenRules));
        }

        if (ctx.SeededFiles.Count == 0 && ctx.DowngradeReasons.Count == 0)
        {
            ctx.DowngradeReasons.Add("Pinned nodes resolved to 0 anchored files.");
        }

        if (OutOfScopeLine(architecture, scopedIds, subById, stepById) is { } outside)
        {
            ctx.Text.AppendLine(outside);
        }

        ctx.Text.Append("========================================");

        int trimmed = Math.Max(0, ctx.SeededFiles.Count - MaxSeededFiles);
        var seeded = ctx.SeededFiles.Take(MaxSeededFiles).ToList();

        // Outline-only files: anchored files the seed cap trimmed come first (they are the pinned scope itself), then the
        // 1-hop contracts; never a file already loaded in full; capped. A pinned file that is neither full text nor an
        // outline would leave Strict Node blind to part of its own scope, so Strict then runs as Seeded (Phase 0 picks).
        var trimmedSeeds = ctx.SeededFiles.Skip(MaxSeededFiles).ToList();
        var outlineCandidates = trimmedSeeds
            .Concat(ctx.ContractCandidates.Where(path => !ctx.SeenFiles.Contains(path)))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        var contractOutlines = outlineCandidates.Take(MaxContractOutlineFiles).ToList();
        int trimmedContracts = Math.Max(0, outlineCandidates.Count - MaxContractOutlineFiles);

        int unseenPinned = trimmedSeeds.Count(path => !contractOutlines.Contains(path, StringComparer.OrdinalIgnoreCase));
        if (unseenPinned > 0)
        {
            ctx.DowngradeReasons.Add(
                $"The pinned steps have {ctx.SeededFiles.Count} files; Only these reads at most {MaxSeededFiles + MaxContractOutlineFiles} ({MaxSeededFiles} in full, {MaxContractOutlineFiles} as outlines). Pin fewer steps.");
        }

        string? downgradeReason = ctx.DowngradeReasons.Count > 0
            ? string.Join(" ", ctx.DowngradeReasons.Distinct(StringComparer.Ordinal))
            : null;

        return new ArchRunScope(
            SelectedNodeIds: resolvedIds,
            RequestedMode: requestedMode,
            SeededFilePaths: seeded,
            ArchitecturalScopeText: ctx.Text.ToString(),
            StrictNodeDowngradeReason: downgradeReason,
            TrimmedFileCount: trimmed,
            ContractOutlinePaths: contractOutlines,
            TrimmedContractOutlineCount: trimmedContracts,
            CodeGenScopeText: BuildCodeGenText(resolvedIds, subById, stepById, forbiddenRules));
    }

    /// <summary>
    /// The rules code generation must obey, one line each: pinned invariants (step, its subsystem, pinned subsystem),
    /// and every forbidden Level 0 dependency. Behaviour summaries, flows and contracts stay in discovery
    /// and planning. Null when nothing applies.
    /// </summary>
    private static string? BuildCodeGenText(
        IReadOnlyList<string> resolvedIds,
        Dictionary<string, ArchSubsystemNode> subById,
        Dictionary<string, (ArchSubsystemNode Subsystem, ArchStepNode Step)> stepById,
        IReadOnlyList<(string Key, string SourceId, string TargetId, string Text)> forbiddenRules)
    {
        var lines = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        void Add(string label, string? invariant)
        {
            if (string.IsNullOrWhiteSpace(invariant)) return;
            string line = $"- {label}: {invariant.Trim()}";
            if (seen.Add(line)) lines.Add(line);
        }

        foreach (var id in resolvedIds)
        {
            if (subById.TryGetValue(id, out var sub))
            {
                Add(sub.Title, sub.InvariantNote);
            }
            else if (stepById.TryGetValue(id, out var pair))
            {
                Add($"{pair.Subsystem.Title} ▸ {pair.Step.Title}", pair.Step.InvariantNote);
                Add(pair.Subsystem.Title, pair.Subsystem.InvariantNote);
            }
        }

        foreach (var rule in forbiddenRules)
        {
            string line = $"- Avoid a new dependency: {rule.Text} (prefer code that keeps them apart; add one only when the task cannot be done otherwise)";
            if (seen.Add(line)) lines.Add(line);
        }

        return lines.Count == 0
            ? null
            : "=== PINNED ARCHITECTURAL INVARIANTS (the changes must keep these) ===\n" + string.Join("\n", lines);
    }

    /// <summary>
    /// A subsystem has a mapped flow: a Level 1 graph with at least one step. The one test for "mapped"
    /// (run scope, chips' "not mapped").
    /// </summary>
    public static bool HasMappedFlow(ArchSubsystemNode subsystem) =>
        subsystem.Level1Graph?.Steps.Count > 0;

    /// <summary>The most subsystem titles the out-of-scope line names; the rest are counted.</summary>
    public const int MaxOutOfScopeTitles = 20;

    /// <summary>
    /// The escape hatch of a scoped run, for discovery and planning: one line naming the subsystems the pins leave out
    /// ("Outside this scope (not loaded): Persistence, Hands. If the task needs one of them, say so in a challenge
    /// instead of guessing its code."). The model knows they exist and asks instead of inventing their contracts. Pins
    /// and focus ids both count as in scope; test-suite subsystems are not named. Null when nothing is pinned
    /// or nothing is left out.
    /// </summary>
    private static string? OutOfScopeLine(
        WorkspaceArchitectureRecord architecture,
        IReadOnlyList<string> scopedIds,
        Dictionary<string, ArchSubsystemNode> subById,
        Dictionary<string, (ArchSubsystemNode Subsystem, ArchStepNode Step)> stepById)
    {
        var inScope = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var id in scopedIds)
        {
            if (subById.TryGetValue(id, out var sub)) inScope.Add(sub.Id);
            else if (stepById.TryGetValue(id, out var pair)) inScope.Add(pair.Subsystem.Id);
        }
        if (inScope.Count == 0) return null;

        var outside = architecture.Subsystems
            .Where(s => s.Tier != ArchSubsystemTier.TestSuite && !inScope.Contains(s.Id))
            .Select(s => s.Title)
            .Where(t => !string.IsNullOrWhiteSpace(t))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (outside.Count == 0) return null;

        string names = string.Join(", ", outside.Take(MaxOutOfScopeTitles));
        if (outside.Count > MaxOutOfScopeTitles) names += $", +{outside.Count - MaxOutOfScopeTitles} more";
        return $"Outside this scope (not loaded): {names}. If the task needs one of them, say so in a challenge instead of guessing its code.";
    }

    /// <summary>The most invariant lines of touched (not pinned) nodes one code-generation pass gets.</summary>
    public const int MaxTouchedInvariantLines = 8;

    /// <summary>
    /// The rules one code-generation pass gets: <paramref name="pinnedText"/> (the run's
    /// <see cref="ArchRunScope.CodeGenScopeText"/>) plus the invariants of the subsystems and steps the pass's changes land
    /// on, pinned or not, so a rule noted on a node applies whenever a change touches it. A file maps to the steps that
    /// anchor it and to the subsystem that owns it (a planned new file too); lines the pinned part already has are
    /// skipped; capped at <see cref="MaxTouchedInvariantLines"/>. Returns <paramref name="pinnedText"/> unchanged when
    /// no touched node has an invariant.
    /// </summary>
    public static string? CodeGenTextForChanges(
        string? pinnedText,
        WorkspaceArchitectureRecord? architecture,
        WorkspaceSymbolMapPayload? symbolMap,
        IEnumerable<string> changedFiles)
    {
        if (architecture == null || !HasAnyInvariant(architecture)) return pinnedText;

        var subById = new Dictionary<string, ArchSubsystemNode>(StringComparer.OrdinalIgnoreCase);
        var stepById = new Dictionary<string, ArchStepNode>(StringComparer.OrdinalIgnoreCase);
        foreach (var sub in architecture.Subsystems)
        {
            subById.TryAdd(sub.Id, sub);
            foreach (var step in sub.Level1Graph?.Steps ?? Array.Empty<ArchStepNode>()) stepById.TryAdd(step.Id, step);
        }

        var roots = symbolMap == null ? null : WorkspaceSymbolFormatter.NormalizeRoots(symbolMap.WorkspaceRoot, symbolMap.WorkspaceRoots);
        var index = new ReverseAnchorIndex(architecture, ArchSubsystemMembership.For(architecture, symbolMap));
        var lines = new List<string>();

        void Add(string label, string? invariant)
        {
            if (string.IsNullOrWhiteSpace(invariant) || lines.Count >= MaxTouchedInvariantLines) return;
            string note = invariant.Trim();
            string line = $"- {label}: {note}";
            if (!PinnedTextHas(pinnedText, label, note) && !lines.Contains(line)) lines.Add(line);
        }

        foreach (var file in changedFiles.Where(f => !string.IsNullOrWhiteSpace(f)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            string rel = ArchSymbolUtilities.NormalizeRelativePath(file, roots);
            if (rel.Length == 0) continue;
            foreach (var chip in index.ResolveChipsForFile(rel))
            {
                if (!subById.TryGetValue(chip.SubsystemId, out var sub)) continue;
                if (chip.StepId != null && stepById.TryGetValue(chip.StepId, out var step))
                {
                    Add($"{sub.Title} ▸ {step.Title}", step.InvariantNote);
                }
                Add(sub.Title, sub.InvariantNote);
            }
        }

        if (lines.Count == 0) return pinnedText;
        string touched = "=== INVARIANTS OF THE PARTS THESE CHANGES TOUCH (keep these too) ===\n" + string.Join("\n", lines);
        return pinnedText == null ? touched : pinnedText + "\n\n" + touched;
    }

    /// <summary>
    /// Whether the pinned part already states <paramref name="note"/> for <paramref name="label"/>, in either of the forms
    /// <see cref="BuildCodeGenText"/> writes: "- label: note". The label must be followed by its delimiter, so "Core"
    /// never matches a line of "Core.Orchestration"; the note is matched whole, so a note spanning several lines matches
    /// too.
    /// </summary>
    private static bool PinnedTextHas(string? pinnedText, string label, string note) =>
        !string.IsNullOrEmpty(pinnedText) && pinnedText.Contains($"- {label}: {note}", StringComparison.Ordinal);

    /// <summary>True when any subsystem or step of <paramref name="architecture"/> carries an invariant note.</summary>
    public static bool HasAnyInvariant(WorkspaceArchitectureRecord architecture) =>
        architecture.Subsystems.Any(s =>
            !string.IsNullOrWhiteSpace(s.InvariantNote) ||
            s.Level1Graph?.Steps.Any(st => !string.IsNullOrWhiteSpace(st.InvariantNote)) == true);

    /// <summary>
    /// The folders of the pinned (or focused) subsystems and of the subsystems owning pinned (or focused) steps: the part
    /// of "the scope the user set" that pins and focus add, for marking staged changes outside it. Empty with neither.
    /// </summary>
    public static IReadOnlyList<string> PinnedFolderPatterns(ArchScopeSelection? selection)
    {
        if (selection?.ScopedNodeIds is not { Count: > 0 } scoped) return Array.Empty<string>();
        var pinned = new HashSet<string>(scoped, StringComparer.OrdinalIgnoreCase);
        return selection.Architecture.Subsystems
            .Where(s => s.FolderPatterns is { Count: > 0 } &&
                        (pinned.Contains(s.Id) || s.Level1Graph?.Steps.Any(st => pinned.Contains(st.Id)) == true))
            .SelectMany(NarrowingPatterns)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>
    /// A subsystem's folder patterns that narrow anything: blank ones and the whole-workspace patterns of a
    /// workspace-root project ("**") are left out, so pinning that project never widens a scope to the whole repository.
    /// </summary>
    private static IEnumerable<string> NarrowingPatterns(ArchSubsystemNode subsystem) =>
        (subsystem.FolderPatterns ?? Array.Empty<string>())
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Select(p => p.Trim())
            .Where(p => p.Trim('/', '\\', '*', '.').Length > 0);

    /// <summary>
    /// The folder scope of a run with pinned (or focused, which counts the same) nodes: a pin works as a folder scope.
    /// The folders of every pinned subsystem and of the subsystems owning pinned steps join the folder scopes the user
    /// selected (<paramref name="folderPatterns"/> null means the whole workspace), mapped or not, so Phase 0 searches
    /// there and picks the files. With any folder scope, the anchor files of pinned steps that no folder covers join it as
    /// exact paths. Returns the given patterns and names unchanged when nothing pinned narrows or adds a file.
    /// </summary>
    public static (IReadOnlyList<string>? Patterns, IReadOnlyList<string> Names) FolderScopeFor(
        ArchScopeSelection? selection,
        IReadOnlyList<string>? folderPatterns,
        IReadOnlyList<string> folderScopeNames)
    {
        if (selection?.ScopedNodeIds is not { Count: > 0 } scoped) return (folderPatterns, folderScopeNames);

        var pinned = new HashSet<string>(scoped, StringComparer.OrdinalIgnoreCase);
        var involved = new List<ArchSubsystemNode>();
        foreach (var sub in selection.Architecture.Subsystems)
        {
            if (sub.FolderPatterns is not { Count: > 0 }) continue;
            bool subPinned = pinned.Contains(sub.Id);
            bool stepPinned = sub.Level1Graph?.Steps.Any(s => pinned.Contains(s.Id)) == true;
            if (!subPinned && !stepPinned) continue;
            // A subsystem whose folders cover the whole workspace (or none) narrows nothing.
            if (!NarrowingPatterns(sub).Any()) continue;
            involved.Add(sub);
        }

        // Searching the whole workspace already sees every pinned file.
        if (involved.Count == 0 && folderPatterns == null) return (folderPatterns, folderScopeNames);

        var patterns = (folderPatterns ?? Array.Empty<string>())
            .Concat(involved.SelectMany(NarrowingPatterns))
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        // A pinned step's own files are in scope even where no folder covers them: a step of a workspace-root project
        // ("**", which narrows nothing), or one anchored outside its project's folders. The scope text tells Phase 0 to
        // pick them, so its outline must show them. Added as exact paths, only where no pattern matches already.
        var inScope = ScopePatterns.MatchAny(patterns);
        var missing = selection.Architecture.Subsystems
            .SelectMany(s => s.Level1Graph?.Steps ?? Array.Empty<ArchStepNode>())
            .Where(st => pinned.Contains(st.Id))
            .SelectMany(st => st.SafeAnchors)
            .Select(a => ArchSymbolUtilities.NormalizeRelativePath(a.RelativeFilePath))
            .Where(f => f.Length > 0 && !inScope(f))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (involved.Count == 0 && missing.Count == 0) return (folderPatterns, folderScopeNames);
        patterns.AddRange(missing);
        var names = folderScopeNames
            .Concat(involved.Select(s => $"▣ {s.Title}"))
            .Distinct(StringComparer.Ordinal)
            .ToList();
        return (patterns, names);
    }

    private sealed class ResolveContext(
        WorkspaceArchitectureRecord architecture,
        Dictionary<string, FileSymbolOutline>? outlines,
        Dictionary<string, (ArchSubsystemNode Subsystem, ArchStepNode Step)> stepById)
    {
        private Dictionary<string, HashSet<string>>? _typeIndex;

        public WorkspaceArchitectureRecord Architecture { get; } = architecture;

        /// <summary>Outlines by workspace-relative path; null when no symbol map is known (no file checks).</summary>
        public Dictionary<string, FileSymbolOutline>? Outlines { get; } = outlines;

        public Dictionary<string, (ArchSubsystemNode Subsystem, ArchStepNode Step)> StepById { get; } = stepById;

        public StringBuilder Text { get; } = new();
        public List<string> SeededFiles { get; } = new();
        public HashSet<string> SeenFiles { get; } = new(StringComparer.OrdinalIgnoreCase);
        public List<string> DowngradeReasons { get; } = new();

        /// <summary>1-hop contract files found so far, verified against the symbol map; deduplicated at the end.</summary>
        public List<string> ContractCandidates { get; } = new();

        /// <summary>Workspace-relative files declaring each top-level type name (built on first use).</summary>
        public Dictionary<string, HashSet<string>> TypeIndex => _typeIndex ??= BuildTypeIndex(Outlines);

        /// <summary>Adds <paramref name="relativePath"/> as a contract candidate when the symbol map holds it.</summary>
        public void AddContractCandidate(string relativePath)
        {
            string rel = ArchSymbolUtilities.NormalizeRelativePath(relativePath);
            if (rel.Length > 0 && Outlines != null && Outlines.ContainsKey(rel)) ContractCandidates.Add(rel);
        }
    }

    private static Dictionary<string, HashSet<string>> BuildTypeIndex(Dictionary<string, FileSymbolOutline>? outlines)
    {
        var index = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        if (outlines == null) return index;
        foreach (var (rel, outline) in outlines)
        {
            foreach (var type in ArchSymbolUtilities.EnumerateTopLevelTypes(outline.Symbols))
            {
                string name = ArchSymbolUtilities.StripSignatureParameters(type.Name);
                if (name.Length == 0) continue;
                if (!index.TryGetValue(name, out var files))
                {
                    files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    index[name] = files;
                }
                files.Add(rel);
            }
        }
        return index;
    }

    /// <summary>Adds the anchored files of <paramref name="step"/> as contract candidates.</summary>
    private static void AddStepAnchorsAsContracts(ResolveContext ctx, ArchStepNode step)
    {
        foreach (var anchor in step.SafeAnchors)
        {
            ctx.AddContractCandidate(anchor.RelativeFilePath);
        }
    }

    private static Dictionary<string, FileSymbolOutline>? BuildOutlineIndex(WorkspaceSymbolMapPayload? symbolMap)
    {
        if (symbolMap == null) return null;
        var roots = WorkspaceSymbolFormatter.NormalizeRoots(symbolMap.WorkspaceRoot, symbolMap.WorkspaceRoots);
        var index = new Dictionary<string, FileSymbolOutline>(StringComparer.OrdinalIgnoreCase);
        foreach (var outline in symbolMap.Outlines)
        {
            string rel = ArchSymbolUtilities.NormalizeRelativePath(outline.FilePath, roots);
            if (rel.Length > 0) index[rel] = outline;
        }
        return index;
    }

    private static void AppendSubsystemSection(ResolveContext ctx, ArchSubsystemNode sub)
    {
        var sb = ctx.Text;
        sb.AppendLine($"[Subsystem] {sub.Title} ({string.Join(", ", sub.FolderPatterns)})");
        if (!string.IsNullOrWhiteSpace(sub.Summary))
            sb.AppendLine($"  Summary: {sub.Summary}");
        if (!string.IsNullOrWhiteSpace(sub.InvariantNote))
            sb.AppendLine($"  Invariant: {sub.InvariantNote}");

        var mappedSteps = sub.Level1Graph?.Steps;
        if (mappedSteps is not { Count: > 0 })
        {
            ctx.DowngradeReasons.Add($"'{sub.Title}' has no Level 1 map (Map flow) yet, so there is no pinned code to read; the run searches its folders instead.");
        }
        else
        {
            // Each step names its files, so Phase 0 knows where the pinned behaviour lives and picks among them itself.
            sb.AppendLine("  Mapped Steps:");
            for (int i = 0; i < mappedSteps.Count; i++)
            {
                var step = mappedSteps[i];
                // SeedAnchors seeds the step's files; the names come from the anchors themselves, not from the
                // "path:symbol" labels (a path may hold ':').
                SeedAnchors(ctx, step);
                var files = step.SafeAnchors.Select(a => ArchSymbolUtilities.NormalizeRelativePath(a.RelativeFilePath))
                    .Where(f => f.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                if (i < MaxListedSteps)
                    sb.AppendLine(files.Count > 0 ? $"    - {step.Title}: {string.Join(", ", files)}" : $"    - {step.Title}");
            }
            if (mappedSteps.Count > MaxListedSteps)
                sb.AppendLine($"    - … {mappedSteps.Count - MaxListedSteps} more step(s)");
        }

        var neighborContracts = ctx.Architecture.SubsystemEdges
            .Where(e => string.Equals(e.SourceId, sub.Id, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(e.TargetId, sub.Id, StringComparison.OrdinalIgnoreCase))
            .Select(e =>
            {
                bool outgoing = string.Equals(e.SourceId, sub.Id, StringComparison.OrdinalIgnoreCase);
                string otherId = outgoing ? e.TargetId : e.SourceId;
                string otherTitle = ctx.Architecture.Subsystems.FirstOrDefault(s => string.Equals(s.Id, otherId, StringComparison.OrdinalIgnoreCase))?.Title ?? otherId;
                string contracts = e.ReferencedContracts is { Count: > 0 }
                    ? $" ({string.Join(", ", e.ReferencedContracts.Take(6))})"
                    : string.Empty;
                return outgoing ? $"-> {otherTitle}{contracts}" : $"<- {otherTitle}{contracts}";
            })
            .Take(8)
            .ToList();

        if (neighborContracts.Count > 0)
        {
            sb.AppendLine($"  1-Hop Contracts: {string.Join("; ", neighborContracts)}");
        }

        AddSubsystemContractCandidates(ctx, sub);
    }

    /// <summary>
    /// The files declaring the contracts of <paramref name="sub"/>'s Level 0 edges (a name declared in several files is
    /// ambiguous and skipped), then its Level 1 portals' target step anchors.
    /// </summary>
    private static void AddSubsystemContractCandidates(ResolveContext ctx, ArchSubsystemNode sub)
    {
        if (ctx.Outlines == null) return;

        foreach (var edge in ctx.Architecture.SubsystemEdges)
        {
            if (!string.Equals(edge.SourceId, sub.Id, StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(edge.TargetId, sub.Id, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            foreach (var contract in edge.ReferencedContracts ?? Array.Empty<string>())
            {
                if (UniqueDeclaringFile(ctx, contract) is { } file) ctx.AddContractCandidate(file);
            }
        }

        foreach (var portal in sub.Level1Graph?.Portals ?? Array.Empty<ArchExternalPortal>())
        {
            if (!string.IsNullOrWhiteSpace(portal.TargetStepId) && ctx.StepById.TryGetValue(portal.TargetStepId, out var target))
            {
                AddStepAnchorsAsContracts(ctx, target.Step);
            }
        }
    }

    /// <summary>The one workspace-relative file declaring the type <paramref name="contract"/> names; null when none or several do.</summary>
    private static string? UniqueDeclaringFile(ResolveContext ctx, string contract)
    {
        string name = ArchSymbolUtilities.StripSignatureParameters(contract);
        return name.Length > 0 && ctx.TypeIndex.TryGetValue(name, out var files) && files.Count == 1 ? files.First() : null;
    }

    private static void AppendStepSection(ResolveContext ctx, ArchSubsystemNode subsystem, ArchStepNode step)
    {
        var sb = ctx.Text;
        sb.AppendLine($"[Step ({step.Kind})] {subsystem.Title} ▸ {step.Title}");
        if (!string.IsNullOrWhiteSpace(step.BehaviorSummary))
            sb.AppendLine($"  Behavior: {step.BehaviorSummary}");
        if (!string.IsNullOrWhiteSpace(step.InvariantNote))
            sb.AppendLine($"  Invariant: {step.InvariantNote}");
        if (!string.IsNullOrWhiteSpace(subsystem.InvariantNote))
            sb.AppendLine($"  Subsystem Invariant: {subsystem.InvariantNote}");

        if (step.SafeAnchors.Count == 0)
        {
            ctx.DowngradeReasons.Add($"'{step.Title}' is unanchored.");
        }
        else
        {
            var anchorLabels = SeedAnchors(ctx, step);
            if (anchorLabels.Count > 0)
            {
                sb.AppendLine($"  Anchors: {string.Join(", ", anchorLabels)}");
            }
        }

        if (subsystem.Level1Graph != null)
        {
            var neighbors = subsystem.Level1Graph.Edges
                .Where(e => string.Equals(e.SourceStepId, step.Id, StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(e.TargetStepId, step.Id, StringComparison.OrdinalIgnoreCase))
                .Select(e =>
                {
                    bool outgoing = string.Equals(e.SourceStepId, step.Id, StringComparison.OrdinalIgnoreCase);
                    string otherId = outgoing ? e.TargetStepId : e.SourceStepId;
                    string otherTitle = subsystem.Level1Graph.Steps.FirstOrDefault(s => string.Equals(s.Id, otherId, StringComparison.OrdinalIgnoreCase))?.Title ?? otherId;
                    string cond = !string.IsNullOrWhiteSpace(e.ConditionLabel) ? $" [{e.ConditionLabel}]" : string.Empty;
                    return outgoing ? $"-> {otherTitle}{cond}" : $"<- {otherTitle}{cond}";
                })
                .Take(8)
                .ToList();

            if (neighbors.Count > 0)
            {
                sb.AppendLine($"  1-Hop Flow: {string.Join("; ", neighbors)}");
            }

            // The neighbors' anchored files become contract outlines (outline only, never full text).
            foreach (var edge in subsystem.Level1Graph.Edges)
            {
                string? otherId = string.Equals(edge.SourceStepId, step.Id, StringComparison.OrdinalIgnoreCase) ? edge.TargetStepId
                    : string.Equals(edge.TargetStepId, step.Id, StringComparison.OrdinalIgnoreCase) ? edge.SourceStepId
                    : null;
                var other = otherId == null ? null : subsystem.Level1Graph.Steps.FirstOrDefault(s => string.Equals(s.Id, otherId, StringComparison.OrdinalIgnoreCase));
                if (other != null) AddStepAnchorsAsContracts(ctx, other);
            }
        }
    }

    /// <summary>
    /// Adds <paramref name="step"/>'s anchored files to the seed list, checking each anchor against the symbol map when
    /// one is known (a missing file or symbol is Broken and is not seeded). Returns the anchor labels for the T1 text.
    /// </summary>
    private static List<string> SeedAnchors(ResolveContext ctx, ArchStepNode step)
    {
        var labels = new List<string>();
        foreach (var anchor in step.SafeAnchors)
        {
            string rel = ArchSymbolUtilities.NormalizeRelativePath(anchor.RelativeFilePath);
            if (rel.Length == 0) continue;

            labels.Add(string.IsNullOrWhiteSpace(anchor.SymbolPath) ? rel : $"{rel}:{anchor.SymbolPath}");

            if (ctx.Outlines != null)
            {
                if (!ctx.Outlines.TryGetValue(rel, out var outline))
                {
                    ctx.DowngradeReasons.Add($"Anchor file '{rel}' in '{step.Title}' is Broken (missing).");
                    continue;
                }

                if (!string.IsNullOrWhiteSpace(anchor.SymbolPath) && ArchSymbolUtilities.FindSymbol(outline, anchor.SymbolPath) == null)
                {
                    ctx.DowngradeReasons.Add($"Anchor symbol '{anchor.SymbolPath}' in '{rel}' is Broken.");
                    continue;
                }
            }

            if (ctx.SeenFiles.Add(rel)) ctx.SeededFiles.Add(rel);
        }
        return labels;
    }
}
