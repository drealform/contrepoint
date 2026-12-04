using System;
using System.Collections.Generic;
using System.Linq;
using WonderBuild.Core.Ipc;

using WonderBuild.Architecture.Anchors;
using WonderBuild.Architecture.Staleness;
namespace WonderBuild.Architecture.Level1;

/// <param name="File">Workspace-relative file of the other end.</param>
/// <param name="Symbol">The called / calling symbol, or the used type.</param>
/// <param name="StepId">The step of this flow that owns the other end; null when no step does.</param>
/// <param name="IsTypeUse">A type reference inside a list built from call data (code the call data cannot reach).</param>
public sealed record ArchStepConnection(string File, string Symbol, string? StepId, string? StepTitle, int Line = 0, bool IsTypeUse = false);

/// <param name="FromCalls">True when built from the editor's call data (L1-Exact); false for type references.</param>
public sealed record ArchStepConnectionList(
    bool FromCalls,
    IReadOnlyList<ArchStepConnection> Outgoing,
    IReadOnlyList<ArchStepConnection> Incoming)
{
    public static ArchStepConnectionList Empty { get; } = new(false, Array.Empty<ArchStepConnection>(), Array.Empty<ArchStepConnection>());
}

/// <summary>
/// What a step's code calls and what calls it (Level 2 in the inspector, 0 tok). With the editor's call data for the
/// flow (L1-Exact), the exact call sites; otherwise the types the step's anchored symbols use (signatures, fields)
/// and the steps whose anchored symbols use the step's own types. Each end is attributed to the step that anchors it.
/// </summary>
public static class ArchStepConnections
{
    public static ArchStepConnectionList For(
        ArchLevel1Graph level1,
        string stepId,
        IReadOnlyDictionary<string, FileSymbolOutline> outlineByRelPath,
        IReadOnlyDictionary<string, string> fileOfUniqueType,
        IReadOnlyList<ArchSymbolCallEdge>? exactCallEdges)
    {
        ArgumentNullException.ThrowIfNull(level1);
        var step = level1.Steps.FirstOrDefault(s => string.Equals(s.Id, stepId, StringComparison.OrdinalIgnoreCase));
        if (step == null || step.SafeAnchors.Count == 0) return ArchStepConnectionList.Empty;

        var titles = level1.Steps.ToDictionary(s => s.Id, s => s.Title, StringComparer.OrdinalIgnoreCase);
        string? Title(string? id) => id != null && titles.TryGetValue(id, out var t) ? t : null;

        // Type references: what the anchored code uses.
        var ownFiles = new HashSet<string>(step.SafeAnchors.Select(a => Norm(a.RelativeFilePath)), StringComparer.OrdinalIgnoreCase);
        var typeOwner = TypeOwners(level1);
        var uses = new List<ArchStepConnection>();
        foreach (var (_, tokens) in ArchStalenessEvaluator.AnchoredReferences(step, outlineByRelPath))
        {
            foreach (var token in tokens)
            {
                if (!fileOfUniqueType.TryGetValue(token, out var file) || ownFiles.Contains(file)) continue;
                typeOwner.TryGetValue(token, out var owner);
                if (string.Equals(owner, stepId, StringComparison.OrdinalIgnoreCase)) continue;
                uses.Add(new ArchStepConnection(file, token, owner, Title(owner)));
            }
        }

        if (exactCallEdges is { Count: > 0 })
        {
            var outgoing = new List<ArchStepConnection>();
            var incoming = new List<ArchStepConnection>();
            foreach (var call in exactCallEdges)
            {
                string? caller = ArchStalenessEvaluator.MatchStepForCallSite(level1.Steps, call.CallerFile, call.CallerSymbol);
                string? target = ArchStalenessEvaluator.MatchStepForCallSite(level1.Steps, call.TargetFile, call.TargetSymbol);
                bool fromStep = string.Equals(caller, stepId, StringComparison.OrdinalIgnoreCase);
                bool toStep = string.Equals(target, stepId, StringComparison.OrdinalIgnoreCase);
                if (fromStep && !toStep)
                {
                    outgoing.Add(new ArchStepConnection(Norm(call.TargetFile), call.TargetSymbol, target, Title(target), call.Line));
                }
                else if (toStep && !fromStep)
                {
                    incoming.Add(new ArchStepConnection(Norm(call.CallerFile), call.CallerSymbol, caller, Title(caller), call.Line));
                }
            }

            // The call data only holds calls into this flow's own anchors, so it never reaches code no step covers
            // (uncovered files, other projects): the type references still name those.
            outgoing.AddRange(uses
                .Where(u => u.StepId == null && !outgoing.Any(o => string.Equals(o.File, u.File, StringComparison.OrdinalIgnoreCase)))
                .Select(u => u with { IsTypeUse = true }));
            return new ArchStepConnectionList(true, Distinct(outgoing), Distinct(incoming));
        }

        // Who uses the types this step anchors.
        var ownTypes = new HashSet<string>(
            step.SafeAnchors.Select(ArchStalenessEvaluator.AnchoredTypeName).Where(t => !string.IsNullOrEmpty(t))!,
            StringComparer.Ordinal);
        var usedBy = new List<ArchStepConnection>();
        if (ownTypes.Count > 0)
        {
            foreach (var other in level1.Steps)
            {
                if (string.Equals(other.Id, stepId, StringComparison.OrdinalIgnoreCase)) continue;
                foreach (var (relPath, tokens) in ArchStalenessEvaluator.AnchoredReferences(other, outlineByRelPath))
                {
                    foreach (var type in ownTypes.Where(tokens.Contains))
                    {
                        usedBy.Add(new ArchStepConnection(relPath, type!, other.Id, other.Title));
                    }
                }
            }
        }

        return new ArchStepConnectionList(false, Distinct(uses), Distinct(usedBy));
    }

