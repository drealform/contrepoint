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


/// <summary>Session, plan and workspace commit operations of the LiteDB session repository.</summary>
public sealed partial class LiteDbSessionRepository
{
    // --- Session Operations ---

    public async Task<SessionRecord?> GetSessionAsync(Guid id, CancellationToken ct = default)
    {
        await _dbLock.WaitAsync(ct);
        try
        {
            return _sessions.FindById(id);
        }
        finally
        {
            _dbLock.Release();
        }
    }

    public async Task<IReadOnlyList<SessionRecord>> ListSessionsAsync(string? workspaceKey = null, CancellationToken ct = default)
    {
        await _dbLock.WaitAsync(ct);
        try
        {
            var query = _sessions.Query();
            if (!string.IsNullOrEmpty(workspaceKey))
            {
                query = query.Where(s => s.WorkspaceKey == workspaceKey);
            }

            return query.OrderByDescending(s => s.UpdatedAtUtc).ToList();
        }
        finally
        {
            _dbLock.Release();
        }
    }

    public async Task SaveSessionAsync(SessionRecord session, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(session);

        await _dbLock.WaitAsync(ct);
        try
        {
            _sessions.Upsert(session);
        }
        finally
        {
            _dbLock.Release();
        }
    }

    public async Task DeleteSessionAsync(Guid sessionId, CancellationToken ct = default)
    {
        await _dbLock.WaitAsync(ct);
        try
        {
            var tasks = _tasks.Find(t => t.SessionId == sessionId).ToList();
            _db.BeginTrans();
            try
            {
                foreach (var task in tasks)
                {
                    if (task.LogId.HasValue)
                    {
                        _logs.Delete(task.LogId.Value);
                    }

                    if (task.ContextId.HasValue)
                    {
                        DeleteTaskContextInternal(task.ContextId.Value);
                    }

                    _tasks.Delete(task.Id);
                }

                _plans.DeleteMany(p => p.SessionId == sessionId);
                _commits.DeleteMany(c => c.SessionId == sessionId);
                _sessions.Delete(sessionId);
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

    // --- Plan Operations ---

    public async Task<PlanRecord?> GetPlanAsync(Guid id, CancellationToken ct = default)
    {
        await _dbLock.WaitAsync(ct);
        try
        {
            return _plans.FindById(id);
        }
        finally
        {
            _dbLock.Release();
        }
    }

    public async Task<IReadOnlyList<PlanRecord>> ListPlansAsync(Guid sessionId, CancellationToken ct = default)
    {
        await _dbLock.WaitAsync(ct);
        try
        {
            return _plans.Find(p => p.SessionId == sessionId)
                .OrderByDescending(p => p.CreatedAtUtc)
                .ToList();
        }
        finally
        {
            _dbLock.Release();
        }
    }

    public async Task SavePlanAsync(PlanRecord plan, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(plan);

        await _dbLock.WaitAsync(ct);
        try
        {
            _plans.Upsert(plan);
        }
        finally
        {
            _dbLock.Release();
        }
    }

    public async Task SavePlansAsync(IReadOnlyList<PlanRecord> plans, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(plans);

        await _dbLock.WaitAsync(ct);
        try
        {
            _db.BeginTrans();
            try
            {
                foreach (var plan in plans)
                {
                    _plans.Upsert(plan);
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

    public async Task DeletePlanAsync(Guid planId, CancellationToken ct = default)
    {
        await _dbLock.WaitAsync(ct);
        try
        {
            var tasks = _tasks.Find(t => t.PlanId == planId).ToList();
            _db.BeginTrans();
            try
            {
                foreach (var task in tasks)
                {
                    _tasks.Update(task with { PlanId = null });
                }

                _plans.Delete(planId);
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

    // --- Workspace Commit Operations ---

    public async Task<IReadOnlyList<WorkspaceCommitRecord>> ListCommitsAsync(Guid sessionId, CancellationToken ct = default)
    {
        await _dbLock.WaitAsync(ct);
        try
        {
            return _commits.Find(c => c.SessionId == sessionId)
                .OrderBy(c => c.CreatedAtUtc)
                .ToList();
        }
        finally
        {
            _dbLock.Release();
        }
    }

    public async Task SaveCommitAsync(WorkspaceCommitRecord commit, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(commit);

        await _dbLock.WaitAsync(ct);
        try
        {
            _commits.Upsert(commit);
        }
        finally
        {
            _dbLock.Release();
        }
    }

    public async Task SaveCommitsAsync(IReadOnlyList<WorkspaceCommitRecord> commits, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(commits);

        await _dbLock.WaitAsync(ct);
        try
        {
            _db.BeginTrans();
            try
            {
                foreach (var commit in commits)
                {
                    _commits.Upsert(commit);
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

    public async Task<IReadOnlyList<TaskRecord>> ListPlanTasksAsync(Guid planId, CancellationToken ct = default)
    {
        await _dbLock.WaitAsync(ct);
        try
        {
            return _tasks.Find(t => t.PlanId == planId)
                .Where(t => !PlanTaskRecords.IsPlanningCall(t))
                .OrderBy(t => t.Sequence)
                .ToList();
        }
        finally
        {
            _dbLock.Release();
        }
    }
}
