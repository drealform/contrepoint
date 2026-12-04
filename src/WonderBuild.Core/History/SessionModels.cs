using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace WonderBuild.Core.History;

public sealed record ExplicitCacheHandle(
    string CacheName,
    string ModelName,
    string ProviderId,
    DateTime ExpiresAtUtc
)
{
    public ExplicitCacheHandle() : this(string.Empty, string.Empty, string.Empty, DateTime.MinValue) { }
}

public sealed record SessionTokenTotals(
    long InputTokens,
    long OutputTokens,
    long CachedTokens
)
{
    public static SessionTokenTotals Empty => new(0, 0, 0);

    public SessionTokenTotals() : this(0, 0, 0) { }

    public SessionTokenTotals Add(long input, long output, long cached) =>
        new(InputTokens + input, OutputTokens + output, CachedTokens + cached);
}

public sealed record SessionContextState(
    string? CommittedSessionPrefixHash,
    string? LastLedgerRef,
    ExplicitCacheHandle? ExplicitCache
)
{
    public static SessionContextState Empty => new(null, null, null);

    public SessionContextState() : this(null, null, null) { }
}

/// <summary>
/// The journal's compacted past: a model-written summary that stands in for the listed task runs, which the journal then
/// leaves out. A later compaction merges the summary it replaces.
/// </summary>
public sealed record JournalCompaction(string Summary, IReadOnlyList<Guid> TaskIds, DateTime CompactedAtUtc)
{
    public JournalCompaction() : this(string.Empty, Array.Empty<Guid>(), DateTime.UtcNow) { }
}

public sealed record SessionRecord(
    Guid Id,
    string Title,
    string? WorkspaceKey,
    string? WorkspaceRootPath,
    DateTime CreatedAtUtc,
    DateTime UpdatedAtUtc,
    int TaskCount,
    Guid? LatestTaskId,
    int NextSequence,
    SessionTokenTotals Tokens,
    SessionContextState Context,
    int SchemaVersion = 1,
    JournalCompaction? JournalCompaction = null
)
{
    // Parameterless constructor for LiteDB BsonMapper
    public SessionRecord() : this(
        Guid.Empty,
        string.Empty,
        null,
        null,
        DateTime.UtcNow,
        DateTime.UtcNow,
        0,
        null,
        1,
        SessionTokenTotals.Empty,
        SessionContextState.Empty)
    {
    }
}