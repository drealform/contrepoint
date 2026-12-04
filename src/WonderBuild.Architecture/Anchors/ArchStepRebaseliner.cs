using System;
using System.Collections.Generic;
using System.Linq;
using WonderBuild.Contracts.Workspace;
using WonderBuild.Core.Ipc;

namespace WonderBuild.Architecture.Anchors;

/// <summary>
/// "Still correct" (0 tok): the user says an Edited step's description still holds, so its anchors' fingerprints
/// (signature hash, body hash, line span, sync sha) are taken again from the code as it is on disk now, as when the flow
/// was mapped (<see cref="ArchAnchorFactory.Create"/>). Nothing else of the step changes (title, summary, kind, note,
/// edges). An anchor whose file or symbol is gone, or whose file cannot be read, is left as it is.
/// </summary>
public static class ArchStepRebaseliner
{
    /// <summary>
    /// The record with <paramref name="stepIds"/> of <paramref name="subsystemId"/> re-baselined, and how many steps
    /// changed; the same record (and 0) when nothing could be re-baselined.
    /// </summary>
    public static (WorkspaceArchitectureRecord Record, int Steps) Rebaseline(
        WorkspaceArchitectureRecord arch,
        string subsystemId,
        IReadOnlyCollection<string> stepIds,
        WorkspaceSymbolMapPayload symbolMap,
        string? headSha,
        Func<string, string?>? fileTextProvider = null)
    {
        ArgumentNullException.ThrowIfNull(arch);
        ArgumentNullException.ThrowIfNull(symbolMap);
        var sub = arch.Subsystems.FirstOrDefault(s => string.Equals(s.Id, subsystemId, StringComparison.OrdinalIgnoreCase));
        if (sub?.Level1Graph is not { } l1 || stepIds.Count == 0) return (arch, 0);
        var wanted = new HashSet<string>(stepIds, StringComparer.OrdinalIgnoreCase);

        var roots = WorkspaceSymbolFormatter.NormalizeRoots(symbolMap.WorkspaceRoot, symbolMap.WorkspaceRoots);
        var outlineByRelPath = new Dictionary<string, FileSymbolOutline>(StringComparer.OrdinalIgnoreCase);
        foreach (var outline in symbolMap.Outlines)
        {
            string rel = ArchSymbolUtilities.NormalizeRelativePath(outline.FilePath, roots);
            if (rel.Length > 0) outlineByRelPath[rel] = outline;
        }
        var textCache = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);

        int changedSteps = 0;
        var steps = l1.Steps.Select(step =>
        {
            if (!wanted.Contains(step.Id) || step.SafeAnchors.Count == 0) return step;
            bool changed = false;
            var anchors = step.SafeAnchors.Select(anchor =>
            {
                // Like the staleness evaluator: a map without a root still reads the files from the record's root.
                var fresh = Fresh(anchor, outlineByRelPath, symbolMap.WorkspaceRoot ?? arch.WorkspaceRoot, roots, textCache, fileTextProvider, headSha);
                if (fresh == null || fresh == anchor) return anchor;
                changed = true;
                return fresh;
            }).ToList();
            if (!changed) return step;
            changedSteps++;
            return step with { Anchors = anchors };
        }).ToList();

        if (changedSteps == 0) return (arch, 0);
        var subs = arch.Subsystems
            .Select(s => ReferenceEquals(s, sub) ? s with { Level1Graph = l1 with { Steps = steps } } : s)
            .ToList();
        return (arch with { Subsystems = subs, UpdatedAtUtc = DateTime.UtcNow }, changedSteps);
    }

    private static ArchAnchor? Fresh(
        ArchAnchor anchor,
        Dictionary<string, FileSymbolOutline> outlineByRelPath,
        string? workspaceRoot,
        IReadOnlyList<string> roots,
        Dictionary<string, string?> textCache,
        Func<string, string?>? fileTextProvider,
        string? headSha)
    {
        string relPath = ArchSymbolUtilities.NormalizeRelativePath(anchor.RelativeFilePath);
        if (!outlineByRelPath.TryGetValue(relPath, out var outline)) return null;

        IReadOnlyList<OutlineSymbol> symbols = Array.Empty<OutlineSymbol>();
        if (!string.IsNullOrWhiteSpace(anchor.SymbolPath))
        {
            symbols = ArchSymbolUtilities.ResolveAnchorSymbols(outline, anchor.SymbolPath);
            if (symbols.Count == 0) return null;
        }

        // Only from the file text: without it the hashes would be name-only and read as Drifted later.
        string? text = ArchAnchorFactory.ReadFileTextCached(relPath, workspaceRoot, textCache, fileTextProvider, roots);
        if (text == null) return null;

        var made = ArchAnchorFactory.Create(relPath, outline, anchor.SymbolPath, symbols, text, headSha ?? anchor.SyncedCommitSha);
        return anchor with
        {
            SignatureHash = made.SignatureHash,
            BodyHash = made.BodyHash,
            LastKnownStartLine = made.LastKnownStartLine,
            LastKnownEndLine = made.LastKnownEndLine,
            SyncedCommitSha = made.SyncedCommitSha,
            HashVersion = made.HashVersion
        };
    }
}
