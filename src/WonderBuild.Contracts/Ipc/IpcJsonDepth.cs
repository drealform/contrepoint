namespace WonderBuild.Core.Ipc;

/// <summary>
/// How deep a JSON message between the app, the editor host and an editor plugin may nest, shared by every side that
/// reads or writes one (the host's CommandRouter and JsonRpcPeer, the app's NamedPipeBridgeClient).
/// </summary>
/// <remarks>
/// A symbol tree is the deepest thing a message carries: the host cuts it at <see cref="MaxSymbolLevels"/> levels
/// (Core.SymbolDepth.DefaultMax in WonderBuild.Hands.Host, which a test keeps equal), and each level is two JSON levels (the
/// symbol and its children), plus the envelope, the outline around the tree and a leaf's range. System.Text.Json's
/// default, 64, failed an outline deeper than about 31 levels: the answer could not be read, and the request timed out.
/// </remarks>
public static class IpcJsonDepth
{
    /// <summary>The deepest symbol tree a message carries.</summary>
    public const int MaxSymbolLevels = 256;

    /// <summary>The JSON depth a message may have.</summary>
    public const int Max = MaxSymbolLevels * 2 + 16;
}
