using System;
using System.Threading;
using System.Threading.Tasks;

namespace WonderBuild.Core.Ipc;

/// <summary>The editor's Problems list: live counts and, on request, the entries themselves.</summary>
public interface IWorkspaceProblemsSource
{
    bool IsConnected { get; }

    /// <summary>Raised on the IPC thread whenever the editor reports new counts (and once per connection).</summary>
    event Action<ProblemsSummaryPayload>? ProblemsSummaryChanged;

    Task<ProblemsPayload> GetProblemsAsync(ProblemsRequest request, CancellationToken ct = default);
}
