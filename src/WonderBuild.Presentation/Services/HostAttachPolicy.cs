using System;
using System.Threading;
using System.Threading.Tasks;
using WonderBuild.Core.Ipc;

namespace WonderBuild.Presentation.Services;

/// <summary>How an editor window came to ask for the Brain.</summary>
public enum HostAttachReason
{
    /// <summary>The window just opened (Hands found a Brain on its control pipe).</summary>
    Startup,

    /// <summary>The user ran a WonderBuild command in the window (Show or Open App, Open App).</summary>
    Command,

    /// <summary>The Brain's own reconnect found an editor with another workspace on its pipe.</summary>
    Reconnect,

    /// <summary>
    /// The editor the app asked to open a folder (Open repository root) came back on that folder, within a short while
    /// (<see cref="InAppEditorHosts"/>): the user chose it there already, so it connects without a second question.
    /// </summary>
    FolderOpened
}

/// <summary>An editor window the Brain could connect to.</summary>
public sealed record HostCandidate(string PipeName, string? WorkspaceRoot, string? WorkspaceName, HostAttachReason Reason)
{
    public string? WorkspaceKey => WorkspaceInfoPayload.ComputeWorkspaceKey(WorkspaceRoot);

    public string DisplayName =>
        !string.IsNullOrWhiteSpace(WorkspaceName) ? WorkspaceName!
        : !string.IsNullOrWhiteSpace(WorkspaceRoot) ? System.IO.Path.GetFileName(WorkspaceRoot!.TrimEnd('\\', '/'))
        : "a window without a folder";
}

public enum HostAttachDecision
{
    /// <summary>Nothing to do (already connected to it, or a window that only opened while another one is connected).</summary>
    Ignore,

    /// <summary>Already connected to that window: bring the Brain to the front.</summary>
    FocusOnly,

    /// <summary>Same workspace (or the Brain has none yet): connect without asking.</summary>
    Connect,

    /// <summary>Another workspace: the user confirms first.</summary>
    Ask
}

/// <summary>The connection the Brain holds; implemented by <see cref="PeripheralSyncCoordinator"/>.</summary>
public interface IHostSwitchTarget
{
    bool IsConnected { get; }

    /// <summary>The pipe of the connected editor; null while disconnected.</summary>
    string? ConnectedPipeName { get; }

    /// <summary>The workspace the Brain is on: the connected editor's, or the last connected one's.</summary>
    string? WorkspaceKey { get; }
    string? WorkspaceName { get; }

    /// <summary>An editor was connected and the connection dropped (not a switch, close or exit); cleared on the next link.</summary>
    bool IsConnectionLost { get; }

    /// <summary>An editor connected on its own (a reconnect) and was refused until the user confirms it.</summary>
    event Action<HostCandidate>? WorkspaceSwitchRequested;

    /// <summary>The connected editor dropped unexpectedly (<see cref="IsConnectionLost"/> turned true).</summary>
    event Action? ConnectionLost;

    /// <summary>
    /// The app asked the editor on <paramref name="pipeName"/> to open a folder: its drop within <paramref name="window"/>
    /// is no lost connection (it comes back on that folder, <see cref="HostAttachReason.FolderOpened"/>). Not back by
    /// then: lost as usual.
    /// </summary>
    void ExpectReopen(string pipeName, TimeSpan window) { }

    /// <summary>
    /// Leaves the current editor (if any) and connects to the window the user confirmed. Its handshake is admitted only
    /// when that window still has the confirmed folder; another window on the pipe is refused and asked about again.
    /// </summary>
    Task SwitchHostAsync(HostCandidate confirmed, CancellationToken ct = default);
}

/// <summary>When the Brain connects to an editor window, and what it asks first (docs/hands-protocol.md, "Control pipe").</summary>
public static class HostAttachPolicy
{
    public const string ConnectChoice = "Connect";
    public const string NotNowChoice = "Not now";
    public const string OkChoice = "OK";

    /// <summary>
    /// The <see cref="BrainAttachRequest.Reason"/> of <see cref="HostAttachReason.FolderOpened"/>: from the in-app editor
    /// hosts only (the control pipe accepts startup and command).
    /// </summary>
    public const string FolderOpenedReason = "folderOpened";

