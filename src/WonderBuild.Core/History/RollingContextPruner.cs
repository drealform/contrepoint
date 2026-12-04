using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Serilog;
using WonderBuild.Core.Models;

namespace WonderBuild.Core.History;

public sealed class RollingContextPruner
{
    private readonly ISessionRepository _repository;
    private readonly int _retainedFullContextTaskCount;

    public RollingContextPruner(ISessionRepository repository, int retainedFullContextTaskCount = 2)
    {
        _repository = repository ?? throw new ArgumentNullException(nameof(repository));
        _retainedFullContextTaskCount = Math.Max(1, retainedFullContextTaskCount);
    }

    public async Task PruneSessionContextsAsync(Guid sessionId, CancellationToken ct = default)
    {
        try
        {
            var tasks = await _repository.ListTasksAsync(sessionId, ct);
            if (tasks.Count <= _retainedFullContextTaskCount)
            {
                return;
            }

            // Order descending to identify tasks beyond the retention window
            var completedTasks = tasks
                .Where(t => t.Status is TaskRunStatus.Completed or TaskRunStatus.Failed or TaskRunStatus.Cancelled)
                .OrderByDescending(t => t.Sequence)
                .ToList();

            if (completedTasks.Count <= _retainedFullContextTaskCount)
            {
                return;
            }

            var tasksToPrune = completedTasks
                .Skip(_retainedFullContextTaskCount)
                .Where(t => t.ContextId.HasValue)
                .ToList();

            foreach (var task in tasksToPrune)
            {
                if (task.ContextId == null) continue;

                var contextId = task.ContextId.Value;
                Log.Debug("[History] Pruning context {ContextId} for Task #{Sequence} ({Title}) to conserve blob storage.",
                    contextId, task.Sequence, task.Title);

                await _repository.DeleteTaskContextAsync(contextId, ct);
                await _repository.SaveTaskAsync(task with { ContextId = null }, ct);
            }
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            Log.Warning(ex, "[History] Error during rolling context pruning for session {SessionId}", sessionId);
        }
    }
}