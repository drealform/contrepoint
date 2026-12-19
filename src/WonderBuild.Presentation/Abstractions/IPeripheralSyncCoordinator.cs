using System;
using System.ComponentModel;
using System.Threading;
using System.Threading.Tasks;
using WonderBuild.Core.Ipc;

namespace WonderBuild.Presentation.Abstractions;

public interface IPeripheralSyncCoordinator : INotifyPropertyChanged, IAsyncDisposable
{
    bool IsConnected { get; }
    string ConnectionStatus { get; }
    string ActiveFilePath { get; }
    int ActiveFileVersion { get; }
    string? WorkspaceRootPath { get; }
    string? WorkspaceKey { get; }
    string? WorkspaceName { get; }
    IEditorPeripheral Peripheral { get; }

    /// <summary>A linked editor dropped and none is linked again yet: tasks are refused, the session bar says so.</summary>
    bool IsConnectionLost => false;

    /// <summary>
    /// The linked editor left on purpose (closed its folder or window) and none is linked again yet: tasks are refused,
    /// as after a lost connection, but nothing was lost.
    /// </summary>
    bool HasEditorLeft => false;

    event Action<MutationStatusEventPayload>? MutationStatusReceived;
    event Action<MutationDisarmedEventPayload>? MutationDisarmed;
    event Action? HostDisconnected;

    Task StartAsync(int timeoutMs = 2500, CancellationToken ct = default);
    Task RefreshWorkspaceInfoAsync(CancellationToken ct = default);
}
