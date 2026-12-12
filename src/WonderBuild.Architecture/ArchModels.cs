using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

using WonderBuild.Architecture.Anchors;
using WonderBuild.Architecture.Level0;
using WonderBuild.Architecture.Level1;
using WonderBuild.Architecture.Staleness;
namespace WonderBuild.Architecture;

[JsonConverter(typeof(JsonStringEnumConverter<ArchSubsystemTier>))]
public enum ArchSubsystemTier
{
    Primary,
    SharedFoundation,
    TestSuite
}

[JsonConverter(typeof(JsonStringEnumConverter<ArchStepKind>))]
public enum ArchStepKind
{
    Step,
    Decision,
    Boundary,
    ErrorHandler,

    /// <summary>
    /// Legacy: a planned step of the removed Intent nodes. Never created; kept so stored maps that still hold one load
    /// (an unknown enum string fails the whole record), and <see cref="ArchLegacyIntentStrip"/> drops those steps on load.
    /// </summary>
    [Obsolete("Intent nodes are gone; only ArchLegacyIntentStrip reads this.")]
    Intent
}

[JsonConverter(typeof(JsonStringEnumConverter<ArchNodeStaleness>))]
public enum ArchNodeStaleness
{
    Clean,
    Edited,
    Drifted,
    Broken,
    Unanchored
}

[JsonConverter(typeof(JsonStringEnumConverter<ArchCanvasFilterMode>))]
public enum ArchCanvasFilterMode
{
    All,
    Scope,
    Task
}

[JsonConverter(typeof(JsonStringEnumConverter<ArchNodeScopeMode>))]
public enum ArchNodeScopeMode
{
    Seeded,
    StrictNode
}

[JsonConverter(typeof(JsonStringEnumConverter<ArchScopeCoverageKind>))]
public enum ArchScopeCoverageKind
{
    NoActiveScope,
    Full,
    Partial,
    SplitScope,
    OutOfScope,
    /// <summary>A step with no code (no anchors): a scope cannot judge it, so it is neither dimmed nor hidden.</summary>
    NoCode
}

/// <summary>
/// Stable code anchor binding a behavioral step to a symbol or file without pinning brittle line numbers.
/// <see cref="BodyHash"/> hashes only the symbol's own lines so unrelated edits or line shifts in the same file stay Clean.
/// <see cref="SymbolPath"/> resolves through <see cref="ArchSymbolUtilities.ResolveAnchorSymbols"/> (one symbol, or an
/// overload group for a bare path over several overloads). <see cref="HashVersion"/> records the hash rules
/// <see cref="SignatureHash"/> and <see cref="BodyHash"/> were computed with (<see cref="ArchSymbolUtilities.CurrentHashVersion"/>);
/// 0 means an anchor persisted before versioning. An older version is re-baselined silently instead of reported as Drifted.
/// </summary>
public sealed record ArchAnchor(
    string RelativeFilePath,
    string SymbolPath,
    string SymbolKind,
    string SignatureHash,
    int LastKnownStartLine = 0,
    int LastKnownEndLine = 0,
    string? SyncedCommitSha = null,
    string? BodyHash = null,
    int HashVersion = 0
);

/// <summary>
/// Level 0 subsystem node. <see cref="SavedX"/> and <see cref="SavedY"/> are canonical unscaled top-left canvas
/// coordinates shared by Godot and WPF (WPF converts to center points inside its layout algorithm).
/// </summary>
public sealed record ArchSubsystemNode(
    string Id,
    string Title,
    string Summary,
    IReadOnlyList<string> FolderPatterns,
    string RootPath,
    ArchSubsystemTier Tier = ArchSubsystemTier.Primary,
    int FileCount = 0,
    double ContractSymbolRatio = 0.0,
    string? InvariantNote = null,
    bool IsUserPinned = false,
    double? SavedX = null,
    double? SavedY = null,
    ArchLevel1Graph? Level1Graph = null,
    string? MapFocus = null
);

public sealed record ArchSubsystemEdge(
    string Id,
    string SourceId,
    string TargetId,
    int ReferenceCount = 0,
    IReadOnlyList<string>? ReferencedContracts = null
);

/// <summary>
/// A behavioral step of a subsystem's Level 1 graph. INVARIANT: <see cref="Id"/> is in the stored form
/// (<see cref="ArchStepIds"/>: <c>step:{subsystemId}:{slug}</c>), unique across the workspace's projects.
/// </summary>
public sealed record ArchStepNode(
    string Id,
    string SubsystemId,
    string Title,
    string BehaviorSummary,
    ArchStepKind Kind = ArchStepKind.Step,
    IReadOnlyList<ArchAnchor>? Anchors = null,
    string? InvariantNote = null,
    bool IsUserPinned = false,
    double? SavedX = null,
    double? SavedY = null,
    string? FlowId = null,
    string? RoomHint = null
)
{
    public IReadOnlyList<ArchAnchor> SafeAnchors => Anchors ?? Array.Empty<ArchAnchor>();
}

