using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WonderBuild.Core.History;
using WonderBuild.Core.Ipc;

namespace WonderBuild.Presentation.Services;

/// <summary>
/// "Don't ask again for this workspace" on Usages Unavailable, kept in the workspace's own record (keyed as the app keys
/// the workspace: its folder) with the projects that were not loaded then.
/// </summary>
public sealed class UsageGapPreferences
{
    private readonly IWorkspaceExclusionRepository? _repository;

    /// <param name="repository">Null where the app keeps no workspace records (some tests): always asks, remembers nothing.</param>
    public UsageGapPreferences(IWorkspaceExclusionRepository? repository)
    {
        _repository = repository;
    }

    /// <summary>A "don't ask again" can be kept: the checkbox is offered only then.</summary>
    public bool CanRemember => _repository != null;

    /// <summary>
    /// True when the user chose not to be asked for this workspace and every project missing now was missing then.
    /// A gap with no project named (the language service not ready, say) is always asked.
    /// </summary>
    public async Task<bool> IsSkippedAsync(string? workspaceRoot, IReadOnlyList<string> unloadedProjects, CancellationToken ct)
    {
        if (_repository == null || unloadedProjects.Count == 0 || WorkspaceInfoPayload.ComputeWorkspaceKey(workspaceRoot) is not { } key) return false;
        var record = await _repository.GetExclusionsAsync(key, workspaceRoot!, ct).ConfigureAwait(false);
        if (record.UsageGapSkippedProjects is not { Count: > 0 } skipped) return false;
        var known = new HashSet<string>(skipped.Select(Normalize), StringComparer.OrdinalIgnoreCase);
        return unloadedProjects.All(p => known.Contains(Normalize(p)));
    }

    /// <summary>Remembers the choice with the projects missing now (added to any remembered before).</summary>
    public async Task SkipAsync(string? workspaceRoot, IReadOnlyList<string> unloadedProjects, CancellationToken ct)
    {
        if (_repository == null || unloadedProjects.Count == 0 || WorkspaceInfoPayload.ComputeWorkspaceKey(workspaceRoot) is not { } key) return;
        await _repository.UpdateExclusionsAsync(key, workspaceRoot!, record => record with
        {
            UsageGapSkippedProjects = (record.UsageGapSkippedProjects ?? new List<string>())
                .Concat(unloadedProjects.Select(Normalize))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList(),
            UpdatedAtUtc = DateTime.UtcNow,
        }, ct).ConfigureAwait(false);
    }

    private static string Normalize(string project) => project.Replace('\\', '/').Trim();
}
