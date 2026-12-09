using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace WonderBuild.Core.Configuration;

public static class ExclusionPatternMatcher
{
    public static bool IsExcluded(string filePath, IEnumerable<string>? patterns)
    {
        if (string.IsNullOrWhiteSpace(filePath) || patterns == null) return false;

        string normalizedPath = filePath.Trim().Replace('\\', '/');

        foreach (var pattern in patterns)
        {
            if (string.IsNullOrWhiteSpace(pattern)) continue;
            string p = pattern.Trim().Replace('\\', '/');

            // A name glob ("*.min.js", "*bundle*.js") matches the file name in any folder, as "**/" + it.
            if (p.StartsWith('*') && !p.StartsWith("**", StringComparison.Ordinal) && !p.Contains('/'))
                p = "**/" + p;

            // Exact match
            if (string.Equals(normalizedPath, p, StringComparison.OrdinalIgnoreCase))
                return true;

            // Directory pattern: **/dir/** or dir/** or **/dir
            if (p.StartsWith("**/") && p.EndsWith("/**"))
            {
                string middle = p[3..^3];
                if (normalizedPath.Contains($"/{middle}/", StringComparison.OrdinalIgnoreCase) ||
                    normalizedPath.StartsWith($"{middle}/", StringComparison.OrdinalIgnoreCase))
                    return true;
            }

            // Suffix pattern: **/suffix
            if (p.StartsWith("**/"))
            {
                string suffix = p[3..];
                if (suffix.StartsWith('*'))
                {
                    string ext = suffix[1..];
                    if (normalizedPath.EndsWith(ext, StringComparison.OrdinalIgnoreCase))
                        return true;
                }
                else if (normalizedPath.EndsWith($"/{suffix}", StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(normalizedPath, suffix, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            // A plain pattern. INVARIANT: one starting '.' is a suffix (".g.cs"); any other names the whole path or its
            // end after a '/' ("app.js" excludes "src/app.js", never "src/MyApp.js"). VS Code and Rider Hands agree.
            if (p.StartsWith('.')
                    ? normalizedPath.EndsWith(p, StringComparison.OrdinalIgnoreCase)
                    : normalizedPath.EndsWith($"/{p}", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            // Wildcard match; a leading "**/" also matches no folder at all.
            if (p.Contains('*'))
            {
                bool anyFolder = p.StartsWith("**/", StringComparison.Ordinal);
                string regexPattern = (anyFolder ? "^(?:.*/)?" : "^") + Regex.Escape(anyFolder ? p[3..] : p)
                    .Replace(@"\*\*", ".*")
                    .Replace(@"\*", "[^/]*") + "$";
                try
                {
                    if (Regex.IsMatch(normalizedPath, regexPattern, RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(50)))
                        return true;
                }
                catch (RegexMatchTimeoutException)
                {
                    // Fall back safely if catastrophic backtracking pattern
                }
            }
        }

        return false;
    }
}
