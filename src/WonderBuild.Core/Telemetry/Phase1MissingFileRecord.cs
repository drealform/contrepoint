using System;
using System.Collections.Generic;

namespace WonderBuild.Core.Telemetry;

/// <summary>
/// Immutable telemetry record capturing Phase 1 missing files requested by LLM planning.
/// </summary>
public sealed record Phase1MissingFileRecord(
    Guid RecordId,
    DateTime TimestampUtc,
    IReadOnlyList<string> MissingFiles,
    IReadOnlyList<Phase1ContextFileOutcome>? Outcomes = null
);

public sealed record Phase1ContextFileOutcome(string RequestedPath, string? WorkspacePath, Phase1ContextFileStatus Status);

public enum Phase1ContextFileStatus
{
    Unresolved,
    ReadFailed,
    BlockedByUnresolvedRequest,
    EditorDisconnected,
    TerminalPass,
    Cancelled,
    Requested,
    Loaded,
    AlreadyLoaded
}
