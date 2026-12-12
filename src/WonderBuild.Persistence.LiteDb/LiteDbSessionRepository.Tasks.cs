using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LiteDB;
using Serilog;
using WonderBuild.Architecture;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.History;
using WonderBuild.Core.Models;

namespace WonderBuild.Persistence.LiteDb;


/// <summary>Task operations of the LiteDB session repository.</summary>
public sealed partial class LiteDbSessionRepository
{
    // --- Task Operations ---

    public async Task<TaskRecord?> GetTaskAsync(Guid id, CancellationToken ct = default)
    {
        await _dbLock.WaitAsync(ct);
        try
        {
            return _tasks.FindById(id);
        }
        finally
        {
            _dbLock.Release();
        }
    }

    public async Task<IReadOnlyList<TaskRecord>> ListTasksAsync(Guid sessionId, CancellationToken ct = default)
    {
        await _dbLock.WaitAsync(ct);
        try
        {
            return _tasks.Query()
                .Where(t => t.SessionId == sessionId)
                .OrderBy(t => t.Sequence)
                .ToList();
        }
        finally
        {
            _dbLock.Release();
        }
    }

    public async Task<IReadOnlyList<TaskHeaderRecord>> ListTaskHeadersAsync(Guid sessionId, CancellationToken ct = default)
    {
        await _dbLock.WaitAsync(ct);
        try
        {
            var rawDocs = _db.GetCollection("tasks")
                .Query()
                .Where("$.SessionId = @0", sessionId)
                .OrderBy("$.Sequence")
                .Select(BsonExpression.Create("{ id: _id, session_id: SessionId, sequence: Sequence, title: Title, status: Status, prompt_type: PromptType, active_file: ActiveFilePath, started_at_utc: StartedAtUtc, completed_at_utc: CompletedAtUtc, mutation_summary: MutationSummary, challenge_level: ChallengeLevel, profile_name: ProfileName, model_name: ModelName, reasoning_level: ReasoningLevel, duration_ms: DurationMs, total_tokens: Usage.TotalTokens, scope_names: ScopeNames, plan_id: PlanId, ran_task_pipeline: RanTaskPipeline, attachment_count: COUNT(Attachments[*]) }"))
                .ToList();

            var headers = new List<TaskHeaderRecord>(rawDocs.Count);
            foreach (var doc in rawDocs)
            {
                Enum.TryParse<TaskRunStatus>(doc["status"].AsString, ignoreCase: true, out var status);
                var summaryDoc = doc["mutation_summary"].AsDocument;
                var summary = summaryDoc != null
                    ? new TaskMutationSummary(
                        summaryDoc["TotalMutations"].AsInt32,
                        summaryDoc["AppliedMutations"].AsInt32,
                        summaryDoc["SkippedMutations"].AsInt32,
                        summaryDoc["FailedMutations"].AsInt32)
                    : TaskMutationSummary.Empty;

                headers.Add(new TaskHeaderRecord(
                    doc["id"].AsGuid,
                    doc["session_id"].AsGuid,
                    doc["sequence"].AsInt32,
                    doc["title"].AsString ?? string.Empty,
                    doc["active_file"].IsNull ? null : doc["active_file"].AsString,
                    doc["started_at_utc"].AsDateTime,
                    doc["completed_at_utc"].IsNull ? null : doc["completed_at_utc"].AsDateTime,
                    status,
                    summary,
                    doc["challenge_level"].IsNull ? null : doc["challenge_level"].AsString,
                    doc["prompt_type"].IsNull ? null : doc["prompt_type"].AsString,
                    ProfileName: OptionalString(doc["profile_name"]),
                    ModelName: OptionalString(doc["model_name"]),
                    ReasoningLevel: OptionalString(doc["reasoning_level"]),
                    DurationMs: doc["duration_ms"].IsNumber ? doc["duration_ms"].AsInt64 : null,
                    TotalTokens: doc["total_tokens"].IsNumber ? doc["total_tokens"].AsInt64 : 0,
                    ScopeNames: doc["scope_names"].IsArray
                        ? doc["scope_names"].AsArray.Where(v => v.IsString).Select(v => v.AsString).ToList()
                        : null,
                    PlanId: doc["plan_id"].IsGuid ? doc["plan_id"].AsGuid : null,
                    AttachmentCount: doc["attachment_count"].IsNumber ? doc["attachment_count"].AsInt32 : 0,
                    RanTaskPipeline: doc["ran_task_pipeline"].IsBoolean && doc["ran_task_pipeline"].AsBoolean
                ));
            }

            return headers;
        }
        finally
        {
            _dbLock.Release();
        }
    }

