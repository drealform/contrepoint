using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using WonderBuild.Core.Ipc;

namespace WonderBuild.Core.Orchestration.Pipelines;

public sealed record MissingFileResolutionResult(
    IReadOnlyList<string> ResolvedPaths,
    IReadOnlyList<string> UnmatchedQueries)
{
    public bool AllResolved => UnmatchedQueries.Count == 0;
}

/// <summary>
/// Decoupled, multi-stage resolver for missing file queries.
/// Stage 1: Exact / suffix path match.
/// Stage 2: Unique filename in scope (with or without extension).
/// Stage 3: Declared symbol lookup in outline symbol map.
/// Stage 4: Proximity (fuzzy Levenshtein) search with similarity threshold (>= 0.80).
/// Fails fast if any requested file cannot be resolved.
/// </summary>
public static class MissingFileResolutionService
{
    public const double DefaultSimilarityThreshold = 0.76;

    public static MissingFileResolutionResult ResolveMatchingPaths(
        IReadOnlyList<string> fileQueries,
        WorkspaceSymbolMapPayload? symbolMap,
        double similarityThreshold = DefaultSimilarityThreshold,
        Action<string, string?>? onMatch = null)
    {
        if (fileQueries == null || fileQueries.Count == 0)
        {
            return new MissingFileResolutionResult(Array.Empty<string>(), Array.Empty<string>());
        }

        var resolved = new List<string>(fileQueries.Count);
        var unmatched = new List<string>();

        var outlines = symbolMap?.Outlines ?? Array.Empty<FileSymbolOutline>();
        var outlinePaths = outlines.Select(o => o.FilePath).ToList();
        var listedPaths = symbolMap?.ListedFiles ?? Array.Empty<string>();

        foreach (var req in fileQueries)
        {
            if (string.IsNullOrWhiteSpace(req)) continue;

            // Files left out of the outline (e.g. under the workspace exclusions, or documents, which are never
            // outlined) still exist and may be requested; only the outline is filtered, not what the model may read.
            // INVARIANT: a path that exists as asked is taken before the guessing stages (file name, symbol,
            // similarity), which would otherwise turn docs/prompt-catalog.md into IPromptCatalog.cs. Files the editor lists by
            // path alone (no outline) count as asked too, before the disk is tried.
            string? matchedPath = (outlines.Count > 0 ? TryResolveByPathSuffix(req, outlinePaths) : null)
                                  ?? (listedPaths.Count > 0 ? TryResolveByPathSuffix(req, listedPaths) : null)
                                  ?? TryResolveOnDisk(req, symbolMap)
                                  ?? (outlines.Count > 0 ? TryResolveSinglePath(req, outlines, similarityThreshold) : null);
            onMatch?.Invoke(req, matchedPath);
            if (!string.IsNullOrEmpty(matchedPath))
            {
                resolved.Add(matchedPath);
            }
            else
            {
                unmatched.Add(req);
            }
        }

        return new MissingFileResolutionResult(resolved, unmatched);
    }

    /// <summary>
    /// The outlined file whose path is <paramref name="query"/> or ends with it, or null.
    /// INVARIANT: the file name matches whole ("App.cs" never finds "WebApp.cs"); only the folder part may be a partial
    /// name ("Core/Types.cs" finds "WonderBuild.Core/Types.cs"). A match on whole folder names wins over a partial one;
    /// among equals the first outline wins.
    /// </summary>
    private static string? TryResolveByPathSuffix(string query, IReadOnlyList<string> filePaths)
    {
        string normQuery = query.Replace('\\', '/').Trim().TrimStart('/');
        int lastSlash = normQuery.LastIndexOf('/');
        int fileNameLength = normQuery.Length - lastSlash - 1;
        if (fileNameLength == 0) return null;

        string? partialFolderMatch = null;
        foreach (string filePath in filePaths)
        {
            string path = filePath.Replace('\\', '/');
            if (!path.EndsWith(normQuery, StringComparison.OrdinalIgnoreCase)) continue;

            int start = path.Length - normQuery.Length;
            if (start == 0 || path[start - 1] == '/') return filePath;
            if (lastSlash < 0) continue; // a bare file name must start a segment
            partialFolderMatch ??= filePath;
        }
        return partialFolderMatch;
    }

    /// <summary>A workspace-relative or absolute path that exists under a workspace root (never outside it).</summary>
    internal static string? TryResolveOnDisk(string query, WorkspaceSymbolMapPayload? symbolMap)
    {
        if (symbolMap == null) return null;

        string trimmed = query.Trim();
        // Linux paths are case-sensitive: "/home/me/WS" is another folder than the workspace "/home/me/ws".
        var pathComparison = OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        var roots = new[] { symbolMap.WorkspaceRoot }.Concat(symbolMap.WorkspaceRoots ?? Array.Empty<string>())
            .Where(r => !string.IsNullOrWhiteSpace(r))
            .Select(r => Path.GetFullPath(r!))
            .Distinct(OperatingSystem.IsLinux() ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase);
        foreach (var root in roots)
        {
            // INVARIANT: an absolute path is tried as it is first. On Linux and macOS "/home/me/ws/a.cs" is rooted only
            // by its leading "/", which the workspace-relative reading below strips ("/src/a.cs" means "src/a.cs").
            string[] candidates;
            try
            {
                candidates = Path.IsPathFullyQualified(trimmed)
                    ? new[] { Path.GetFullPath(trimmed), Path.GetFullPath(Path.Combine(root, trimmed.TrimStart('/', '\\'))) }
                    : new[] { Path.GetFullPath(Path.Combine(root, trimmed.TrimStart('/', '\\'))) };
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                // The query is a raw model string: one that is no valid path names no file.
                return null;
            }
            string rootPrefix = root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            string? found = candidates.FirstOrDefault(c => c.StartsWith(rootPrefix, pathComparison) && File.Exists(c));
            if (found != null) return found;
        }
        return null;
    }

