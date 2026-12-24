using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using WonderBuild.Core.Models;

namespace WonderBuild.Core.History;

public sealed class EphemeralInMemorySessionRepository : ISessionRepository
{
    private readonly ConcurrentDictionary<Guid, SessionRecord> _sessions = new();
    private readonly ConcurrentDictionary<Guid, TaskRecord> _tasks = new();
    private readonly ConcurrentDictionary<Guid, PlanRecord> _plans = new();
    private readonly ConcurrentDictionary<Guid, WorkspaceCommitRecord> _commits = new();
    private readonly ConcurrentDictionary<Guid, TaskLogDocument> _logs = new();
    private readonly ConcurrentDictionary<Guid, TaskContextSnapshot> _contexts = new();
    private readonly ConcurrentDictionary<string, (string Content, int RefCount)> _blobs = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, WorkspaceExclusionRecord> _workspaceExclusions = new(StringComparer.OrdinalIgnoreCase);

    private Guid? _currentSessionId;

    public bool IsEphemeralFallback => true;
    public string? FallbackReason { get; }

    public bool IsUnreadable { get; }

    public EphemeralInMemorySessionRepository(string? fallbackReason = null, bool isUnreadable = false)
    {
        FallbackReason = fallbackReason;
        IsUnreadable = isUnreadable;
    }

    public Task<SessionRecord?> GetSessionAsync(Guid id, CancellationToken ct = default) =>
        Task.FromResult(_sessions.TryGetValue(id, out var session) ? session : null);

    public Task<IReadOnlyList<SessionRecord>> ListSessionsAsync(string? workspaceKey = null, CancellationToken ct = default)
    {
        var query = _sessions.Values.AsEnumerable();
        if (!string.IsNullOrEmpty(workspaceKey))
        {
            query = query.Where(s => string.Equals(s.WorkspaceKey, workspaceKey, StringComparison.OrdinalIgnoreCase));
        }

        return Task.FromResult<IReadOnlyList<SessionRecord>>(
            query.OrderByDescending(s => s.UpdatedAtUtc).ToList());
    }

    public Task SaveSessionAsync(SessionRecord session, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        _sessions[session.Id] = session;
        return Task.CompletedTask;
    }

    public Task DeleteSessionAsync(Guid sessionId, CancellationToken ct = default)
    {
        _sessions.TryRemove(sessionId, out _);
        RemovePlansOf(sessionId);
        foreach (var commitId in _commits.Values.Where(c => c.SessionId == sessionId).Select(c => c.Id).ToList())
        {
            _commits.TryRemove(commitId, out _);
        }

        var taskIds = _tasks.Values
            .Where(t => t.SessionId == sessionId)
            .Select(t => t.Id)
            .ToList();

        foreach (var taskId in taskIds)
        {
            if (_tasks.TryRemove(taskId, out var task)) RemoveTaskParts(task);
        }

        return Task.CompletedTask;
    }

    public Task<TaskRecord?> GetTaskAsync(Guid id, CancellationToken ct = default) =>
        Task.FromResult(_tasks.TryGetValue(id, out var task) ? task : null);

    // --- Plans ---

    public Task<PlanRecord?> GetPlanAsync(Guid id, CancellationToken ct = default) =>
        Task.FromResult(_plans.TryGetValue(id, out var plan) ? plan : null);

