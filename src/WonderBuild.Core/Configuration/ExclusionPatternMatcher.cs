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

            // Simple end-with match (e.g. app.js)
            if (normalizedPath.EndsWith($"/{p}", StringComparison.OrdinalIgnoreCase) ||
                normalizedPath.EndsWith(p, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            // Wildcard match
            if (p.Contains('*'))
            {
                string regexPattern = "^" + Regex.Escape(p)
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