/// <summary>
/// One named flow of a large subsystem's Level 1 graph (one per entry point). Steps name it by
/// <see cref="ArchStepNode.FlowId"/>; a graph without flows is one flow, as before flows existed.
/// Shown as rooms (<see cref="ArchRoomTree"/>): <see cref="IsMain"/> marks the lobby a project opens on and
/// <see cref="ParentStepId"/> the step (of another flow) whose door enters this one; both are derived when not stored.
/// <see cref="MapFocus"/> is the optional focus text last used to map or remap this room.
/// </summary>
public sealed record ArchLevel1Flow(
    string Id,
    string Title,
    string? ParentStepId = null,
    bool IsMain = false,
    string? MapFocus = null);

/// <summary>
/// A transition between two steps of a flow. <see cref="IsUserEdited"/> marks an edge the user corrected by hand
/// (its label, error flag or parallel flag): an Update keeps the user's version over the model's.
/// <see cref="IsParallel"/>: the source hands the target off and goes on without waiting for it (fire-and-forget, an event
/// or signal subscription, a fan-out, a queue or timer); an awaited call is never one. Maps saved before it read false
/// until an Update or Remap.
/// </summary>
public sealed record ArchStepEdge(
    string Id,
    string SourceStepId,
    string TargetStepId,
    string? ConditionLabel = null,
    bool IsErrorBranch = false,
    bool IsUserAllowed = false,
    bool IsUserEdited = false,
    bool IsParallel = false
)
{
    /// <summary>"source->target": the pair an edge connects, whatever its label or error flag.</summary>
    [JsonIgnore]
    public string PairKey => $"{SourceStepId}->{TargetStepId}";

    /// <summary>"source->target|error" or "|normal": one branch of a pair, as a deleted branch is remembered when the
    /// pair keeps its other branch.</summary>
    [JsonIgnore]
    public string BranchKey => BranchKeyFor(PairKey, IsErrorBranch);

    public static string BranchKeyFor(string pairKey, bool isErrorBranch) => $"{pairKey}|{(isErrorBranch ? "error" : "normal")}";

    /// <summary>The mark a parallel edge's label starts with on the canvas, in the legend and in exports.</summary>
    public const string ParallelMark = "\u2225";

    /// <summary>The label drawn on an edge: its condition, after <see cref="ParallelMark"/> when it runs in parallel.</summary>
    public static string DisplayLabelOf(string? conditionLabel, bool isParallel) =>
        !isParallel ? conditionLabel ?? string.Empty
        : string.IsNullOrWhiteSpace(conditionLabel) ? ParallelMark
        : $"{ParallelMark} {conditionLabel}";

    /// <summary>
    /// The id of the edge from <paramref name="source"/> to <paramref name="target"/>: "edge:a->b", and "edge:a->b:error"
    /// for an error branch, so a pair with both branches has two ids (selecting, editing or deleting one never hits the other).
    /// </summary>
    public static string IdFor(string source, string target, bool isErrorBranch) =>
        isErrorBranch ? $"edge:{source}->{target}:error" : $"edge:{source}->{target}";

    /// <summary>
    /// True when the user deleted this pair (<see cref="ArchLevel1Graph.RemovedEdgeKeys"/> holds its <see cref="PairKey"/>)
    /// or this branch of it (its <see cref="BranchKey"/>): an Update or an added room does not bring it back.
    /// </summary>
    public static bool IsRemoved(ICollection<string> removedKeys, string pairKey, bool isErrorBranch) =>
        removedKeys.Contains(pairKey) || removedKeys.Contains(BranchKeyFor(pairKey, isErrorBranch));

    /// <summary>
    /// <paramref name="edges"/> with unique ids: a stored error branch sharing its pair's id (maps saved before error
    /// branches had their own) gets <see cref="IdFor"/>'s error id. The same list when nothing collides.
    /// </summary>
    public static IReadOnlyList<ArchStepEdge> WithUniqueIds(IReadOnlyList<ArchStepEdge> edges)
    {
        var groups = edges.Select((Edge, Index) => (Edge, Index))
            .GroupBy(x => x.Edge.Id, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() > 1)
            .ToList();
        if (groups.Count == 0) return edges;
        var result = edges.ToList();
        var taken = new HashSet<string>(edges.Select(e => e.Id), StringComparer.OrdinalIgnoreCase);
        foreach (var group in groups)
        {
            // The normal branch keeps the id; every other edge of the group gets its branch's id (counted up if taken).
            var keeper = group.Any(x => !x.Edge.IsErrorBranch) ? group.First(x => !x.Edge.IsErrorBranch) : group.First();
            foreach (var (edge, index) in group)
            {
                if (index == keeper.Index) continue;
                string baseId = IdFor(edge.SourceStepId, edge.TargetStepId, edge.IsErrorBranch);
                string id = baseId;
                for (int n = 2; !taken.Add(id); n++) id = $"{baseId}-{n}";
                result[index] = edge with { Id = id };
            }
        }
        return result;
    }
}