    public static string? TryResolveSinglePath(
        string query,
        IReadOnlyList<FileSymbolOutline> outlines,
        double similarityThreshold = DefaultSimilarityThreshold)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(query);
        ArgumentNullException.ThrowIfNull(outlines);

        string normQuery = query.Replace('\\', '/').Trim().TrimStart('/');
        string queryFileName = Path.GetFileName(normQuery);
        string queryNameWithoutExt = Path.GetFileNameWithoutExtension(normQuery);

        // Stage 1: Exact / Suffix Path Match
        if (TryResolveByPathSuffix(normQuery, outlines.Select(o => o.FilePath).ToList()) is { } suffixMatch)
        {
            return suffixMatch;
        }

        // Stage 2: Unique Filename in Scope (with or without extension)
        if (!string.IsNullOrEmpty(queryFileName))
        {
            var exactFilenameMatches = outlines
                .Where(o => string.Equals(Path.GetFileName(o.FilePath), queryFileName, StringComparison.OrdinalIgnoreCase))
                .ToList();

            if (exactFilenameMatches.Count == 1)
            {
                return exactFilenameMatches[0].FilePath;
            }

            if (exactFilenameMatches.Count == 0 && !string.IsNullOrEmpty(queryNameWithoutExt))
            {
                var withoutExtMatches = outlines
                    .Where(o => string.Equals(Path.GetFileNameWithoutExtension(o.FilePath), queryNameWithoutExt, StringComparison.OrdinalIgnoreCase))
                    .ToList();

                if (withoutExtMatches.Count == 1)
                {
                    return withoutExtMatches[0].FilePath;
                }
                if (withoutExtMatches.Count > 1)
                {
                    return withoutExtMatches[0].FilePath;
                }
            }

            if (exactFilenameMatches.Count > 1)
            {
                return exactFilenameMatches[0].FilePath;
            }
        }

        // Stage 3: Declared Symbol Lookup (class, interface, struct, enum, record)
        string symbolToFind = !string.IsNullOrEmpty(queryNameWithoutExt) ? queryNameWithoutExt : normQuery;
        var symbolMatch = outlines.FirstOrDefault(o => DeclaresSymbol(o.Symbols, symbolToFind));
        if (symbolMatch != null)
        {
            return symbolMatch.FilePath;
        }

        // Stage 4: Proximity / Fuzzy Search (Levenshtein Distance)
        string targetQuery = !string.IsNullOrEmpty(queryFileName) ? queryFileName : normQuery;
        double bestScore = 0.0;
        FileSymbolOutline? bestCandidate = null;

        foreach (var o in outlines)
        {
            string candidateFileName = Path.GetFileName(o.FilePath);
            double score = ComputeSimilarity(targetQuery, candidateFileName);

            if (!targetQuery.Contains('.'))
            {
                double scoreNoExt = ComputeSimilarity(targetQuery, Path.GetFileNameWithoutExtension(o.FilePath));
                if (scoreNoExt > score) score = scoreNoExt;
            }

            if (score > bestScore)
            {
                bestScore = score;
                bestCandidate = o;
            }
        }

        if (bestCandidate != null && bestScore >= similarityThreshold)
        {
            return bestCandidate.FilePath;
        }

        return null;
    }

    public static bool DeclaresSymbol(IReadOnlyList<OutlineSymbol>? symbols, string symbolName)
    {
        if (symbols == null || symbols.Count == 0 || string.IsNullOrEmpty(symbolName))
            return false;

        foreach (var sym in symbols)
        {
            string kind = sym.Kind?.ToLowerInvariant() ?? string.Empty;
            if (kind is "class" or "interface" or "struct" or "enum" or "record")
            {
                if (string.Equals(sym.Name, symbolName, StringComparison.OrdinalIgnoreCase))
                    return true;
            }

            if (sym.Children is { Count: > 0 } && DeclaresSymbol(sym.Children, symbolName))
                return true;
        }

        return false;
    }

    public static double ComputeSimilarity(string source, string target)
    {
        if (string.Equals(source, target, StringComparison.OrdinalIgnoreCase)) return 1.0;
        if (string.IsNullOrEmpty(source) || string.IsNullOrEmpty(target)) return 0.0;

        int maxLen = Math.Max(source.Length, target.Length);
        int distance = ComputeLevenshteinDistance(source.ToLowerInvariant(), target.ToLowerInvariant());
        return 1.0 - ((double)distance / maxLen);
    }

    public static int ComputeLevenshteinDistance(string s, string t)
    {
        if (s == t) return 0;
        if (s.Length == 0) return t.Length;
        if (t.Length == 0) return s.Length;

        int n = s.Length;
        int m = t.Length;

        Span<int> prev = stackalloc int[m + 1];
        Span<int> curr = stackalloc int[m + 1];

        for (int j = 0; j <= m; j++) prev[j] = j;

        for (int i = 1; i <= n; i++)
        {
            curr[0] = i;
            char sChar = s[i - 1];

            for (int j = 1; j <= m; j++)
            {
                int cost = sChar == t[j - 1] ? 0 : 1;
                curr[j] = Math.Min(
                    Math.Min(curr[j - 1] + 1, prev[j] + 1),
                    prev[j - 1] + cost);
            }

            curr.CopyTo(prev);
        }

        return prev[m];
    }
}
