using System;
using System.Collections.Generic;

namespace WonderBuild.Core.Models;

/// <summary>
/// Headless domain model representing a mutation's state, metadata, and dependencies.
/// </summary>
public sealed record MutationItemState
{
    public required ScopedMutationId Id { get; init; }
    public required string FilePath { get; init; }
    public required MutationAction Action { get; init; }
    public required string TargetSymbol { get; init; }
    public required string Anchor { get; init; }
    public string? ReplacementCode { get; init; }
    public int Sequence { get; init; }

    /// <summary>
    /// Prerequisite mutation IDs that must be Applied before this mutation can be cleanly armed.
    /// </summary>
    public IReadOnlyList<string> DependsOn { get; init; } = Array.Empty<string>();

    /// <summary>
    /// Current lifecycle state in the workflow engine.
    /// </summary>
    public MutationLifecycleState State { get; init; } = MutationLifecycleState.Pending;

    /// <summary>
    /// True if marked done or discarded manually rather than through IDE file save verification.
    /// </summary>
    public bool IsManuallyOverridden { get; init; }

    /// <summary>
    /// Active arming session token when State == Armed.
    /// </summary>
    public Guid? CurrentArmSessionToken { get; init; }

    /// <summary>
    /// True if a prerequisite mutation was discarded, potentially compromising this item.
    /// </summary>
    public bool IsBlockedByDiscardedPrerequisite { get; init; }

    /// <summary>
    /// Diagnostic description when state transitions to Conflict or Discarded.
    /// </summary>
    public string? StateReason { get; init; }

    /// <summary>
    /// The code the change replaces or deletes, as the editor found it when it located or applied the change (Inspection
    /// Focus's Before/After); null until then, for an insertion, or from an editor or history without it.
    /// </summary>
    public string? ReplacedText { get; init; }
}