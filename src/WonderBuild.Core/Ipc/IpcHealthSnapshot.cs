using System;

namespace WonderBuild.Core.Ipc;

/// <summary>
/// Immutable snapshot representing the operational health and activity of the IPC pipe bridge.
/// </summary>
public sealed record IpcHealthSnapshot(
    bool IsConnected,
    string PipeName,
    long LastRoundTripMs,
    long TotalCommandsSent,
    long TotalTimeouts,
    long TotalErrors,
    int PendingRequestCount,
    DateTime? LastActivityUtc
)
{
    public static IpcHealthSnapshot Disconnected(string pipeName = WonderBuild.Core.Configuration.BrainLaunchOptions.DefaultHandsPipeName) =>
        new(false, pipeName, 0, 0, 0, 0, 0, null);
}
