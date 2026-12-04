using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;

namespace WonderBuild.Architecture;

/// <summary>
/// In-memory <see cref="IWorkspaceArchitectureRepository"/>: the companion of the ephemeral session repository
/// (tests, and the fallback when the history database cannot be opened). Records live for the process only.
/// </summary>
public sealed class InMemoryWorkspaceArchitectureRepository : IWorkspaceArchitectureRepository
{
    private readonly ConcurrentDictionary<string, WorkspaceArchitectureRecord> _workspaceArchitectures = new(StringComparer.OrdinalIgnoreCase);

    public Task<WorkspaceArchitectureRecord?> GetArchitectureAsync(string workspaceKey, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workspaceKey);
        return Task.FromResult(_workspaceArchitectures.TryGetValue(workspaceKey, out var record) ? record : null);
    }

    public Task SaveArchitectureAsync(WorkspaceArchitectureRecord record, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(record);
        ArgumentException.ThrowIfNullOrWhiteSpace(record.WorkspaceKey);
        _workspaceArchitectures[record.WorkspaceKey] = record;
        return Task.CompletedTask;
    }

    public Task DeleteArchitectureAsync(string workspaceKey, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workspaceKey);
        _workspaceArchitectures.TryRemove(workspaceKey, out _);
        return Task.CompletedTask;
    }
}
