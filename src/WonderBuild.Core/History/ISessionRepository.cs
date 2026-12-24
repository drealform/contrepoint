using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using WonderBuild.Core.Models;

namespace WonderBuild.Core.History;

public sealed record TaskHeaderRecord(
    Guid Id,
    Guid SessionId,
    int Sequence,
    string Title,
    string? ActiveFilePath,
    DateTime StartedAtUtc,
    DateTime? CompletedAtUtc,
    TaskRunStatus Status,
    TaskMutationSummary MutationSummary,
    string? ChallengeLevel = null,
    string? PromptType = null,
    int AttachmentCount = 0,
    string? ProfileName = null,
    string? ModelName = null,
    string? ReasoningLevel = null,
    long? DurationMs = null,
    long TotalTokens = 0,
    IReadOnlyList<string>? ScopeNames = null,
    Guid? PlanId = null,
    bool RanTaskPipeline = false
);

/// <summary>The history store. Every store (LiteDB and its in-memory fallback) also keeps plans, workspace commits, exclusions and architecture DAGs.</summary>
public interface ISessionRepository : IWorkspaceExclusionRepository, IPlanRepository, IWorkspaceCommitRepository, IAsyncDisposable, IDisposable
{
    bool IsEphemeralFallback { get; }
    string? FallbackReason { get; }

    /// <summary>The fallback is used because the history file could not be read (damaged, no access), not because another app has it.</summary>
    bool IsUnreadable => false;

    // --- Session Management ---
    Task<SessionRecord?> GetSessionAsync(Guid id, CancellationToken ct = default);
    Task<IReadOnlyList<SessionRecord>> ListSessionsAsync(string? workspaceKey = null, CancellationToken ct = default);
    Task SaveSessionAsync(SessionRecord session, CancellationToken ct = default);
    Task DeleteSessionAsync(Guid sessionId, CancellationToken ct = default);

    // --- Task History ---
    Task<TaskRecord?> GetTaskAsync(Guid id, CancellationToken ct = default);
    Task<IReadOnlyList<TaskRecord>> ListTasksAsync(Guid sessionId, CancellationToken ct = default);
    Task<IReadOnlyList<TaskHeaderRecord>> ListTaskHeadersAsync(Guid sessionId, CancellationToken ct = default);
    Task SaveTaskAsync(TaskRecord task, CancellationToken ct = default);

    /// <summary>
    /// Saves a task and its session as one write where the store can (LiteDB: one transaction), so neither is stored
    /// without the other. By default: the task, then the session.
    /// </summary>
    async Task SaveTaskAndSessionAsync(TaskRecord task, SessionRecord session, CancellationToken ct = default)
    {
        await SaveTaskAsync(task, ct).ConfigureAwait(false);
        await SaveSessionAsync(session, ct).ConfigureAwait(false);
    }
    Task DeleteTaskAsync(Guid taskId, CancellationToken ct = default);
    Task DeleteAllTasksAsync(Guid sessionId, CancellationToken ct = default);
    Task<int> MarkRunningTasksInterruptedAsync(CancellationToken ct = default);

    // --- Task Logs & Compositions ---
    Task<TaskLogDocument?> GetTaskLogAsync(Guid logId, CancellationToken ct = default);
    Task SaveTaskLogAsync(TaskLogDocument logDoc, CancellationToken ct = default);

    // --- Context Snapshots (2-Task Retention) ---
    Task<TaskContextSnapshot?> GetTaskContextAsync(Guid contextId, CancellationToken ct = default);
    Task SaveTaskContextAsync(TaskContextSnapshot context, CancellationToken ct = default);
    Task DeleteTaskContextAsync(Guid contextId, CancellationToken ct = default);

    // --- Content-Addressed Blob Storage ---
    Task<string> SaveBlobAsync(string content, CancellationToken ct = default);
    Task<string?> GetBlobAsync(string hash, CancellationToken ct = default);
    Task ReleaseBlobAsync(string hash, CancellationToken ct = default);

    // --- Active Session Metadata ---
    Task<Guid?> GetCurrentSessionIdAsync(CancellationToken ct = default);
    Task SetCurrentSessionIdAsync(Guid? sessionId, CancellationToken ct = default);

    // --- Health & Diagnostic Telemetry ---
    Task<DatabaseHealthSnapshot> GetDatabaseHealthSnapshotAsync(CancellationToken ct = default);
}
