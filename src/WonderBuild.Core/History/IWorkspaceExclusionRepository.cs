using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using WonderBuild.Core.Models;

namespace WonderBuild.Core.History;

public interface IWorkspaceExclusionRepository
{
    Task<WorkspaceExclusionRecord> GetExclusionsAsync(string workspaceKey, string? workspaceRoot = null, CancellationToken ct = default);
    Task SaveExclusionsAsync(WorkspaceExclusionRecord record, CancellationToken ct = default);
    Task<IReadOnlyList<WorkspaceExclusionRecord>> ListWorkspaceExclusionsAsync(CancellationToken ct = default);
}
