using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WonderBuild.Contracts.Workspace;
using WonderBuild.Core.Ipc;
using WonderBuild.Core.Vcs;

using WonderBuild.Architecture.Anchors;
using WonderBuild.Architecture.Level0;
namespace WonderBuild.Architecture.Staleness;

public sealed partial class ArchStalenessEvaluator
{
    private async Task<(ArchStepStalenessResult Result, bool BaseUnreachable)> EvaluateStepAsync(
        ArchStepNode step,
        string? graphCommitSha,
        IReadOnlyDictionary<string, FileSymbolOutline> outlineByRelPath,
        PassContext pass,
        Func<string, string?>? fileTextProvider,
        CancellationToken ct)
    {
        var anchors = step.SafeAnchors;
        if (anchors.Count == 0)
        {
            return (new ArchStepStalenessResult(step.Id, ArchNodeStaleness.Unanchored, Array.Empty<ArchAnchorStalenessResult>()), false);
        }

        var anchorResults = new List<ArchAnchorStalenessResult>(anchors.Count);
        ArchNodeStaleness worst = ArchNodeStaleness.Clean;
        bool anyBaseUnreachable = false;

        foreach (var anchor in anchors)
        {
            string relPath = ArchSymbolUtilities.NormalizeRelativePath(anchor.RelativeFilePath);
            if (!outlineByRelPath.TryGetValue(relPath, out var anyOutline))
            {
                anchorResults.Add(new ArchAnchorStalenessResult(anchor, ArchNodeStaleness.Broken, $"Missing file '{relPath}'."));
                worst = MaxStaleness(worst, ArchNodeStaleness.Broken);
                continue;
            }

            // In a multi-root workspace the anchor's file belongs to the first root holding it; a path that exists in
            // several roots is ambiguous, so it is never marked Edited (the report lists it instead). Its symbols and
            // signatures are judged against the outline of that same root, the file its text is read from.
            var (rootIndex, collides) = pass.Resolve(relPath);
            string? anchorRoot = pass.RootAt(rootIndex);
            var outline = pass.OutlineAt(relPath, rootIndex, anyOutline, out bool outlineOfRoot)!;
            if (!outlineOfRoot)
            {
                // Only another root's outline lists the path: it does not describe the file read, so neither a missing
                // symbol nor a changed signature can be told apart from the other root's code. No verdict is guessed.
                anchorResults.Add(new ArchAnchorStalenessResult(anchor, ArchNodeStaleness.Clean,
                    $"'{relPath}' exists in several workspace roots; edits are not tracked."));
                continue;
            }

            IReadOnlyList<OutlineSymbol> symbols = Array.Empty<OutlineSymbol>();
            if (!string.IsNullOrWhiteSpace(anchor.SymbolPath))
            {
                symbols = ArchSymbolUtilities.ResolveAnchorSymbols(outline, anchor.SymbolPath);
                if (symbols.Count == 0)
                {
                    anchorResults.Add(new ArchAnchorStalenessResult(anchor, ArchNodeStaleness.Broken, $"Missing symbol '{anchor.SymbolPath}' in '{relPath}'."));
                    worst = MaxStaleness(worst, ArchNodeStaleness.Broken);
                    continue;
                }
            }

            // Signatures are read from the file text (host-independent), the same source the BodyHash uses.
            string? fileText = ArchAnchorFactory.ReadFileTextCached(relPath, anchorRoot, pass.FileTextCache, fileTextProvider);
            string currentHash = ArchSymbolUtilities.ComputeAnchorSignatureHash(outline, symbols, fileText);
            bool isGroup = symbols.Count > 1;
            int spanStart = symbols.Count > 0 ? symbols.Min(s => s.StartLine) : 0;
            int spanEnd = symbols.Count > 0 ? symbols.Max(s => s.EndLine) : 0;

            // An anchor hashed under older rules is re-baselined silently: its signature hash (and an overload group's
            // body hash, whose rules also changed) is recomputed and offered back, never compared. Only from file text:
            // without it the signature hash falls back to outline names, and stamping that with the current version
            // would read as Drifted on the next pass that can read the file. The anchor then stays legacy until then.
            bool legacy = anchor.HashVersion < ArchSymbolUtilities.CurrentHashVersion;
            ArchAnchor? rebaselined = null;
            if (legacy && fileText != null)
            {
                string? bodyHash = anchor.BodyHash;
                if (isGroup && !string.IsNullOrWhiteSpace(anchor.BodyHash))
                {
                    bodyHash = ArchSymbolUtilities.ComputeAnchorBodyHash(fileText, symbols);
                }

                // Never replace a body hash with null: such an anchor is left legacy rather than half re-baselined.
                if (bodyHash != null || string.IsNullOrWhiteSpace(anchor.BodyHash))
                {
                    rebaselined = anchor with
                    {
                        SignatureHash = currentHash,
                        BodyHash = bodyHash,
                        LastKnownStartLine = isGroup ? spanStart : anchor.LastKnownStartLine,
                        LastKnownEndLine = isGroup ? spanEnd : anchor.LastKnownEndLine,
                        HashVersion = ArchSymbolUtilities.CurrentHashVersion
                    };
                }
            }

            bool fileDirty = false;

            void Report(ArchNodeStaleness staleness, string? reason = null)
            {
                bool isUnsaved = false;
                bool isUncommitted = false;
                if (staleness == ArchNodeStaleness.Edited && collides)
                {
                    staleness = ArchNodeStaleness.Clean;
                    reason = $"'{relPath}' exists in several workspace roots; edits are not tracked.";
                }
                else if (staleness == ArchNodeStaleness.Clean && !collides && pass.UnsavedFiles.Contains(relPath))
                {
                    // Unsaved editor buffers are invisible to the disk-based hashes: a clean anchor is Edited, never worse.
                    staleness = ArchNodeStaleness.Edited;
                    reason = "Unsaved changes.";
                    isUnsaved = true;
                }
                else if (staleness == ArchNodeStaleness.Edited && !collides && pass.UnsavedFiles.Contains(relPath))
                {
                    // Edited since the sync (committed or not) and open with unsaved changes: the unsaved work is what shows.
                    reason = "Unsaved changes.";
                    isUnsaved = true;
                }
                else if (staleness == ArchNodeStaleness.Edited && fileDirty)
                {
                    isUncommitted = true;
                }
                else if (staleness == ArchNodeStaleness.Clean && reason == null && fileText == null)
                {
                    reason = "File text unavailable; signature not checked.";
                }

                anchorResults.Add(new ArchAnchorStalenessResult(anchor, staleness, reason, rebaselined, isUnsaved, isUncommitted));
                worst = MaxStaleness(worst, staleness);
            }

            // Without file text the current hash is name-only and not comparable with a text-based one: the signature
            // is not checked (never Drifted from this), and the body hash below cannot be computed either, so only the
            // Broken checks above and the git/span fallback apply.
            if (!legacy &&
                fileText != null &&
                !string.IsNullOrWhiteSpace(anchor.SignatureHash) &&
                !string.Equals(currentHash, anchor.SignatureHash, StringComparison.OrdinalIgnoreCase))
            {
                Report(ArchNodeStaleness.Drifted, $"Signature changed for '{anchor.SymbolPath}'.");
                continue;
            }

            string? baseSha = anchor.SyncedCommitSha ?? graphCommitSha;
            var gitDiff = await GetChangedFilesCachedAsync(anchorRoot, baseSha, pass.GitChangedCache, ct);
            // Baselines are stamped from the primary root's repository: only its history can be "rewritten".
            if (rootIndex == 0) anyBaseUnreachable |= gitDiff.BaseHistoryRewritten;
            bool gitModified = gitDiff.ChangedFiles.Contains(relPath);
            // No base: the working tree's dirty files (one git status per root and pass, cached).
            fileDirty = !collides && (await GetChangedFilesCachedAsync(anchorRoot, null, pass.GitChangedCache, ct)).ChangedFiles.Contains(relPath);

            // A legacy overload-group anchor's body hash and span were taken from one overload: not comparable.
            bool bodyComparable = !(legacy && isGroup);

            // Per-symbol BodyHash check: isolates body edits to the anchored symbol(s) and avoids line-shift false alarms.
            if (bodyComparable && !string.IsNullOrWhiteSpace(anchor.BodyHash) && symbols.Count > 0)
            {
                string? currentBodyHash = ArchSymbolUtilities.ComputeAnchorBodyHash(fileText, symbols);
                if (currentBodyHash != null)
                {
                    if (!string.Equals(currentBodyHash, anchor.BodyHash, StringComparison.OrdinalIgnoreCase))
                    {
                        Report(ArchNodeStaleness.Edited, "Symbol body modified since sync.");
                    }
                    else
                    {
                        Report(ArchNodeStaleness.Clean);
                    }
                    continue;
                }
            }

            // Fallback when BodyHash is absent: check git diff or symbol span LENGTH delta (never absolute StartLine).
            int oldSpanLen = anchor.LastKnownStartLine > 0 ? Math.Max(0, anchor.LastKnownEndLine - anchor.LastKnownStartLine) : -1;
            int newSpanLen = symbols.Count > 0 ? Math.Max(0, spanEnd - spanStart) : -1;
            bool spanLengthChanged = bodyComparable && oldSpanLen >= 0 && newSpanLen >= 0 && oldSpanLen != newSpanLen;

            if (gitModified || spanLengthChanged)
            {
                Report(ArchNodeStaleness.Edited, gitModified ? "File modified since sync." : "Symbol body length changed since sync.");
                continue;
            }

            Report(ArchNodeStaleness.Clean);
        }

        var editedAnchors = anchorResults.Where(a => a.Staleness == ArchNodeStaleness.Edited).ToList();
        // Work in progress on any of its anchors makes the step work in progress (unsaved first): an older committed edit
        // elsewhere in the step must not hide it, nor offer Still correct over it.
        bool stepUnsaved = worst == ArchNodeStaleness.Edited && editedAnchors.Any(a => a.IsUnsaved);
        bool stepUncommitted = worst == ArchNodeStaleness.Edited && !stepUnsaved && editedAnchors.Any(a => a.IsUncommitted);
        return (new ArchStepStalenessResult(step.Id, worst, anchorResults, stepUnsaved, stepUncommitted), anyBaseUnreachable);
    }

