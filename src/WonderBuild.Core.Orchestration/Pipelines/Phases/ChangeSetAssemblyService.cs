using System;
using System.Collections.Generic;
using System.Linq;
using WonderBuild.Core.Llm.Schemas;

namespace WonderBuild.Core.Orchestration.Pipelines.Phases;

public sealed class ChangeSetAssemblyService
{
    /// <summary>
    /// Returns targets with the synthesizer-corrected anchors applied; targets without an override are returned as-is.
    /// </summary>
    public static IReadOnlyList<TargetChangeItem> ApplyAnchorOverrides(
        IReadOnlyList<TargetChangeItem> targets,
        IReadOnlyDictionary<string, string> anchorsByTargetId)
    {
        ArgumentNullException.ThrowIfNull(targets);
        ArgumentNullException.ThrowIfNull(anchorsByTargetId);

        if (anchorsByTargetId.Count == 0) return targets;

        return targets
            .Select(t => anchorsByTargetId.TryGetValue(t.Id, out var anchor) ? t with { SearchAnchor = anchor } : t)
            .ToList();
    }

    public SovereignFlowResponse AssembleChangeSet(
        TaskOutlineSchema outline,
        IReadOnlyList<TargetChangeItem> allTargets,
        IReadOnlyDictionary<string, string> snippetLookup,
        IReadOnlyDictionary<string, string>? warningsByTargetId = null)
    {
        ArgumentNullException.ThrowIfNull(outline);
        ArgumentNullException.ThrowIfNull(allTargets);
        ArgumentNullException.ThrowIfNull(snippetLookup);

        var orderedTargets = MutationDagOrderResolver.ResolveExecutionOrder(allTargets);

        var fileAppearanceOrder = new List<string>();
        foreach (var t in orderedTargets)
        {
            if (!fileAppearanceOrder.Contains(t.FilePath, StringComparer.OrdinalIgnoreCase))
            {
                fileAppearanceOrder.Add(t.FilePath);
            }
        }

        var filesGrouped = fileAppearanceOrder.Select(filePath =>
        {
            var mutationsForFile = orderedTargets
                .Where(t => string.Equals(t.FilePath, filePath, StringComparison.OrdinalIgnoreCase))
                .Select(t =>
                {
                    var mutation = ChangeSetAssemblyMapper.ToCodeMutation(
                        t,
                        t.Action.NeedsNoCode()
                            ? string.Empty
                            : (snippetLookup.TryGetValue(t.Id, out var snip) ? snip : string.Empty));
                    return warningsByTargetId != null && warningsByTargetId.TryGetValue(t.Id, out var warning)
                        ? mutation with { Warning = warning }
                        : mutation;
                })
                .OrderBy(m => m.ExecutionOrder)
                .ToList();

            return new FileToCurate(
                FilePath: filePath,
                Mutations: mutationsForFile
            );
        }).ToList();

        return new SovereignFlowResponse(
            ChallengeLevel: outline.ChallengeLevel,
            Challenges: outline.Challenges ?? Array.Empty<ChallengeItem>(),
            ArchitecturalNotes: outline.ArchitecturalNotes,
            FilesToCurate: filesGrouped
        );
    }
}