    private static string? OptionalString(BsonValue value) => value.IsString ? value.AsString : null;

    public async Task SaveTaskAsync(TaskRecord task, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(task);

        await _dbLock.WaitAsync(ct);
        try
        {
            _tasks.Upsert(task);
        }
        finally
        {
            _dbLock.Release();
        }
    }

    public async Task SaveTaskAndSessionAsync(TaskRecord task, SessionRecord session, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(task);
        ArgumentNullException.ThrowIfNull(session);

        await _dbLock.WaitAsync(ct);
        try
        {
            _db.BeginTrans();
            try
            {
                _tasks.Upsert(task);
                _sessions.Upsert(session);
                _db.Commit();
            }
            catch
            {
                _db.Rollback();
                throw;
            }
        }
        finally
        {
            _dbLock.Release();
        }
    }

    public async Task DeleteTaskAsync(Guid taskId, CancellationToken ct = default)
    {
        await _dbLock.WaitAsync(ct);
        try
        {
            var task = _tasks.FindById(taskId);
            if (task != null)
            {
                _db.BeginTrans();
                try
                {
                    DeleteTaskInternal(task);
                    _db.Commit();
                }
                catch
                {
                    _db.Rollback();
                    throw;
                }
            }
        }
        finally
        {
            _dbLock.Release();
        }
    }

    public async Task DeleteAllTasksAsync(Guid sessionId, CancellationToken ct = default)
    {
        await _dbLock.WaitAsync(ct);
        try
        {
            // An empty session still has its plans removed and its counters and journal summary reset.
            var tasks = _tasks.Find(t => t.SessionId == sessionId).ToList();

            _db.BeginTrans();
            try
            {
                foreach (var task in tasks)
                {
                    DeleteTaskInternal(task);
                }

                _plans.DeleteMany(p => p.SessionId == sessionId);

                var session = _sessions.FindById(sessionId);
                if (session != null)
                {
                    _sessions.Update(session with
                    {
                        TaskCount = 0,
                        LatestTaskId = null,
                        NextSequence = 1,
                        // The summary describes runs that are gone now.
                        JournalCompaction = null,
                        UpdatedAtUtc = DateTime.UtcNow
                    });
                }

                _db.Commit();
            }
            catch
            {
                _db.Rollback();
                throw;
            }
        }
        finally
        {
            _dbLock.Release();
        }
    }

    /// <summary>
    /// Deletes <paramref name="task"/> with its log, its context and its attachment blobs (the caller holds _dbLock and
    /// a transaction). Each attachment was saved with its own PutBlob, so each is released once, even when two share a hash.
    /// </summary>
    private void DeleteTaskInternal(TaskRecord task)
    {
        if (task.LogId.HasValue) _logs.Delete(task.LogId.Value);
        if (task.ContextId.HasValue) DeleteTaskContextInternal(task.ContextId.Value);
        if (task.Attachments is { Count: > 0 } attachments)
        {
            foreach (var att in attachments)
            {
                if (!string.IsNullOrEmpty(att.BlobHash)) _blobStore.ReleaseBlob(att.BlobHash);
            }
        }

        _tasks.Delete(task.Id);
    }

    public async Task<int> MarkRunningTasksInterruptedAsync(CancellationToken ct = default)
    {
        await _dbLock.WaitAsync(ct);
        try
        {
            var runningTasks = _tasks.Find(t => t.Status == TaskRunStatus.Running).ToList();
            foreach (var task in runningTasks)
            {
                _tasks.Update(task with
                {
                    Status = TaskRunStatus.Interrupted,
                    CompletedAtUtc = DateTime.UtcNow,
                    ErrorMessage = "Task interrupted by host shutdown or crash recovery."
                });
            }

            return runningTasks.Count;
        }
        finally
        {
            _dbLock.Release();
        }
    }
}
