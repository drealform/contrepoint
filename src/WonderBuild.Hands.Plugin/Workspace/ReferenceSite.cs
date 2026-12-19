namespace WonderBuild.Hands.Host.Workspace;

/// <summary>A reference the language service found: the file and the 0-based line.</summary>
public readonly record struct ReferenceSite(string FilePath, int Line);