    /// <summary>Type name → its file, for type names declared in exactly one file of the symbol map.</summary>
    public static IReadOnlyDictionary<string, string> IndexUniqueTypes(IReadOnlyDictionary<string, FileSymbolOutline> outlineByRelPath)
    {
        var files = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var (relPath, outline) in outlineByRelPath)
        {
            foreach (var type in ArchSymbolUtilities.EnumerateTopLevelTypes(outline.Symbols))
            {
                string name = ArchSymbolUtilities.StripSignatureParameters(type.Name);
                if (name.Length < 2) continue;
                if (!files.TryGetValue(name, out var known))
                {
                    files[name] = relPath;
                }
                else if (known != null && !string.Equals(known, relPath, StringComparison.OrdinalIgnoreCase))
                {
                    files[name] = null;
                }
            }
        }
        return files.Where(kv => kv.Value != null).ToDictionary(kv => kv.Key, kv => kv.Value!, StringComparer.Ordinal);
    }

    /// <summary>Type name → the one step that anchors it (the type or a member); types two steps anchor are left out.</summary>
    private static Dictionary<string, string> TypeOwners(ArchLevel1Graph level1)
    {
        var owners = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var s in level1.Steps)
        {
            foreach (var type in s.SafeAnchors.Select(ArchStalenessEvaluator.AnchoredTypeName).Where(t => !string.IsNullOrEmpty(t)))
            {
                if (!owners.TryGetValue(type!, out var known))
                {
                    owners[type!] = s.Id;
                }
                else if (known != null && !string.Equals(known, s.Id, StringComparison.OrdinalIgnoreCase))
                {
                    owners[type!] = null;
                }
            }
        }
        return owners.Where(kv => kv.Value != null).ToDictionary(kv => kv.Key, kv => kv.Value!, StringComparer.Ordinal);
    }

    private static List<ArchStepConnection> Distinct(List<ArchStepConnection> list) =>
        list.GroupBy(c => (c.File.ToLowerInvariant(), ArchSymbolUtilities.StripSignatureParameters(c.Symbol)))
            .Select(g => g.First())
            .OrderBy(c => c.StepTitle == null)
            .ThenBy(c => c.StepTitle, StringComparer.OrdinalIgnoreCase)
            .ThenBy(c => c.Symbol, StringComparer.Ordinal)
            .ToList();

    private static string Norm(string path) => ArchSymbolUtilities.NormalizeRelativePath(path);
}