    public const string ConnectionLostTitle = "Connection lost";

    /// <summary>Why Task, Bug and Plan runs are refused while the connection is lost.</summary>
    public const string NotConnectedReason = "Not connected to an editor: tasks run again once you reconnect one.";

    /// <summary>Why Task, Bug and Plan runs are refused after the editor left on purpose (closed its folder or window).</summary>
    public const string EditorLeftReason = "Not connected to an editor: the editor closed its folder or window. Tasks run again once an editor connects.";

    public static string ConnectionLostMessage(string? workspaceName) =>
        $"The connection to the editor{(string.IsNullOrWhiteSpace(workspaceName) ? "" : $" ('{workspaceName}')")} was lost.\n\n" +
        "Tasks cannot run until an editor is connected again. When an editor window with a folder is available, " +
        "Contrepoint asks before it reconnects.";

    /// <param name="declined">The user answered "Not now" for this workspace and has not asked from a window since.</param>
    /// <param name="connectionLost">The Brain's editor dropped (<see cref="IHostSwitchTarget.IsConnectionLost"/>).</param>
    public static HostAttachDecision Decide(bool isConnected, string? connectedPipeName, string? currentWorkspaceKey, HostCandidate candidate, bool declined,
        bool connectionLost = false)
    {
        ArgumentNullException.ThrowIfNull(candidate);

        if (isConnected && string.Equals(connectedPipeName, candidate.PipeName, StringComparison.Ordinal))
        {
            return candidate.Reason == HostAttachReason.Command ? HostAttachDecision.FocusOnly : HostAttachDecision.Ignore;
        }

        // A window that only opened never takes the Brain from a connected one; a command there does (after asking).
        if (isConnected && candidate.Reason != HostAttachReason.Command) return HostAttachDecision.Ignore;

        // The folder the user chose in that editor when the app asked (Open repository root): asked once is enough, also
        // after the connection it dropped to open it.
        if (candidate.Reason == HostAttachReason.FolderOpened) return HostAttachDecision.Connect;

        // INVARIANT: after a lost connection nothing reconnects without the user's yes, not even the same folder. A window
        // without a folder (a closed folder, before the next one opens) is not asked about unless a command there asks.
        if (connectionLost)
        {
            if (candidate.Reason == HostAttachReason.Command) return HostAttachDecision.Ask;
            if (candidate.WorkspaceKey == null) return HostAttachDecision.Ignore;
            return declined ? HostAttachDecision.Ignore : HostAttachDecision.Ask;
        }

        bool sameWorkspace = currentWorkspaceKey == null ||
            string.Equals(currentWorkspaceKey, candidate.WorkspaceKey, StringComparison.OrdinalIgnoreCase);
        if (sameWorkspace) return HostAttachDecision.Connect;

        if (candidate.Reason == HostAttachReason.Command) return HostAttachDecision.Ask;
        return declined ? HostAttachDecision.Ignore : HostAttachDecision.Ask;
    }

    public static string QuestionTitle => "Connect to another folder?";
    public static string ReconnectTitle => "Reconnect to the editor?";

    /// <param name="sameWorkspace">The window has the folder WonderBuild is on (a reconnect after a lost connection).</param>
    public static string Question(HostCandidate candidate, string? currentWorkspaceName, bool isConnected, bool taskRunning, bool sameWorkspace = false)
    {
        string current = string.IsNullOrWhiteSpace(currentWorkspaceName) ? "the previous folder" : $"'{currentWorkspaceName}'";
        string message = sameWorkspace
            ? $"An editor window with '{candidate.DisplayName}' is available. Reconnect Contrepoint to it?"
            : $"An editor window with '{candidate.DisplayName}' asks to connect.\n\n" +
              $"Contrepoint is on {current}{(isConnected ? " and still connected to it" : "")}. Connecting switches to the new " +
              $"folder's sessions; {current} keeps its sessions in the history and gets them back when you connect to it again.";
        // Reconnecting to the same folder keeps the running task, so there is nothing to warn about.
        if (taskRunning && !sameWorkspace)
        {
            message += "\n\nThe running task will be stopped. You can retry it after connecting to " + current + " again.";
        }
        return message;
    }
}
