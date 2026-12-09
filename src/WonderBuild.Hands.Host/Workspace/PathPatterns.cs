using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace WonderBuild.Hands.Host.Workspace;

/// <summary>
/// The symbol map's exclude patterns on workspace-relative POSIX paths, as VS Code Hands reads them (<c>**/bin/**</c>,
/// <c>*.min.js</c>, a bare folder name). Case-insensitive. Scope patterns are read by the shared ScopePatterns.
/// </summary>
public static class PathPatterns
{
    /// <summary>
    /// An exclude pattern as a test: a glob matches the path (one starting <c>**/</c> anywhere in it); a bare name
    /// matches that file or folder anywhere, whole ("app.js" never excludes "MyApp.js"); a name ending in '/' matches
    /// that folder; a bare name starting '.' is also a suffix (".g.cs" excludes "Model.g.cs"), as in the Brain's
    /// ExclusionPatternMatcher.
    /// </summary>
    public static Func<string, bool> Exclude(string raw)
    {
        string p = Posix(raw).Trim();
        if (p.Length == 0) return _ => false;
        if (p.Contains('*'))
        {
            var regex = new Regex("^" + GlobToRegex(p.StartsWith("**/", StringComparison.Ordinal) || p.StartsWith("/", StringComparison.Ordinal) ? p : "**/" + p) + "$", RegexOptions.IgnoreCase);
            return relative => regex.IsMatch(relative);
        }
        string name = p.TrimEnd('/').ToLowerInvariant();
        bool folderOnly = p.EndsWith("/", StringComparison.Ordinal);
        bool suffix = !folderOnly && name.StartsWith(".", StringComparison.Ordinal);
        return relative =>
        {
            string path = "/" + relative.ToLowerInvariant();
            return path.Contains("/" + name + "/")
                || (!folderOnly && path.EndsWith("/" + name, StringComparison.Ordinal))
                || (suffix && path.EndsWith(name, StringComparison.Ordinal));
        };
    }

    public static string Posix(string path) => path.Replace('\\', '/');

    private static string GlobToRegex(string glob)
    {
        string escaped = Regex.Escape(glob).Replace(@"\*", "*").Replace(@"\?", "?");
        return escaped
            .Replace("**/", "\u0000")
            .Replace("/**", "\u0001")
            .Replace("**", "\u0002")
            .Replace("*", "[^/]*")
            .Replace("?", "[^/]")
            .Replace("\u0000", "(?:.*/)?")
            .Replace("\u0001", "(?:/.*)?")
            .Replace("\u0002", ".*");
    }
}