/// <summary>
/// A link from a Level 1 flow to another project. <see cref="FromStepId"/> is the step of this flow it leaves from (or
/// arrives at, when <see cref="IsIncoming"/>); null for portals mapped before it was asked for, which a map seen as
/// rooms shows in the lobby.
/// </summary>
public sealed record ArchExternalPortal(
    string Id,
    string TargetSubsystemId,
    string? TargetStepId,
    string Label,
    bool IsIncoming = false,
    string? FromStepId = null
);

/// <summary>
/// LLM-made Level 1 behavioral graph of one subsystem. <see cref="SyncedCommitSha"/> and <see cref="SyncedBranch"/> stamp
/// the moment it was extracted or patched; they are the baseline the branch-switch and history-rewritten notices compare
/// against (per graph), because this is the baseline that can go stale. <see cref="LayoutVersion"/> names the layout
/// rules the steps' saved positions were calculated with: a flow saved under older rules is laid out again once when
/// it is shown (0 = saved before versions existed). <see cref="RemovedEdgeKeys"/> are the step pairs
/// (<see cref="ArchStepEdge.PairKey"/>) whose edge the user deleted: an Update does not bring them back.
/// <see cref="Flows"/> splits a large subsystem's steps by entry point (null or empty: one flow).
/// <see cref="NoStepFiles"/> are files a Map the rest sent and the model found no step in: Map the rest leaves them out
/// until their outline changes.
/// </summary>
public sealed record ArchLevel1Graph(
    string SubsystemId,
    IReadOnlyList<ArchStepNode> Steps,
    IReadOnlyList<ArchStepEdge> Edges,
    IReadOnlyList<ArchExternalPortal>? Portals = null,
    IReadOnlyList<string>? MappedFiles = null,
    string? SyncedCommitSha = null,
    DateTime SyncedAtUtc = default,
    IReadOnlyList<string>? AllowedDivergenceKeys = null,
    string? SyncedBranch = null,
    int LayoutVersion = 0,
    IReadOnlyList<string>? RemovedEdgeKeys = null,
    IReadOnlyList<ArchLevel1Flow>? Flows = null,
    IReadOnlyList<ArchCheckedFile>? NoStepFiles = null
)
{
    [JsonIgnore]
    public IReadOnlyList<ArchLevel1Flow> SafeFlows => Flows ?? Array.Empty<ArchLevel1Flow>();
}

/// <summary>
/// A file a paid call looked at, with the hash of its outline then (<see cref="Anchors.ArchSymbolUtilities.ComputeSignatureHash"/>
/// of the whole file, without its text): a different hash now means the file changed since.
/// </summary>
public sealed record ArchCheckedFile(string RelativeFilePath, string OutlineHash);

/// <summary>
/// A presentation overlay over Level 0: a named group of <see cref="ArchSubsystemTier.Primary"/> subsystems shown as one
/// card. Members keep their ids, Level 1 graphs, pins, forbidden rules and staleness; nothing is
/// merged. A subsystem is in at most one group and a group has at least two members (see <see cref="ArchSubsystemGrouping"/>).
/// <see cref="Source"/> is <c>auto</c> (deterministic Auto-group) or <c>llm</c> (Refine Subsystems);
/// <see cref="IsUserEdited"/> groups (renamed or noted by the user) are never replaced by either.
/// <see cref="OutsidePositions"/> are where the user put the opened group's outside cards (the links to projects and groups
/// outside it); null or missing ones are placed by the layout on every draw.
/// </summary>
public sealed record ArchSubsystemGroup(
    string Id,
    string Title,
    string? Summary,
    IReadOnlyList<string> MemberIds,
    bool IsUserEdited = false,
    double? SavedX = null,
    double? SavedY = null,
    string Source = ArchSubsystemGroup.AutoSource,
    IReadOnlyList<ArchOutsideCardPosition>? OutsidePositions = null)
{
    public const string AutoSource = "auto";
    public const string LlmSource = "llm";
}

/// <summary>An outside card's top-left in an opened group, by the card's id there (<c>portal:in:…</c> / <c>portal:out:…</c>).</summary>
public sealed record ArchOutsideCardPosition(string NodeId, double X, double Y);

