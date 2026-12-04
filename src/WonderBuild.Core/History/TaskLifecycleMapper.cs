using System;
using Riok.Mapperly.Abstractions;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Models;
using WonderBuild.Core.Telemetry;

namespace WonderBuild.Core.History;

[Mapper(RequiredMappingStrategy = RequiredMappingStrategy.Target)]
public static partial class TaskLifecycleMapper
{
    [MapProperty(nameof(TaskStartInfo.TaskId), nameof(TaskRecord.Id))]
    [MapProperty(nameof(TaskStartInfo.PromptType), nameof(TaskRecord.PromptType), Use = nameof(PromptTypeToString))]
    [MapperIgnoreTarget(nameof(TaskRecord.Status))]
    [MapperIgnoreTarget(nameof(TaskRecord.CompletedAtUtc))]
    [MapperIgnoreTarget(nameof(TaskRecord.DurationMs))]
    [MapperIgnoreTarget(nameof(TaskRecord.ErrorMessage))]
    [MapperIgnoreTarget(nameof(TaskRecord.Usage))]
    [MapperIgnoreTarget(nameof(TaskRecord.MutationSummary))]
    [MapperIgnoreTarget(nameof(TaskRecord.GraphJson))]
    [MapperIgnoreTarget(nameof(TaskRecord.GraphSchemaVersion))]
    [MapperIgnoreTarget(nameof(TaskRecord.ContextId))]
    [MapperIgnoreTarget(nameof(TaskRecord.LogId))]
    [MapperIgnoreTarget(nameof(TaskRecord.ChallengeLevel))]
    [MapperIgnoreTarget(nameof(TaskRecord.Attachments))]
    [MapperIgnoreTarget(nameof(TaskRecord.AttachmentPhases))]
    [MapperIgnoreTarget(nameof(TaskRecord.LlmCalls))]
    [MapperIgnoreTarget(nameof(TaskRecord.RanTaskPipeline))]
    private static partial TaskRecord ToTaskRecordCore(TaskStartInfo info, Guid sessionId, int sequence, string title);

    public static TaskRecord ToTaskRecord(
        TaskStartInfo info,
        Guid sessionId,
        int sequence,
        string title,
        IReadOnlyList<TaskAttachmentRecord>? attachments = null,
        int graphSchemaVersion = TaskSnapshotSerializer.CurrentSchemaVersion)
    {
        ArgumentNullException.ThrowIfNull(info);

        var record = ToTaskRecordCore(info, sessionId, sequence, title);
        return record with
        {
            Status = TaskRunStatus.Running,
            Usage = TaskTokenUsage.Zero,
            MutationSummary = TaskMutationSummary.Empty,
            GraphSchemaVersion = graphSchemaVersion,
            Attachments = attachments,
            AttachmentPhases = info.AttachmentPhases,
            RanTaskPipeline = PromptTypes.IsTaskLike(info.PromptType)
        };
    }

    public static partial TaskTokenUsage ToTaskTokenUsage(TokenUsageInfo usage);

    /// <summary>One LLM call of a task as history keeps it; <paramref name="phase"/> is the phase the run attributes it to.</summary>
    [MapProperty(nameof(LlmDispatchTelemetry.TotalElapsedMs), nameof(TaskLlmCallRecord.ElapsedMs))]
    [MapProperty(nameof(LlmDispatchTelemetry.WasSuccessful), nameof(TaskLlmCallRecord.Succeeded))]
    public static partial TaskLlmCallRecord ToLlmCallRecord(LlmDispatchTelemetry telemetry, string phase);

    /// <summary>
    /// A task's usage is what all of its LLM calls (every phase, retry and fallback) consumed; the last call's usage
    /// alone is the fallback for runs without call records.
    /// </summary>
    public static TaskTokenUsage ResolveTaskUsage(TaskCompletionInfo completionInfo, TaskTokenUsage current)
    {
        ArgumentNullException.ThrowIfNull(completionInfo);

        if (completionInfo.LlmCalls is { Count: > 0 } calls)
        {
            long input = 0, output = 0, cached = 0;
            foreach (var call in calls)
            {
                input += call.InputTokens;
                output += call.OutputTokens;
                cached += call.CachedTokens;
            }
            return new TaskTokenUsage(input, output, input + output, cached);
        }

        return completionInfo.Usage != null ? ToTaskTokenUsage(completionInfo.Usage) : current;
    }

    public static TaskRecord CompleteTask(
        TaskRecord current,
        TaskCompletionInfo completionInfo,
        TaskTokenUsage usage,
        TaskMutationSummary summary,
        string? graphJson,
        Guid? contextId,
        Guid? logId)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(completionInfo);

        return current with
        {
            Status = completionInfo.Status,
            CompletedAtUtc = completionInfo.CompletedAtUtc,
            DurationMs = (long)completionInfo.Duration.TotalMilliseconds,
            ErrorMessage = completionInfo.ErrorMessage,
            Usage = usage,
            MutationSummary = summary,
            GraphJson = graphJson,
            ContextId = contextId ?? current.ContextId,
            LogId = logId ?? current.LogId,
            ChallengeLevel = completionInfo.ChallengeLevel ?? current.ChallengeLevel,
            LlmCalls = completionInfo.LlmCalls ?? current.LlmCalls
        };
    }

    private static string PromptTypeToString(PromptType type) => type.ToString();
}