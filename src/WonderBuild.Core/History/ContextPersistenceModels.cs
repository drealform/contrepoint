using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;
using WonderBuild.Core.Llm.PromptCache;

namespace WonderBuild.Core.History;

public sealed record TaskLogDocument(
    Guid Id,
    Guid TaskId,
    IReadOnlyList<string> Lines,
    bool Truncated,
    IReadOnlyList<PromptCompositionRecord> CompositionRecords
)
{
    public TaskLogDocument() : this(Guid.Empty, Guid.Empty, Array.Empty<string>(), false, Array.Empty<PromptCompositionRecord>()) { }
}

public sealed record TaskContextSnapshot(
    Guid Id,
    Guid TaskId,
    string L0Ref,
    string L1Ref,
    string R0Ref,
    string? R1Ref,
    string SessionPrefixHash,
    string CacheVerdict,
    int ActualCachedTokens,
    int ExpectedCacheableTokens,
    IReadOnlyList<string>? HydratedFiles = null
)
{
    public TaskContextSnapshot() : this(
        Guid.Empty,
        Guid.Empty,
        string.Empty,
        string.Empty,
        string.Empty,
        null,
        string.Empty,
        string.Empty,
        0,
        0,
        Array.Empty<string>())
    {
    }
}