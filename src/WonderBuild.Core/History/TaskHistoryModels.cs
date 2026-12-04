using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;
using WonderBuild.Core.Models;

namespace WonderBuild.Core.History;

public sealed record TaskRecord(
    Guid Id,
    Guid SessionId,
    int Sequence,
    string Title,
    string UserPrompt,
    TaskRunStatus Status,
    string? ProfileName,
    string? ProviderId,
    string? ModelName,
    string? ReasoningLevel,
    string? PromptType,
    string? ActiveFilePath,
    DateTime StartedAtUtc,
    DateTime? CompletedAtUtc,
    long? DurationMs,
    string? ErrorMessage,
    TaskTokenUsage Usage,
    TaskMutationSummary MutationSummary,
    string? GraphJson,
    int GraphSchemaVersion,
    Guid? ContextId,
    Guid? LogId,
    string? ChallengeLevel = null,
    IReadOnlyList<TaskAttachmentRecord>? Attachments = null,
    AttachmentPhases AttachmentPhases = AttachmentPhases.Default,
    IReadOnlyList<TaskLlmCallRecord>? LlmCalls = null,
    IReadOnlyList<string>? ScopeNames = null,
    IReadOnlyList<string>? ScopePatterns = null,

    // The plan this task ran in; null for a standalone task (and for every task saved before plans existed).
    Guid? PlanId = null,

    // Ran the task pipeline (Task, Bug); false for consultations and for every task saved before Bug ran it.
    bool RanTaskPipeline = false,

    // Ran with Craftsman's Stub enabled (kept so Revise and Correction Pass preserve the stub intent).
    bool UseCraftStub = false
)
{
    public TaskRecord() : this(
        Guid.Empty,
        Guid.Empty,
        0,
        string.Empty,
        string.Empty,
        TaskRunStatus.Completed,
        null,
        null,
        null,
        null,
        null,
        null,
        DateTime.UtcNow,
        null,
        null,
        null,
        TaskTokenUsage.Zero,
        TaskMutationSummary.Empty,
        null,
        1,
        null,
        null,
        null,
        null,
        AttachmentPhases.Default,
        null,
        null,
        null,
        null,
        false,
        false)
    {
    }

    public TaskHeaderRecord ToHeaderRecord() => TaskHistoryMapper.ToHeaderRecord(this);
}

/// <summary>
/// One LLM call made while running a task: which phase, profile and model ran it, the thinking level actually sent,
/// how the answer was requested (see LlmOutputModes), and what it cost.
/// </summary>
public sealed record TaskLlmCallRecord(
    string Phase,
    string ProfileName,
    string ModelName,
    string? ReasoningEffort,
    string OutputMode,
    bool IsFallback,
    long ElapsedMs,
    int InputTokens,
    int OutputTokens,
    int CachedTokens,
    bool Succeeded,
    string? ErrorMessage
)
{
    // Parameterless constructor for LiteDB BsonMapper
    public TaskLlmCallRecord() : this(string.Empty, string.Empty, string.Empty, null, string.Empty, false, 0, 0, 0, 0, false, null)
    {
    }
}

public sealed record TaskTokenUsage(
    long InputTokens,
    long OutputTokens,
    long TotalTokens,
    long CachedTokens
)
{
    public static TaskTokenUsage Zero => new(0, 0, 0, 0);

    public TaskTokenUsage() : this(0, 0, 0, 0) { }
}

public sealed record TaskMutationSummary(
    int TotalMutations,
    int AppliedMutations,
    int SkippedMutations,
    int FailedMutations
)
{
    public static TaskMutationSummary Empty => new(0, 0, 0, 0);

    public TaskMutationSummary() : this(0, 0, 0, 0) { }
}

public sealed record TaskAttachmentRecord(
    string FileName,
    string MimeType,
    AttachmentKind Kind,
    long FileSizeBytes,
    string BlobHash,
    int EstimatedTokens
)
{
    public TaskAttachmentRecord() : this(string.Empty, string.Empty, AttachmentKind.BinaryDocument, 0, string.Empty, 0) { }
}