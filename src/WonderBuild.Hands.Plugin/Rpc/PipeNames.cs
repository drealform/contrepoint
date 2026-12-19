namespace WonderBuild.Hands.Host.Rpc;

/// <summary>
/// The shared Hands pipe name (docs/hands-protocol.md, Transport); a configured name (an e2e run's) takes its place.
/// </summary>
public static class PipeNames
{
    public const string Default = "WonderBuildBridge";
}

/// <summary>How a window got its pipe: the shared default, its own fallback, or a configured (test) name.</summary>
public enum PipeScope
{
    Default,
    Fallback,
    Isolated,
}
