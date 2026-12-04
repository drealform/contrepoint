using System;

namespace WonderBuild.Core.History;

/// <summary>
/// Operational diagnostic metrics for the session persistence store (LiteDB or Ephemeral in-memory).
/// </summary>
public sealed record DatabaseHealthSnapshot(
    bool IsDirectMode,
    string? FallbackReason,
    string DatabasePath,
    long FileSizeBytes,
    int SessionCount,
    int TaskCount,
    int ContextSnapshotCount,
    int BlobCount,
    DateTime LastCheckedUtc
)
{
    public static DatabaseHealthSnapshot Empty =>
        new(false, "Uninitialized", string.Empty, 0, 0, 0, 0, 0, DateTime.UtcNow);
}
