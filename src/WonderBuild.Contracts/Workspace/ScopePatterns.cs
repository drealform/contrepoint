using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace WonderBuild.Contracts.Workspace;

/// <summary>
/// Scope folder patterns, read one way by the Brain's scope filter and by every Hands: VS Code Hands has its own copy
/// (scopePatternMatcher in workspaceCommands.ts), Visual Studio Hands uses this class. A path is workspace-relative and
/// matched whole, case-insensitively: a pattern without '*' is a folder (and everything under it) or one file, '**/'
/// spans any leading folders or none, a trailing '/**' is the folder and everything under it, '*' stays within one
/// folder. The cases they must all agree on are in tests/Shared/scope-patterns.json.
/// </summary>
public static class ScopePatterns
{
    /// <summary>One pattern as a test on a workspace-relative path ('\' or '/' separators).</summary>
    public static Func<string, bool> Matcher(string raw)
    {
        string p = raw.Trim().Replace('\\', '/');
        if (p.StartsWith("./", StringComparison.Ordinal)) p = p.Substring(2);
        bool wildcard = p.IndexOf('*') >= 0;
        string glob = wildcard ? p : p.TrimEnd('/') + "/**";
        var regex = new Regex("^" + GlobToRegex(glob) + "$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        string? exactFile = wildcard ? null : p;
        return relativePath =>
        {
            string path = relativePath.Replace('\\', '/');
            return regex.IsMatch(path) || (exactFile != null && string.Equals(path, exactFile, StringComparison.OrdinalIgnoreCase));
        };
    }

    /// <summary>A test that is true when any of the patterns matches; blank patterns are skipped. Build it once per filter.</summary>
    public static Func<string, bool> MatchAny(IEnumerable<string>? patterns)
    {
        var matchers = (patterns ?? Enumerable.Empty<string>()).Where(p => !string.IsNullOrWhiteSpace(p)).Select(Matcher).ToList();
        return relativePath => matchers.Any(m => m(relativePath));
    }

    private static string GlobToRegex(string glob)
    {
        string source = Regex.Escape(glob).Replace(@"\*", "*")
            .Replace("**/", "\u0000");                       // '**/': any leading folders, or none
        if (source.EndsWith("/**", StringComparison.Ordinal))
        {
            source = source.Substring(0, source.Length - 3) + "\u0001"; // trailing '/**': the folder and everything under it
        }
        return source
            .Replace("**", "\u0002")
            .Replace("*", "[^/]*")
            .Replace("\u0000", "(?:.*/)?")
            .Replace("\u0001", "(?:/.*)?")
            .Replace("\u0002", ".*");
    }
}
