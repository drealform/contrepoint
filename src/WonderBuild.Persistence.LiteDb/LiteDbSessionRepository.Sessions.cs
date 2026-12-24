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

    public Task<SessionRecord?> GetSessionAsync(Guid id, CancellationToken ct = default)
    {
        return _gate.RunAsync<SessionRecord?>(() =>
        {
            return _sessions.FindById(id);
        }, ct);
    }

    public Task<IReadOnlyList<SessionRecord>> ListSessionsAsync(string? workspaceKey = null, CancellationToken ct = default)
    {
        return _gate.RunAsync<IReadOnlyList<SessionRecord>>(() =>
        {
            var query = _sessions.Query();
            if (!string.IsNullOrEmpty(workspaceKey))
            {
                query = query.Where(s => s.WorkspaceKey == workspaceKey);
            }

            return query.OrderByDescending(s => s.UpdatedAtUtc).ToList();
        }, ct);
    }

    public Task SaveSessionAsync(SessionRecord session, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(session);

        return _gate.RunAsync(() =>
        {
            _sessions.Upsert(session);
        }, ct);
    }

    public Task DeleteSessionAsync(Guid sessionId, CancellationToken ct = default)
    {
        return _gate.RunAsync(() =>
        {
            var tasks = _tasks.Find(t => t.SessionId == sessionId).ToList();
            _db.BeginTrans();
            try
            {
                foreach (var task in tasks)
                {
                    DeleteTaskInternal(task);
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
        }, ct);
    }

    // --- Plan Operations ---

    public Task<PlanRecord?> GetPlanAsync(Guid id, CancellationToken ct = default)
    {
        return _gate.RunAsync<PlanRecord?>(() =>
        {
            return _plans.FindById(id);
        }, ct);
    }

    public Task<IReadOnlyList<PlanRecord>> ListPlansAsync(Guid sessionId, CancellationToken ct = default)
    {
        return _gate.RunAsync<IReadOnlyList<PlanRecord>>(() =>
        {
            return _plans.Find(p => p.SessionId == sessionId)
                .OrderByDescending(p => p.CreatedAtUtc)
                .ToList();
        }, ct);
    }

    public Task SavePlanAsync(PlanRecord plan, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(plan);

        return _gate.RunAsync(() =>
        {
            _plans.Upsert(plan);
        }, ct);
    }

    public Task SavePlansAsync(IReadOnlyList<PlanRecord> plans, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(plans);

        return _gate.RunAsync(() =>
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
        }, ct);
    }

    public Task DeletePlanAsync(Guid planId, CancellationToken ct = default)
    {
        return _gate.RunAsync(() =>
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
        }, ct);
    }

    // --- Workspace Commit Operations ---

    public Task<IReadOnlyList<WorkspaceCommitRecord>> ListCommitsAsync(Guid sessionId, CancellationToken ct = default)
    {
        return _gate.RunAsync<IReadOnlyList<WorkspaceCommitRecord>>(() =>
        {
            return _commits.Find(c => c.SessionId == sessionId)
                .OrderBy(c => c.CreatedAtUtc)
                .ToList();
        }, ct);
    }

    public Task SaveCommitAsync(WorkspaceCommitRecord commit, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(commit);

        return _gate.RunAsync(() =>
        {
            _commits.Upsert(commit);
        }, ct);
    }

    public Task SaveCommitsAsync(IReadOnlyList<WorkspaceCommitRecord> commits, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(commits);

        return _gate.RunAsync(() =>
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
        }, ct);
    }

    public Task<IReadOnlyList<TaskRecord>> ListPlanTasksAsync(Guid planId, CancellationToken ct = default)
    {
        return _gate.RunAsync<IReadOnlyList<TaskRecord>>(() =>
        {
            return _tasks.Find(t => t.PlanId == planId)
                .Where(t => !PlanTaskRecords.IsPlanningCall(t))
                .OrderBy(t => t.Sequence)
                .ToList();
        }, ct);
    }
}
