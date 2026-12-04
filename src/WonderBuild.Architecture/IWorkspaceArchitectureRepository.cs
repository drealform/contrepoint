using System.Threading;
using System.Threading.Tasks;

namespace WonderBuild.Architecture;

/// <summary>
/// Persists per-workspace architecture DAG records in LiteDB (<c>workspace_architecture</c>).
/// Callers must not invoke this port when <c>UserSettings.EnableArchitectureDag</c> is false.
/// </summary>
public interface IWorkspaceArchitectureRepository
{
    Task<WorkspaceArchitectureRecord?> GetArchitectureAsync(string workspaceKey, CancellationToken ct = default);
    Task SaveArchitectureAsync(WorkspaceArchitectureRecord record, CancellationToken ct = default);
    Task DeleteArchitectureAsync(string workspaceKey, CancellationToken ct = default);
}
