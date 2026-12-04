using System;
using System.Text.Json.Serialization;
using WonderBuild.Core.Llm;

namespace WonderBuild.Core.Models;

/// <summary>
/// Represents the terminal or running state of an executed prompt task.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum TaskRunStatus
{
    Running,
    Completed,
    Cancelled,
    Failed,
    Interrupted
}

/// <summary>
/// Carries task metadata captured at the initiation of prompt dispatch.
/// </summary>
public sealed record TaskStartInfo(
    Guid TaskId,
    string UserPrompt,
    string? ActiveFilePath,
    string? ProfileName,
    string? ProviderId,
    string? ModelName,
    string? ReasoningLevel,
    PromptType PromptType,
    DateTime StartedAtUtc,
    IReadOnlyList<PromptAttachment>? Attachments = null,
    AttachmentPhases AttachmentPhases = AttachmentPhases.Default,
    IReadOnlyList<string>? ScopeNames = null,
    IReadOnlyList<string>? ScopePatterns = null,
    Guid? PlanId = null,
    bool UseCraftStub = false
);

/// <summary>
/// Carries execution results, metrics, and terminal state when a task run completes.
/// </summary>
public sealed record TaskCompletionInfo(
    Guid TaskId,
    TaskRunStatus Status,
    DateTime CompletedAtUtc,
    TimeSpan Duration,
    TokenUsageInfo? Usage,
    string FinalAgentResponse,
    string? ErrorMessage = null,
    string? ChallengeLevel = null,
    bool HasLoadedChangeSet = false,
    IReadOnlyList<WonderBuild.Core.History.TaskLlmCallRecord>? LlmCalls = null
);