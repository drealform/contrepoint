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
    /// <summary>
    /// Level 0 hints: cross-subsystem references an avoid rule names (<see cref="ArchForbiddenEdges"/>). Every other
    /// dependency is allowed. TestSuite subsystems take no part, as in the Level 0 builder. File ownership is built from <paramref name="outlineByRelPath"/>'s keys; prefer the overload taking the pass's
    /// <see cref="ArchSubsystemMembership"/>.
    /// </summary>
    public static IReadOnlyList<ArchDivergenceEdge> EvaluateLevel0Divergences(
        WorkspaceArchitectureRecord architecture,
        IReadOnlyDictionary<string, FileSymbolOutline> outlineByRelPath)
    {
        ArgumentNullException.ThrowIfNull(architecture);
        ArgumentNullException.ThrowIfNull(outlineByRelPath);
        return EvaluateLevel0Divergences(
            architecture,
            outlineByRelPath,
            ArchSubsystemMembership.Build(architecture.Subsystems, outlineByRelPath.Keys));
    }

    /// <summary>
    /// Level 0 hints over the shared <paramref name="membership"/>: cross-subsystem references an avoid rule names, even
    /// toward a Shared Foundation (only <see cref="ArchSubsystemMembership.IsLevel0TopologyParticipant"/> subsystems take
    /// part). Every other dependency is allowed, so nothing else is reported.
    /// </summary>
    public static IReadOnlyList<ArchDivergenceEdge> EvaluateLevel0Divergences(
        WorkspaceArchitectureRecord architecture,
        IReadOnlyDictionary<string, FileSymbolOutline> outlineByRelPath,
        ArchSubsystemMembership membership,
        ArchProjectVisibility? visibility = null)
    {
        ArgumentNullException.ThrowIfNull(architecture);
        ArgumentNullException.ThrowIfNull(outlineByRelPath);
        ArgumentNullException.ThrowIfNull(membership);

        var forbiddenKeys = ArchForbiddenEdges.KeysOf(architecture);
        if (forbiddenKeys.Count == 0) return Array.Empty<ArchDivergenceEdge>();

        var activeSubsystems = architecture.Subsystems
            .Where(ArchSubsystemMembership.IsLevel0TopologyParticipant)
            .GroupBy(s => s.Id, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First())
            .ToList();

        var subById = activeSubsystems.ToDictionary(s => s.Id, StringComparer.OrdinalIgnoreCase);
        var filesBySub = new Dictionary<string, List<(string RelPath, FileSymbolOutline Outline)>>(StringComparer.OrdinalIgnoreCase);
        var typeOwners = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);

        foreach (var sub in activeSubsystems)
        {
            var list = new List<(string, FileSymbolOutline)>();
            foreach (var relPath in membership.FilesOf(sub.Id))
            {
                if (!outlineByRelPath.TryGetValue(relPath, out var outline)) continue;
                list.Add((relPath, outline));

                foreach (var typeSym in ArchSymbolUtilities.EnumerateTopLevelTypes(outline.Symbols))
                {
                    string typeName = ArchSymbolUtilities.StripSignatureParameters(typeSym.Name);
                    if (typeName.Length < 2) continue;
                    if (!typeOwners.TryGetValue(typeName, out var owners))
                    {
                        owners = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        typeOwners[typeName] = owners;
                    }
                    owners.Add(sub.Id);
                }
            }
            filesBySub[sub.Id] = list;
        }

        var divergences = new List<ArchDivergenceEdge>();
        var emitted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var source in activeSubsystems)
        {
            foreach (var (relPath, outline) in filesBySub[source.Id])
            {
                var tokens = ArchSymbolUtilities.ExtractReferencedIdentifiers(outline);
                foreach (var token in tokens)
                {
                    if (!typeOwners.TryGetValue(token, out var owners) || owners.Count != 1) continue;
                    string targetId = owners.First();
                    if (string.Equals(source.Id, targetId, StringComparison.OrdinalIgnoreCase)) continue;
                    if (!subById.TryGetValue(targetId, out var target)) continue;
                    // As in the Level 0 builder: a name the source's project cannot reference is another type of that name.
                    if (visibility != null && !visibility.CanSee(source.RootPath, target.RootPath)) continue;

                    string edgeKey = $"{source.Id}->{targetId}";
                    if (!forbiddenKeys.Contains(edgeKey) || !emitted.Add(edgeKey)) continue;

                    divergences.Add(new ArchDivergenceEdge(
                        SourceNodeId: source.Id,
                        TargetNodeId: targetId,
                        Level: "L0",
                        Reason: $"Dependency to avoid: {source.Title} should not depend on {target.Title} ({relPath} references {token})",
                        CallerFile: relPath,
                        TargetSymbol: token,
                        IsForbidden: true));
                }
            }
        }

        return divergences;
    }

    /// <summary>
    /// Level 1 Reflexion Divergence: runs <c>L1-Exact</c> when call edges from Hands are provided, and falls back to /
    /// supplements with <c>L1-Lite</c> exclusive stateful-type reference checks.
    /// </summary>
    public static IReadOnlyList<ArchDivergenceEdge> EvaluateLevel1Divergences(
        ArchLevel1Graph level1,
        IReadOnlyDictionary<string, FileSymbolOutline> outlineByRelPath,
        IReadOnlyList<ArchSymbolCallEdge>? exactCallEdges = null)
    {
        ArgumentNullException.ThrowIfNull(level1);
        ArgumentNullException.ThrowIfNull(outlineByRelPath);

        var mappedEdges = new HashSet<string>(
            level1.Edges.Select(e => $"{e.SourceStepId}->{e.TargetStepId}"),
            StringComparer.OrdinalIgnoreCase);
        // A dependency the flow already explains is not a divergence: the steps are joined by a mapped edge in
        // either direction (a later step calling back into an earlier one), or the target is reachable from the
        // source along the flow (the code takes a shortcut the flow shows as a path).
        var explained = FlowExplains(level1);
        var allowedKeys = new HashSet<string>(
            level1.AllowedDivergenceKeys ?? Array.Empty<string>(),
            StringComparer.OrdinalIgnoreCase);

        var divergences = new List<ArchDivergenceEdge>();
        var emitted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // 1. L1-Exact (when Hands batched LSP/Roslyn call edges are supplied)
        if (exactCallEdges is { Count: > 0 })
        {
            foreach (var call in exactCallEdges)
            {
                string? sourceStepId = MatchStepForCallSite(level1.Steps, call.CallerFile, call.CallerSymbol);
                string? targetStepId = MatchStepForCallSite(level1.Steps, call.TargetFile, call.TargetSymbol);

                if (sourceStepId == null || targetStepId == null ||
                    string.Equals(sourceStepId, targetStepId, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                string edgeKey = $"{sourceStepId}->{targetStepId}";
                if (mappedEdges.Contains(edgeKey) || explained(sourceStepId, targetStepId) || allowedKeys.Contains(edgeKey) || !emitted.Add(edgeKey))
                {
                    continue;
                }

                divergences.Add(new ArchDivergenceEdge(
                    SourceNodeId: sourceStepId,
                    TargetNodeId: targetStepId,
                    Level: "L1-Exact",
                    Reason: $"Unmapped call: {call.CallerSymbol}:{call.Line} → {call.TargetSymbol}",
                    CallerFile: ArchSymbolUtilities.NormalizeRelativePath(call.CallerFile),
                    CallerSymbol: call.CallerSymbol,
                    TargetFile: ArchSymbolUtilities.NormalizeRelativePath(call.TargetFile),
                    TargetSymbol: call.TargetSymbol,
                    Line: call.Line));
            }
        }

        // 2. L1-Lite (<5 ms offline/cold-LSP fallback): exclusive stateful class / service interface check
        var exclusiveStatefulTypeOwner = BuildExclusiveStatefulTypeMap(level1, outlineByRelPath);

        foreach (var sourceStep in level1.Steps)
        {
            if (sourceStep.SafeAnchors.Count == 0) continue;

            foreach (var (relPath, refTokens) in AnchoredReferences(sourceStep, outlineByRelPath))
            {

                foreach (var token in refTokens)
                {
                    if (!exclusiveStatefulTypeOwner.TryGetValue(token, out var owner)) continue;
                    if (string.Equals(sourceStep.Id, owner.StepId, StringComparison.OrdinalIgnoreCase)) continue;

                    string edgeKey = $"{sourceStep.Id}->{owner.StepId}";
                    if (mappedEdges.Contains(edgeKey) || explained(sourceStep.Id, owner.StepId) || allowedKeys.Contains(edgeKey) || !emitted.Add(edgeKey))
                    {
                        continue;
                    }

                    divergences.Add(new ArchDivergenceEdge(
                        SourceNodeId: sourceStep.Id,
                        TargetNodeId: owner.StepId,
                        Level: "L1-Lite",
                        Reason: $"Unmapped stateful reference: {relPath} references {token} ({owner.StepTitle})",
                        CallerFile: relPath,
                        TargetFile: owner.FilePath,
                        TargetSymbol: token));
                }
            }
        }

        return divergences;
    }

    private static Dictionary<string, (string StepId, string StepTitle, string FilePath)> BuildExclusiveStatefulTypeMap(
        ArchLevel1Graph level1,
        IReadOnlyDictionary<string, FileSymbolOutline> outlineByRelPath)
    {
        var typeToSteps = new Dictionary<string, List<(string StepId, string StepTitle, string FilePath)>>(StringComparer.Ordinal);

        foreach (var step in level1.Steps)
        {

            foreach (var anchor in step.SafeAnchors)
            {
                string relPath = ArchSymbolUtilities.NormalizeRelativePath(anchor.RelativeFilePath);
                if (!outlineByRelPath.TryGetValue(relPath, out var outline)) continue;

                // A step owns the types it anchors (the type itself or one of its members); a whole-file anchor owns
                // every type in the file. Anchoring one method of a shared file does not claim the file's other types.
                string? anchoredType = AnchoredTypeName(anchor);
                foreach (var typeSym in ArchSymbolUtilities.EnumerateTopLevelTypes(outline.Symbols))
                {
                    if (!ArchSymbolUtilities.IsStatefulOrServiceType(typeSym)) continue;

                    string typeName = ArchSymbolUtilities.StripSignatureParameters(typeSym.Name);
                    if (typeName.Length < 2) continue;
                    if (anchoredType != null && !string.Equals(anchoredType, typeName, StringComparison.Ordinal)) continue;

                    if (!typeToSteps.TryGetValue(typeName, out var list))
                    {
                        list = new List<(string, string, string)>();
                        typeToSteps[typeName] = list;
                    }

                    if (!list.Any(e => string.Equals(e.StepId, step.Id, StringComparison.OrdinalIgnoreCase)))
                    {
                        list.Add((step.Id, step.Title, relPath));
                    }
                }
            }
        }

        var exclusive = new Dictionary<string, (string StepId, string StepTitle, string FilePath)>(StringComparer.Ordinal);
        foreach (var (typeName, owners) in typeToSteps)
        {
            if (owners.Count == 1)
            {
                exclusive[typeName] = owners[0];
            }
        }
        return exclusive;
    }

    /// <summary>
    /// The identifiers a step's anchored code refers to, per file: from the anchored symbols (and their members) only,
    /// or the whole file for a whole-file anchor. Unanchored code that merely shares the file does not count.
    /// </summary>
    internal static IEnumerable<(string RelPath, HashSet<string> Tokens)> AnchoredReferences(
        ArchStepNode step,
        IReadOnlyDictionary<string, FileSymbolOutline> outlineByRelPath)
    {
        foreach (var group in step.SafeAnchors.GroupBy(a => ArchSymbolUtilities.NormalizeRelativePath(a.RelativeFilePath), StringComparer.OrdinalIgnoreCase))
        {
            if (!outlineByRelPath.TryGetValue(group.Key, out var outline)) continue;
            if (group.Any(a => string.IsNullOrWhiteSpace(a.SymbolPath)))
            {
                yield return (group.Key, ArchSymbolUtilities.ExtractReferencedIdentifiers(outline));
                continue;
            }

            var symbols = group
                .SelectMany(a => ArchSymbolUtilities.ResolveAnchorSymbols(outline, a.SymbolPath))
                .Distinct()
                .ToList();
            if (symbols.Count == 0) continue;
            yield return (group.Key, ArchSymbolUtilities.ExtractReferencedIdentifiers(new FileSymbolOutline(outline.FilePath, symbols)));
        }
    }

    /// <summary>The top-level type an anchor points into ("RunManager" for "RunManager.Start()"); null for a file anchor.</summary>
    internal static string? AnchoredTypeName(ArchAnchor anchor)
    {
        if (string.IsNullOrWhiteSpace(anchor.SymbolPath)) return null;
        string first = anchor.SymbolPath.Split('.', 2)[0];
        return ArchSymbolUtilities.StripSignatureParameters(first).Trim();
    }

    /// <summary>
    /// True when the flow joins two steps: an edge either way, or a path from source to target. A step a room was expanded
    /// from stands for that room: it leads into each of the room's steps, and an edge of one of them joins it too (a step
    /// taken into the room keeps its code on the room's step while its edges leave from the step inside that maps it).
    /// </summary>
    private static Func<string, string, bool> FlowExplains(ArchLevel1Graph level1)
    {
        var next = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        var joined = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Next(string from, string to)
        {
            if (!next.TryGetValue(from, out var list)) next[from] = list = new List<string>();
            list.Add(to);
        }
        var hostOfFlow = level1.SafeFlows.Where(f => f.ParentStepId != null && !f.IsMain)
            .GroupBy(f => f.Id, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First().ParentStepId!, StringComparer.OrdinalIgnoreCase);
        var hostOfStep = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var step in level1.Steps)
        {
            if (step.FlowId == null || !hostOfFlow.TryGetValue(step.FlowId, out var host) ||
                string.Equals(host, step.Id, StringComparison.OrdinalIgnoreCase)) continue;
            hostOfStep.TryAdd(step.Id, host);
            Next(host, step.Id);
        }
        foreach (var e in level1.Edges)
        {
            Next(e.SourceStepId, e.TargetStepId);
            joined.Add($"{e.SourceStepId}->{e.TargetStepId}");
            joined.Add($"{e.TargetStepId}->{e.SourceStepId}");
            if (hostOfStep.TryGetValue(e.SourceStepId, out var sourceHost) && !string.Equals(sourceHost, e.TargetStepId, StringComparison.OrdinalIgnoreCase))
            {
                joined.Add($"{sourceHost}->{e.TargetStepId}");
                joined.Add($"{e.TargetStepId}->{sourceHost}");
            }
            if (hostOfStep.TryGetValue(e.TargetStepId, out var targetHost) && !string.Equals(targetHost, e.SourceStepId, StringComparison.OrdinalIgnoreCase))
            {
                joined.Add($"{e.SourceStepId}->{targetHost}");
                joined.Add($"{targetHost}->{e.SourceStepId}");
            }
        }

        var reachCache = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        HashSet<string> Reach(string from)
        {
            if (reachCache.TryGetValue(from, out var known)) return known;
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var stack = new Stack<string>();
            stack.Push(from);
            while (stack.Count > 0)
            {
                if (!next.TryGetValue(stack.Pop(), out var targets)) continue;
                foreach (var t in targets) if (seen.Add(t)) stack.Push(t);
            }
            return reachCache[from] = seen;
        }

        return (source, target) => joined.Contains($"{source}->{target}") || Reach(source).Contains(target);
    }

    internal static string? MatchStepForCallSite(IReadOnlyList<ArchStepNode> steps, string filePath, string symbolPath)
    {
        string normFile = ArchSymbolUtilities.NormalizeRelativePath(filePath);
        string normSym = ArchSymbolUtilities.StripSignatureParameters(symbolPath);

        // Prefer exact file + symbol anchor match (handles intra-class MethodA -> MethodB)
        foreach (var step in steps)
        {
            foreach (var anchor in step.SafeAnchors)
            {
                if (!string.Equals(ArchSymbolUtilities.NormalizeRelativePath(anchor.RelativeFilePath), normFile, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (string.IsNullOrWhiteSpace(anchor.SymbolPath)) continue;
                string anchorSym = ArchSymbolUtilities.StripSignatureParameters(anchor.SymbolPath);
                if (string.Equals(anchorSym, normSym, StringComparison.OrdinalIgnoreCase) ||
                    normSym.EndsWith("." + anchorSym, StringComparison.OrdinalIgnoreCase) ||
                    anchorSym.EndsWith("." + normSym, StringComparison.OrdinalIgnoreCase))
                {
                    return step.Id;
                }
            }
        }

        // Fall back to unique file-level anchor match
        string? fileMatchedStep = null;
        foreach (var step in steps)
        {
            if (step.SafeAnchors.Any(a => string.Equals(ArchSymbolUtilities.NormalizeRelativePath(a.RelativeFilePath), normFile, StringComparison.OrdinalIgnoreCase)))
            {
                if (fileMatchedStep != null && !string.Equals(fileMatchedStep, step.Id, StringComparison.OrdinalIgnoreCase))
                {
                    return null;
                }
                fileMatchedStep = step.Id;
            }
        }

        return fileMatchedStep;
    }

    /// <summary>
    /// The step a use of the type <paramref name="typeName"/> declared in <paramref name="filePath"/> lands on: as
    /// <see cref="MatchStepForCallSite"/> (the step anchoring the type itself, or the file's only step), else, when
    /// several steps share the file and anchor only members, the first step (in step order) anchoring a member of that
    /// type. Null when no step of the file anchors the type.
    /// </summary>
    internal static string? MatchStepForTypeUse(IReadOnlyList<ArchStepNode> steps, string filePath, string typeName)
    {
        if (MatchStepForCallSite(steps, filePath, typeName) is { } hit) return hit;

        string normFile = ArchSymbolUtilities.NormalizeRelativePath(filePath);
        string type = ArchSymbolUtilities.StripSignatureParameters(typeName);
        foreach (var step in steps)
        {
            if (step.SafeAnchors.Any(a =>
                    string.Equals(AnchoredTypeName(a), type, StringComparison.Ordinal) &&
                    string.Equals(ArchSymbolUtilities.NormalizeRelativePath(a.RelativeFilePath), normFile, StringComparison.OrdinalIgnoreCase)))
            {
                return step.Id;
            }
        }
        return null;
    }

    /// <summary>
    /// The outline of each relative path. A path listed under several roots of a multi-root workspace keeps the outline
    /// of the first root (in root order) listing it (the last outline listed within that root), the root <see cref="PassContext.Resolve"/> falls back to; a step's
    /// anchors read the outline of the exact root they resolve to (<see cref="PassContext.OutlineAt"/>).
    /// </summary>
    private static Dictionary<string, FileSymbolOutline> IndexOutlines(
        IReadOnlyList<FileSymbolOutline> outlines,
        IReadOnlyList<string> normalizedRoots)
    {
        var map = new Dictionary<string, FileSymbolOutline>(StringComparer.OrdinalIgnoreCase);
        var rootOfKept = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var outline in outlines)
        {
            string rel = ArchSymbolUtilities.NormalizeRelativePath(outline.FilePath, normalizedRoots);
            if (rel.Length == 0) continue;
            int root = normalizedRoots.Count > 1 ? RootIndexOf(outline.FilePath, normalizedRoots) : 0;
            if (root < 0) root = int.MaxValue;
            if (rootOfKept.TryGetValue(rel, out int kept) && kept < root) continue;
            map[rel] = outline;
            rootOfKept[rel] = root;
        }
        return map;
    }

    /// <summary>
    /// For a multi-root workspace: each relative path's outlines by the index of the root they came from (an outline
    /// whose path is under no root counts for none). A path listed under two roots collides.
    /// </summary>
    private static Dictionary<string, Dictionary<int, FileSymbolOutline>> IndexOutlineRoots(
        IReadOnlyList<FileSymbolOutline> outlines,
        IReadOnlyList<string> normalizedRoots)
    {
        var map = new Dictionary<string, Dictionary<int, FileSymbolOutline>>(StringComparer.OrdinalIgnoreCase);
        foreach (var outline in outlines)
        {
            int i = RootIndexOf(outline.FilePath, normalizedRoots);
            if (i < 0) continue;
            string rel = ArchSymbolUtilities.NormalizeRelativePath(outline.FilePath.Replace('\\', '/')[normalizedRoots[i].Length..]);
            if (rel.Length == 0) continue;
            if (!map.TryGetValue(rel, out var byRoot))
            {
                byRoot = new Dictionary<int, FileSymbolOutline>();
                map[rel] = byRoot;
            }
            byRoot[i] = outline;
        }
        return map;
    }

    /// <summary>The index of the first root <paramref name="filePath"/> lies under; -1 when it is under none.</summary>
    private static int RootIndexOf(string filePath, IReadOnlyList<string> normalizedRoots)
    {
        string posix = filePath.Replace('\\', '/');
        for (int i = 0; i < normalizedRoots.Count; i++)
        {
            if (posix.StartsWith(normalizedRoots[i], StringComparison.OrdinalIgnoreCase)) return i;
        }
        return -1;
    }

    private static ArchNodeStaleness MaxStaleness(ArchNodeStaleness a, ArchNodeStaleness b) =>
        SeverityRank(a) >= SeverityRank(b) ? a : b;

    private static int SeverityRank(ArchNodeStaleness s) => s switch
    {
        ArchNodeStaleness.Clean => 0,
        ArchNodeStaleness.Unanchored => 1,
        ArchNodeStaleness.Edited => 2,
        ArchNodeStaleness.Drifted => 3,
        ArchNodeStaleness.Broken => 4,
        _ => 0
    };
}
