using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using WonderBuild.Core.Ipc;

namespace WonderBuild.Architecture.Anchors;

/// <summary>
/// Builds ground-truth <see cref="ArchAnchor"/>s from the workspace outline and file text: signature hash, body hash,
/// line span and sync sha, so every anchor is stamped the same way.
/// </summary>
public static class ArchAnchorFactory
{
    /// <summary>
    /// An anchor for <paramref name="symbolPath"/> in <paramref name="outline"/> (empty path = the whole file).
    /// <paramref name="matched"/> is the resolved symbol or overload group (empty for a file anchor).
    /// </summary>
    public static ArchAnchor Create(
        string relPath,
        FileSymbolOutline outline,
        string symbolPath,
        IReadOnlyList<OutlineSymbol> matched,
        string? fileText,
        string? syncedCommitSha)
    {
        string sigHash = ArchSymbolUtilities.ComputeAnchorSignatureHash(outline, matched, fileText);
        string? bodyHash = matched.Count > 0 ? ArchSymbolUtilities.ComputeAnchorBodyHash(fileText, matched) : null;

        return new ArchAnchor(
            RelativeFilePath: relPath,
            SymbolPath: symbolPath,
            SymbolKind: matched.Count > 0 ? matched[0].Kind : "file",
            SignatureHash: sigHash,
            LastKnownStartLine: matched.Count > 0 ? matched.Min(s => s.StartLine) : 0,
            LastKnownEndLine: matched.Count > 0 ? matched.Max(s => s.EndLine) : 0,
            SyncedCommitSha: syncedCommitSha,
            BodyHash: bodyHash,
            // Without file text the signature hash is name-only: leave the anchor legacy (version 0) so the
            // staleness evaluator re-baselines it from text later instead of comparing and flagging Drifted.
            HashVersion: fileText != null ? ArchSymbolUtilities.CurrentHashVersion : 0);
    }

    /// <summary>
    /// Reads a workspace file through <paramref name="provider"/>, or from disk under <paramref name="workspaceRoot"/>
    /// (or any of <paramref name="workspaceRoots"/>) when no provider is given; null when it cannot be read.
    /// Results (including misses) are cached per path.
    /// </summary>
    public static string? ReadFileTextCached(
        string relPath,
        string? workspaceRoot,
        Dictionary<string, string?> cache,
        Func<string, string?>? provider,
        IReadOnlyList<string>? workspaceRoots = null)
    {
        if (cache.TryGetValue(relPath, out var cached)) return cached;

        string? text = null;
        if (provider != null)
        {
            text = provider(relPath);
        }
        else
        {
            string normalizedRel = relPath.Replace('/', Path.DirectorySeparatorChar);
            if (workspaceRoots is { Count: > 0 })
            {
                foreach (string root in workspaceRoots)
                {
                    if (string.IsNullOrWhiteSpace(root)) continue;
                    text = TryReadFile(Path.Combine(root, normalizedRel));
                    if (text != null) break;
                }
            }
            if (text == null && !string.IsNullOrWhiteSpace(workspaceRoot))
            {
                text = TryReadFile(Path.Combine(workspaceRoot, normalizedRel));
            }
        }

        cache[relPath] = text;
        return text;
    }

    private static string? TryReadFile(string fullPath)
    {
        try
        {
            return File.Exists(fullPath) ? File.ReadAllText(fullPath) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
