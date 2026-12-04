using System.Text.Json.Serialization;
using WonderBuild.Core.Attributes;

namespace WonderBuild.Core.Ipc;

/// <summary>
/// An editor window asks the running Brain to connect to it (docs/hands-protocol.md, "Control pipe"). Sent by Hands over the Brain's
/// control pipe (<see cref="BrainControlProtocol.ControlPipeName"/>) after it listens on <see cref="PipeName"/>.
/// </summary>
/// <param name="PipeName">The bridge pipe this window listens on (the default pipe, or the window's own fallback pipe).</param>
/// <param name="WorkspaceRoot">The window's first workspace folder; none for a window without a folder.</param>
/// <param name="WorkspaceName">The window's workspace name, for the Brain's question.</param>
/// <param name="Reason">
/// <see cref="BrainControlProtocol.ReasonStartup"/> (the window just opened; the Brain asks only while no editor is
/// connected) or <see cref="BrainControlProtocol.ReasonCommand"/> (the user ran a WonderBuild command there).
/// </param>
[GenerateTypeScript]
public sealed record BrainAttachRequest(
    [property: JsonPropertyName("pipeName")] string PipeName,
    [property: JsonPropertyName("workspaceRoot")] string? WorkspaceRoot,
    [property: JsonPropertyName("workspaceName")] string? WorkspaceName,
    [property: JsonPropertyName("reason")] string Reason
);

/// <summary>The Brain's answer on its control pipe: whether an editor is connected, and which one.</summary>
/// <param name="Connected">An editor is connected now.</param>
/// <param name="ConnectedPipeName">The pipe of the connected editor; none while disconnected.</param>
/// <param name="WorkspaceName">The workspace the Brain is on (connected or last connected), if any.</param>
[GenerateTypeScript]
public sealed record BrainControlStatus(
    [property: JsonPropertyName("connected")] bool Connected,
    [property: JsonPropertyName("connectedPipeName")] string? ConnectedPipeName,
    [property: JsonPropertyName("workspaceName")] string? WorkspaceName
);

/// <summary>
/// The Brain's control pipe: one JSON-RPC request per connection, answered with a <see cref="BrainControlStatus"/>.
/// INVARIANT: the names and methods are also written in WonderBuild.Hands/src/ipc/brainControl.ts; change both.
/// </summary>
public static class BrainControlProtocol
{
    /// <summary>Returns the status only.</summary>
    public const string MethodStatus = "brain/status";

    /// <summary>Takes a <see cref="BrainAttachRequest"/>; answers with the status before the Brain connects or asks.</summary>
    public const string MethodAttach = "brain/attach";

    public const string ReasonStartup = "startup";
    public const string ReasonCommand = "command";

    /// <summary>The control pipe of the default profile, whichever bridge pipe its Brain uses.</summary>
    public const string DefaultControlPipeName = "WonderBuildBridge.control";

    /// <summary>
    /// The control pipe of a Brain: the default one for the default profile (also for a Brain started on a window's
    /// fallback pipe), else the isolated profile's own bridge pipe name plus ".control" (Hands sets the two together).
    /// </summary>
    public static string ControlPipeName(string? profileRoot, string handsPipeName) =>
        profileRoot == null ? DefaultControlPipeName : handsPipeName + ".control";
}