    private async Task<CachedGitDiff> GetChangedFilesCachedAsync(
        string? workspaceRoot,
        string? baseCommitSha,
        Dictionary<string, CachedGitDiff> cache,
        CancellationToken ct)
    {
        if (_git == null || string.IsNullOrWhiteSpace(workspaceRoot))
        {
            return new CachedGitDiff(new HashSet<string>(StringComparer.OrdinalIgnoreCase), false);
        }

        string cacheKey = $"{workspaceRoot}|{baseCommitSha ?? "<dirty>"}";
        if (cache.TryGetValue(cacheKey, out var cached))
        {
            return cached;
        }

        CachedGitDiff result;
        try
        {
            var detailed = await _git.GetChangedFilesDetailedAsync(workspaceRoot, baseCommitSha, ct);
            result = new CachedGitDiff(
                new HashSet<string>(detailed.Files.Select(f => ArchSymbolUtilities.NormalizeRelativePath(f)), StringComparer.OrdinalIgnoreCase),
                detailed.IsHistoryRewritten);
        }
        catch (GitCommandException)
        {
            result = new CachedGitDiff(new HashSet<string>(StringComparer.OrdinalIgnoreCase), false);
        }
        catch (DirectoryNotFoundException)
        {
            result = new CachedGitDiff(new HashSet<string>(StringComparer.OrdinalIgnoreCase), false);
        }

        cache[cacheKey] = result;
        return result;
    }

