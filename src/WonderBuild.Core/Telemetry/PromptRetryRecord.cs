using System;

namespace WonderBuild.Core.Telemetry;

/// <summary>
/// Immutable telemetry record capturing a single prompt execution error and retry attempt.
/// </summary>
public sealed record PromptRetryRecord(
    Guid RetryId,
    DateTime TimestampUtc,
    string PhaseName,
    string ProfileName,
    string ModelName,
    int AttemptNumber,
    int MaxRetries,
    string? ErrorMessage
)
{
    public string AttemptDisplay => $"{AttemptNumber}/{MaxRetries}";
}
