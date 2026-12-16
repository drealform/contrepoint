using System;
using System.Collections.Generic;
using System.Linq;
using WonderBuild.Core.History;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Llm.Schemas;
using WonderBuild.Core.Models;
using WonderBuild.Core.Orchestration.Schemas;

namespace WonderBuild.Core.Orchestration.Pipelines.Phases;

/// <summary>
/// Builds the <see cref="ToolAdjustment"/>s for the changes the pipeline makes to model output. Each change is classified
/// here, where it is made, as a change of meaning or only of form.
/// </summary>
public static class ModelOutputRecording
{
    public const string PlanStage = "Phase 1 plan";
    public const string CodeStage = "Phase 2 code";

    /// <summary>Phase 1 changes to the plan: changes dropped on generated files, and actions rewritten to a whole-file replace.</summary>
    public static IReadOnlyList<ToolAdjustment> PlanAdjustments(TaskOutlineSchema parsed, IReadOnlyList<TargetChangeItem> droppedGenerated)
    {
        ArgumentNullException.ThrowIfNull(parsed);
        ArgumentNullException.ThrowIfNull(droppedGenerated);

        var adjustments = new List<ToolAdjustment>();
        foreach (var (scope, target) in ScopedTargets(parsed))
        {
            if (droppedGenerated.Any(d => ReferenceEquals(d, target)))
            {
                adjustments.Add(new ToolAdjustment(PlanStage, ToolAdjustmentKind.Meaning,
                    $"Dropped: it changes generated code ('{target.TargetSymbol}' in '{target.FilePath}'), which the build regenerates; change its source instead.", target.Id, scope));
                continue;
            }

            var canonical = TaskOutlineNormalizer.CanonicalizeAction(target);
            if (canonical.Action != target.Action)
            {
                adjustments.Add(new ToolAdjustment(PlanStage, ToolAdjustmentKind.Meaning,
                    $"Planned as {target.Action} of '{target.TargetSymbol}', which names the file itself; turned into {canonical.Action}.",
                    target.Id, scope));
            }
        }

        return adjustments;
    }

    /// <summary>A JSON answer the tool had to repair before it parsed: a change of form only.</summary>
    public static ToolAdjustment? JsonRepair(string stage, string? rawContent, string? targetId = null)
    {
        if (string.IsNullOrWhiteSpace(rawContent)) return null;
        JsonStabilizer.Repair(rawContent, out var issues);
        return issues.Count == 0
            ? null
            : new ToolAdjustment(stage, ToolAdjustmentKind.Format, $"JSON repaired: {string.Join("; ", issues)}.", targetId);
    }

    /// <summary>Doubled quotes the tool healed in code or an anchor: a change of form only.</summary>
    public static ToolAdjustment? QuotesHealed(string stage, string? before, string after, string targetId) =>
        // Both sides trimmed: healed code keeps its first-line indent, which is not a change.
        before == null || string.Equals(before.Trim(), after.Trim(), StringComparison.Ordinal)
            ? null
            : new ToolAdjustment(stage, ToolAdjustmentKind.Format, "Doubled quotes in markup attributes healed.", targetId);

    /// <summary>A result the tool refused and had regenerated: the code shown is not the model's first answer.</summary>
    public static ToolAdjustment Regenerated(string targetId, string reason) =>
        new(CodeStage, ToolAdjustmentKind.Meaning, $"The first result was refused and regenerated: {reason.Trim()}", targetId);

    public static IReadOnlyList<ToolAdjustment> Present(params ToolAdjustment?[] adjustments) =>
        adjustments.Where(a => a != null).Select(a => a!).ToList();

    private static IEnumerable<(string Scope, TargetChangeItem Target)> ScopedTargets(TaskOutlineSchema outline)
    {
        foreach (var target in outline.TargetChanges ?? Array.Empty<TargetChangeItem>())
        {
            yield return (ScopedMutationId.DirectScope, target);
        }

        foreach (var alternative in outline.Alternatives ?? Array.Empty<AlternativeOption>())
        {
            foreach (var target in alternative.TargetChanges ?? Array.Empty<TargetChangeItem>())
            {
                yield return (alternative.Id, target);
            }
        }
    }
}
