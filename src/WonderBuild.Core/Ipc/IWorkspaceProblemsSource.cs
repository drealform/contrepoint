using System;
using System.Threading;
using System.Threading.Tasks;

namespace WonderBuild.Core.Ipc;

/// <summary>
/// What the editor reports about the workspace's health: the Problems list (live counts and, on request, the entries)
/// and whether its language server loaded every project.
/// </summary>
public interface IWorkspaceProblemsSource
{
    bool IsConnected { get; }

    /// <summary>Raised on the IPC thread whenever the editor reports new counts (and once per connection).</summary>
    event Action<ProblemsSummaryPayload>? ProblemsSummaryChanged;

    Task<ProblemsPayload> GetProblemsAsync(ProblemsRequest request, CancellationToken ct = default);

    /// <summary>Restarts the editor's language server (offered in <see cref="ProblemsSummaryPayload.CanRestartLanguageServer"/>); false when it did not.</summary>
    Task<bool> RestartLanguageServerAsync(CancellationToken ct = default);

    /// <summary>The editor's last project-index check; null before one arrives and after a disconnect.</summary>
    LanguageIndexStatusPayload? LanguageIndex { get; }

    /// <summary>Raised on the IPC thread when the editor reports a new check, and with null on a disconnect.</summary>
    event Action<LanguageIndexStatusPayload?>? LanguageIndexChanged;

    /// <summary>The editor side stopped looking usages up: they kept running out of time. False again after a disconnect.</summary>
    bool UsagesOff { get; }

    /// <summary>Raised on the IPC thread when <see cref="UsagesOff"/> changes.</summary>
    event Action<bool>? UsagesOffChanged;
}