/// <summary>
/// Persisted per-workspace architecture DAG stored in LiteDB collection <c>workspace_architecture</c>.
/// <see cref="LastSyncedCommitSha"/> and <see cref="SyncedBranch"/> are <b>Level 0's own sync stamp</b> only: the
/// deterministic Level 0 builder re-stamps them with HEAD and the current branch on every refresh, so they always match
/// the working tree and must never be used to detect a branch switch or rewritten history. Those notices are computed
/// per <see cref="ArchLevel1Graph"/> from <see cref="ArchLevel1Graph.SyncedBranch"/> /
/// <see cref="ArchLevel1Graph.SyncedCommitSha"/> (see <see cref="ArchStalenessEvaluator"/>).
/// <see cref="SubsystemGroups"/> (null on records saved before groups existed) is a presentation overlay over Level 0.
/// <see cref="AutoGroupDone"/> is set once the Architecture tab has auto-grouped this record on a load (it never does so
/// again; the user's Ungroup sticks). The deterministic builder does not carry it; the tab copies it onto each rebuild.
/// </summary>
public sealed record WorkspaceArchitectureRecord(
    string WorkspaceKey,
    string? WorkspaceRoot,
    IReadOnlyList<ArchSubsystemNode> Subsystems,
    IReadOnlyList<ArchSubsystemEdge> SubsystemEdges,
    IReadOnlyList<string>? SelectedNodeIds = null,
    ArchNodeScopeMode NodeScopeMode = ArchNodeScopeMode.Seeded,
    string? LastSyncedCommitSha = null,
    DateTime UpdatedAtUtc = default,
    int SchemaVersion = 1,
    string? SyncedBranch = null,
    IReadOnlyList<string>? ForbiddenLevel0Edges = null,
    IReadOnlyList<ArchSubsystemGroup>? SubsystemGroups = null,
    bool AutoGroupDone = false
)
{
    public static WorkspaceArchitectureRecord Empty(string workspaceKey, string? workspaceRoot = null) =>
        new(
            WorkspaceKey: workspaceKey,
            WorkspaceRoot: workspaceRoot,
            Subsystems: Array.Empty<ArchSubsystemNode>(),
            SubsystemEdges: Array.Empty<ArchSubsystemEdge>(),
            SelectedNodeIds: Array.Empty<string>(),
            NodeScopeMode: ArchNodeScopeMode.Seeded,
            LastSyncedCommitSha: null,
            UpdatedAtUtc: DateTime.UtcNow,
            SchemaVersion: 1);
}

/// <summary>Zero-token structural symbol entry inside a file for the Classes &amp; Files drill-down.</summary>
public sealed record ArchStructuralSymbol(
    string Name,
    string Kind,
    int StartLine,
    int EndLine,
    IReadOnlyList<string> Members
);

/// <summary>Zero-token structural file card inside a subsystem.</summary>
public sealed record ArchStructuralFileNode(
    string RelativeFilePath,
    IReadOnlyList<ArchStructuralSymbol> Types,
    IReadOnlyList<string> ReferencedFiles
);

public sealed record ArchStructuralFileEdge(
    string SourceFile,
    string TargetFile,
    IReadOnlyList<string> ReferencedTypes
);

public sealed record ArchStructuralSubsystemView(
    string SubsystemId,
    IReadOnlyList<ArchStructuralFileNode> Files,
    IReadOnlyList<ArchStructuralFileEdge> FileEdges
);

/// <summary>Exact LSP/Roslyn call edge returned by Hands (populated in Arch.2 and consumed by L1-Exact).</summary>
public sealed record ArchSymbolCallEdge(
    string CallerFile,
    string CallerSymbol,
    string TargetFile,
    string TargetSymbol,
    int Line
);

/// <summary>Real code dependency or call site that violates the mapped architecture topology.</summary>
public sealed record ArchDivergenceEdge(
    string SourceNodeId,
    string TargetNodeId,
    string Level,
    string Reason,
    string? CallerFile = null,
    string? CallerSymbol = null,
    string? TargetFile = null,
    string? TargetSymbol = null,
    int? Line = null,
    bool IsForbidden = false
)
{
    public string EdgeKey => $"{SourceNodeId}->{TargetNodeId}";

    /// <summary>A Level 0 divergence that is not forbidden yet can be forbidden.</summary>
    [JsonIgnore]
    public bool CanForbid => !IsForbidden && string.Equals(Level, "L0", StringComparison.OrdinalIgnoreCase);

    /// <summary>A Level 1 divergence (a call the flow does not show) can be allowed; a ruled Level 0 pair cannot.</summary>
    [JsonIgnore]
    public bool CanAllow => !IsForbidden;
}
