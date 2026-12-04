using System.Threading;
using System.Threading.Tasks;

namespace WonderBuild.Core.Ipc;

/// <summary>
/// Error diagnostics reported by the editor's language servers. Kept apart from <see cref="IEditorPeripheral"/> so only
/// the correction pass depends on it.
/// </summary>
public interface IDiagnosticsSource
{
    Task<DiagnosticsPayload> GetDiagnosticsAsync(DiagnosticsRequest request, CancellationToken ct = default);
}