    public Task<IReadOnlyList<PlanRecord>> ListPlansAsync(Guid sessionId, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<PlanRecord>>(
            _plans.Values.Where(p => p.SessionId == sessionId).OrderByDescending(p => p.CreatedAtUtc).ToList());

    public Task SavePlanAsync(PlanRecord plan, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(plan);
        _plans[plan.Id] = plan;
        return Task.CompletedTask;
    }

    public Task SavePlansAsync(IReadOnlyList<PlanRecord> plans, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(plans);
        foreach (var plan in plans) _plans[plan.Id] = plan;
        return Task.CompletedTask;
    }

    public Task DeletePlanAsync(Guid planId, CancellationToken ct = default)
    {
        foreach (var task in _tasks.Values.Where(t => t.PlanId == planId).ToList())
        {
            _tasks[task.Id] = task with { PlanId = null };
        }

        _plans.TryRemove(planId, out _);
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<TaskRecord>> ListPlanTasksAsync(Guid planId, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<TaskRecord>>(
            _tasks.Values.Where(t => t.PlanId == planId && !PlanTaskRecords.IsPlanningCall(t)).OrderBy(t => t.Sequence).ToList());

    // --- Workspace commits ---

    public Task<IReadOnlyList<WorkspaceCommitRecord>> ListCommitsAsync(Guid sessionId, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<WorkspaceCommitRecord>>(
            _commits.Values.Where(c => c.SessionId == sessionId).OrderBy(c => c.CreatedAtUtc).ToList());

    public Task SaveCommitAsync(WorkspaceCommitRecord commit, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(commit);
        _commits[commit.Id] = commit;
        return Task.CompletedTask;
    }

    public Task SaveCommitsAsync(IReadOnlyList<WorkspaceCommitRecord> commits, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(commits);
        foreach (var commit in commits) _commits[commit.Id] = commit;
        return Task.CompletedTask;
    }

    private void RemovePlansOf(Guid sessionId)
    {
        foreach (var planId in _plans.Values.Where(p => p.SessionId == sessionId).Select(p => p.Id).ToList())
        {
            _plans.TryRemove(planId, out _);
        }
    }

    public Task<IReadOnlyList<TaskRecord>> ListTasksAsync(Guid sessionId, CancellationToken ct = default)
    {
        return Task.FromResult<IReadOnlyList<TaskRecord>>(
            _tasks.Values
                .Where(t => t.SessionId == sessionId)
                .OrderBy(t => t.Sequence)
                .ToList());
    }

    public Task<IReadOnlyList<TaskHeaderRecord>> ListTaskHeadersAsync(Guid sessionId, CancellationToken ct = default)
    {
        return Task.FromResult<IReadOnlyList<TaskHeaderRecord>>(
            _tasks.Values
                .Where(t => t.SessionId == sessionId)
                .OrderBy(t => t.Sequence)
                .Select(t => t.ToHeaderRecord())
                .ToList());
    }

    public Task SaveTaskAsync(TaskRecord task, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(task);
        _tasks[task.Id] = task;
        return Task.CompletedTask;
    }

    public Task DeleteTaskAsync(Guid taskId, CancellationToken ct = default)
    {
        if (_tasks.TryRemove(taskId, out var task)) RemoveTaskParts(task);
        return Task.CompletedTask;
    }

    public Task DeleteAllTasksAsync(Guid sessionId, CancellationToken ct = default)
    {
        RemovePlansOf(sessionId);
        var tasksToRemove = _tasks.Values.Where(t => t.SessionId == sessionId).ToList();
        foreach (var task in tasksToRemove)
        {
            if (_tasks.TryRemove(task.Id, out var removed)) RemoveTaskParts(removed);
        }

        if (_sessions.TryGetValue(sessionId, out var session))
        {
            _sessions[sessionId] = session with
            {
                TaskCount = 0,
                LatestTaskId = null,
                NextSequence = 1,
                // The summary describes runs that are gone now.
                JournalCompaction = null,
                UpdatedAtUtc = DateTime.UtcNow
            };
        }

        return Task.CompletedTask;
    }

    /// <summary>
    /// Removes a deleted task's log, context and attachment blobs. Each attachment was saved with its own SaveBlobAsync,
    /// so each is released once, even when two share a hash.
    /// </summary>
    private void RemoveTaskParts(TaskRecord task)
    {
        if (task.LogId != null) _logs.TryRemove(task.LogId.Value, out _);
        if (task.ContextId != null) DeleteTaskContextAsync(task.ContextId.Value);
        if (task.Attachments is { Count: > 0 } attachments)
        {
            foreach (var att in attachments)
            {
                if (!string.IsNullOrEmpty(att.BlobHash)) ReleaseBlobAsync(att.BlobHash);
            }
        }
    }

    public Task<int> MarkRunningTasksInterruptedAsync(CancellationToken ct = default)
    {
        int count = 0;
        foreach (var (id, task) in _tasks)
        {
            if (task.Status == TaskRunStatus.Running)
            {
                _tasks[id] = task with { Status = TaskRunStatus.Interrupted, CompletedAtUtc = DateTime.UtcNow };
                count++;
            }
        }

        return Task.FromResult(count);
    }

    public Task<TaskLogDocument?> GetTaskLogAsync(Guid logId, CancellationToken ct = default) =>
        Task.FromResult(_logs.TryGetValue(logId, out var log) ? log : null);

    public Task SaveTaskLogAsync(TaskLogDocument logDoc, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(logDoc);
        _logs[logDoc.Id] = logDoc;
        return Task.CompletedTask;
    }

    public Task<TaskContextSnapshot?> GetTaskContextAsync(Guid contextId, CancellationToken ct = default) =>
        Task.FromResult(_contexts.TryGetValue(contextId, out var ctx) ? ctx : null);

    public Task SaveTaskContextAsync(TaskContextSnapshot context, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        _contexts[context.Id] = context;
        return Task.CompletedTask;
    }

    public Task DeleteTaskContextAsync(Guid contextId, CancellationToken ct = default)
    {
        if (_contexts.TryRemove(contextId, out var ctx))
        {
            ReleaseBlobAsync(ctx.L0Ref, ct);
            ReleaseBlobAsync(ctx.L1Ref, ct);
            ReleaseBlobAsync(ctx.R0Ref, ct);
            if (ctx.R1Ref != null) ReleaseBlobAsync(ctx.R1Ref, ct);
        }

        return Task.CompletedTask;
    }

    public Task<string> SaveBlobAsync(string content, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(content)));

        _blobs.AddOrUpdate(hash, (content, 1), (_, entry) => (entry.Content, entry.RefCount + 1));
        return Task.FromResult(hash);
    }

    public Task<string?> GetBlobAsync(string hash, CancellationToken ct = default)
    {
        return Task.FromResult(_blobs.TryGetValue(hash, out var entry) ? entry.Content : null);
    }

    public Task ReleaseBlobAsync(string hash, CancellationToken ct = default)
    {
        if (_blobs.TryGetValue(hash, out var entry))
        {
            if (entry.RefCount <= 1)
            {
                _blobs.TryRemove(hash, out _);
            }
            else
            {
                _blobs[hash] = (entry.Content, entry.RefCount - 1);
            }
        }

        return Task.CompletedTask;
    }

    public Task<Guid?> GetCurrentSessionIdAsync(CancellationToken ct = default) => Task.FromResult(_currentSessionId);
    public Task SetCurrentSessionIdAsync(Guid? sessionId, CancellationToken ct = default)
    {
        _currentSessionId = sessionId;
        return Task.CompletedTask;
    }

    public Task<WorkspaceExclusionRecord> GetExclusionsAsync(string workspaceKey, string? workspaceRoot = null, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workspaceKey);

        var record = _workspaceExclusions.GetOrAdd(workspaceKey, key => new WorkspaceExclusionRecord
        {
            Id = key,
            WorkspaceRoot = workspaceRoot,
            Exclusions = Configuration.WorkspaceExclusionDefaults.CreateDefaultList(),
            UpdatedAtUtc = DateTime.UtcNow
        });

        if (string.IsNullOrEmpty(record.WorkspaceRoot) && !string.IsNullOrEmpty(workspaceRoot))
        {
            record = record with { WorkspaceRoot = workspaceRoot };
            _workspaceExclusions[workspaceKey] = record;
        }

        return Task.FromResult(record);
    }

    public Task SaveExclusionsAsync(WorkspaceExclusionRecord record, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(record);
        ArgumentException.ThrowIfNullOrWhiteSpace(record.Id);
        _workspaceExclusions[record.Id] = record;
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<WorkspaceExclusionRecord>> ListWorkspaceExclusionsAsync(CancellationToken ct = default)
    {
        return Task.FromResult<IReadOnlyList<WorkspaceExclusionRecord>>(_workspaceExclusions.Values.ToList());
    }

    public Task<DatabaseHealthSnapshot> GetDatabaseHealthSnapshotAsync(CancellationToken ct = default)
    {
        var snapshot = new DatabaseHealthSnapshot(
            IsDirectMode: false,
            FallbackReason: FallbackReason ?? "In-memory ephemeral fallback active",
            DatabasePath: "In-Memory (Ephemeral)",
            FileSizeBytes: 0,
            SessionCount: _sessions.Count,
            TaskCount: _tasks.Count,
            ContextSnapshotCount: _contexts.Count,
            BlobCount: _blobs.Count,
            LastCheckedUtc: DateTime.UtcNow
        );
        return Task.FromResult(snapshot);
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    public void Dispose() { }
}
