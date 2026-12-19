using System;
using System.IO;

namespace WonderBuild.Hands.Host.Workspace;

/// <summary>File paths as editors and the app compare them: full, with the platform's separator, case ignored.</summary>
public static class FilePaths
{
    public static bool SamePath(string a, string b) =>
        string.Equals(Normalize(a).TrimEnd('\\', '/'), Normalize(b).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Full and with the platform's separator, as written: no link is followed. The workspace boundary follows them
    /// (WorkspaceFiles.IsInsideResolved in the app's host).
    /// </summary>
    public static string Normalize(string path) => Path.GetFullPath(path.Replace('/', Path.DirectorySeparatorChar));
}