    /// <summary>Files the subsystem owns (per the shared membership) that its Level 1 graph has not mapped.</summary>
    private static IReadOnlyList<string> FindUnmappedSubsystemFiles(
        ArchSubsystemNode subsystem,
        ArchLevel1Graph level1,
        ArchSubsystemMembership membership)
    {
        if (level1.MappedFiles is not { Count: > 0 })
        {
            return Array.Empty<string>();
        }

        var mapped = new HashSet<string>(
            level1.MappedFiles.Select(f => ArchSymbolUtilities.NormalizeRelativePath(f)),
            StringComparer.OrdinalIgnoreCase);

        // FilesOf is already sorted.
        return membership.FilesOf(subsystem.Id)
            .Where(f => !mapped.Contains(f))
            .ToList();
    }

    /// <summary>
    /// The subsystem's owned files that no step anchors (sorted), and how many files it owns. Coverage only: a file
    /// the extraction saw and left out is uncovered but never stale (<see cref="FindUnmappedSubsystemFiles"/> is that).
    /// </summary>
    private static (IReadOnlyList<string> Uncovered, int Owned) FindUncoveredSubsystemFiles(
        ArchSubsystemNode subsystem,
        ArchLevel1Graph level1,
        ArchSubsystemMembership membership)
    {
        var anchored = new HashSet<string>(
            level1.Steps.SelectMany(s => s.SafeAnchors).Select(a => ArchSymbolUtilities.NormalizeRelativePath(a.RelativeFilePath)),
            StringComparer.OrdinalIgnoreCase);

        var owned = membership.FilesOf(subsystem.Id);
        return (owned.Where(f => !anchored.Contains(f)).ToList(), owned.Count);
    }
}
