using System;
using System.Collections.Generic;
using System.Linq;

using WonderBuild.Architecture.Staleness;
namespace WonderBuild.Architecture.Anchors;

/// <summary>
/// Folds the anchors an <see cref="ArchEvaluationReport"/> re-baselined (legacy <see cref="ArchAnchor.HashVersion"/>,
/// see <see cref="ArchAnchorStalenessResult.RebaselinedAnchor"/>) back into the record, so each legacy anchor is
/// recomputed once and then compared like any other.
/// </summary>
public static class ArchAnchorRebaseline
{
    /// <summary>
    /// Returns <paramref name="record"/> with every still-legacy anchor the report re-baselined replaced, or the same
    /// instance when there is nothing to replace. Anchors are matched by subsystem, step, file and symbol path, and only
    /// while they are still legacy, so a newer anchor written after the evaluation started is never overwritten.
    /// </summary>
    public static WorkspaceArchitectureRecord Apply(WorkspaceArchitectureRecord record, ArchEvaluationReport? report)
    {
        ArgumentNullException.ThrowIfNull(record);
        if (report == null || report.SubsystemResults.Count == 0) return record;

        bool changed = false;
        var subsystems = new List<ArchSubsystemNode>(record.Subsystems.Count);
        foreach (var sub in record.Subsystems)
        {
            if (sub.Level1Graph == null || !report.SubsystemResults.TryGetValue(sub.Id, out var subResult))
            {
                subsystems.Add(sub);
                continue;
            }

            bool subChanged = false;
            var steps = new List<ArchStepNode>(sub.Level1Graph.Steps.Count);
            foreach (var step in sub.Level1Graph.Steps)
            {
                if (!subResult.StepResults.TryGetValue(step.Id, out var stepResult) ||
                    !stepResult.Anchors.Any(a => a.RebaselinedAnchor != null))
                {
                    steps.Add(step);
                    continue;
                }

                var replacements = stepResult.Anchors
                    .Where(a => a.RebaselinedAnchor != null)
                    .GroupBy(a => Key(a.Anchor), StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(g => g.Key, g => g.First().RebaselinedAnchor!, StringComparer.OrdinalIgnoreCase);

                bool stepChanged = false;
                var anchors = step.SafeAnchors.Select(anchor =>
                {
                    if (anchor.HashVersion >= ArchSymbolUtilities.CurrentHashVersion ||
                        !replacements.TryGetValue(Key(anchor), out var rebased))
                    {
                        return anchor;
                    }
                    stepChanged = true;
                    return rebased;
                }).ToList();

                if (stepChanged)
                {
                    subChanged = true;
                    steps.Add(step with { Anchors = anchors });
                }
                else
                {
                    steps.Add(step);
                }
            }

            if (subChanged)
            {
                changed = true;
                subsystems.Add(sub with { Level1Graph = sub.Level1Graph with { Steps = steps } });
            }
            else
            {
                subsystems.Add(sub);
            }
        }

        return changed ? record with { Subsystems = subsystems } : record;
    }

    private static string Key(ArchAnchor anchor) =>
        $"{ArchSymbolUtilities.NormalizeRelativePath(anchor.RelativeFilePath)}::{anchor.SymbolPath}";
}
