namespace WonderBuild.Hands.Host.Remote;

/// <summary>What the app tells the plugin about itself in <c>editor/hello</c>.</summary>
public sealed record EditorAppInfo(string AppVersion, int AppPid);
