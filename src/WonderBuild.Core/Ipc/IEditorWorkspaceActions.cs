namespace WonderBuild.Core.Ipc;

/// <summary>
/// Editor actions around workspace commits (docs/workspace-commits.md). Every call needs a connected editor: callers
/// check <see cref="IsConnected"/> first, and a failed call throws with the editor's reason.
/// </summary>
public interface IEditorWorkspaceActions
{
    bool IsConnected { get; }

    /// <summary>What the connected editor can do (host/getInfo); everything when it is unknown (an older Hands).</summary>
    HostCapabilities HostCapabilities => HandsProtocol.LegacyVsCodeHost.Capabilities;

    /// <summary>Files with unsaved edits (absolute paths).</summary>
    Task<IReadOnlyList<string>> ListDirtyFilesAsync(CancellationToken ct = default);

    /// <summary>Saves every editor; returns the files still unsaved afterwards (empty when all were saved).</summary>
    Task<IReadOnlyList<string>> SaveAllAsync(CancellationToken ct = default);

    Task ShowCommitChangesAsync(ShowCommitChangesPayload payload, CancellationToken ct = default);
}
