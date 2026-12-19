using System;
using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using WonderBuild.Core.Models;

namespace WonderBuild.Core.History;

/// <summary>
/// Changes to a workspace's record one at a time. Several writers read the record, change their own fields and save it
/// whole (the Workspace settings' Save and Reset Repository Choice, the scope picker, the in-app host's answers to its
/// repository and harness questions); two of them overlapping would each save the other's fields as they read them.
/// Every writer goes through <see cref="UpdateExclusionsAsync"/>, which serializes them per repository and workspace key.
/// </summary>
public static class WorkspaceExclusionUpdates
{
    private static readonly ConditionalWeakTable<IWorkspaceExclusionRepository, ConcurrentDictionary<string, SemaphoreSlim>> Gates = new();

    /// <summary>
    /// Reads the workspace's record, applies <paramref name="update"/> and saves what it returns, while any other update
    /// of the same workspace in <paramref name="repository"/> waits. <paramref name="update"/> returns null to save
    /// nothing. Returns the record saved, or null.
    /// </summary>
    public static async Task<WorkspaceExclusionRecord?> UpdateExclusionsAsync(
        this IWorkspaceExclusionRepository repository,
        string workspaceKey,
        string? workspaceRoot,
        Func<WorkspaceExclusionRecord, WorkspaceExclusionRecord?> update,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(repository);
        ArgumentException.ThrowIfNullOrWhiteSpace(workspaceKey);
        ArgumentNullException.ThrowIfNull(update);

        var gate = Gates.GetValue(repository, _ => new ConcurrentDictionary<string, SemaphoreSlim>(StringComparer.OrdinalIgnoreCase))
            .GetOrAdd(workspaceKey, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var stored = await repository.GetExclusionsAsync(workspaceKey, workspaceRoot, ct).ConfigureAwait(false);
            if (update(stored) is not { } updated) return null;
            await repository.SaveExclusionsAsync(updated, ct).ConfigureAwait(false);
            return updated;
        }
        finally
        {
            gate.Release();
        }
    }
}
