using System;
using System.Collections.Generic;
using System.Text;
using WonderBuild.Core.Llm.Schemas;
using WonderBuild.Core.Models;
using WonderBuild.Core.Prompts;

namespace WonderBuild.Core.Orchestration.Pipelines.Phases.Synthesis;

public static class MutationSynthesisPromptFormatter
{
    /// <summary>A synthesis role line followed by the shared synthesis rules, then <paramref name="extraRulesId"/> when given.</summary>
    public static string BuildSynthesizerPrompt(IPromptCatalog prompts, string roleId, string? extraRulesId = null)
    {
        ArgumentNullException.ThrowIfNull(prompts);
        return TaskPromptSet.Append(prompts, $"{prompts.Get(roleId)}\n{prompts.Get(PromptIds.TaskSynthesisRules)}", extraRulesId);
    }

    /// <summary>The sentence added when a result was rejected by the synthesis guard and is regenerated.</summary>
    public static string RejectionNote(IPromptCatalog prompts, string reason)
    {
        ArgumentNullException.ThrowIfNull(prompts);
        return "\n\n" + prompts.Format(PromptIds.TaskSynthesisRejected, ("reason", reason));
    }

    public static string GetActionInstruction(IPromptCatalog prompts, TargetChangeItem target)
    {
        ArgumentNullException.ThrowIfNull(prompts);
        ArgumentNullException.ThrowIfNull(target);

        string displayPath = ToPosixPath(target.FilePath);

        return target.Action switch
        {
            MutationAction.InsertBefore => prompts.Get(PromptIds.TaskActionInsertBefore),
            MutationAction.ReplaceBlock => prompts.Get(PromptIds.TaskActionReplaceBlock),
            MutationAction.DeleteBlock => prompts.Get(PromptIds.TaskActionDeleteBlock),
            MutationAction.ReplaceSymbol => prompts.Format(PromptIds.TaskActionReplaceSymbol, ("symbol", target.TargetSymbol)),
            MutationAction.DeleteSymbol => prompts.Get(PromptIds.TaskActionDeleteSymbol),
            MutationAction.CreateFile => prompts.Format(PromptIds.TaskActionCreateFile, ("path", displayPath)),
            MutationAction.ReplaceFile => prompts.Format(PromptIds.TaskActionReplaceFile, ("path", displayPath)),
            MutationAction.DeleteFile => prompts.Get(PromptIds.TaskActionDeleteFile),
            MutationAction.Manual => prompts.Get(PromptIds.TaskActionManual),
            _ => throw new ArgumentOutOfRangeException(nameof(target), target.Action, "No action instruction for this mutation action.")
        };
    }

    /// <summary>
    /// Indexes the resolved plan targets by id so a target block can cite what its prerequisites provide.
    /// </summary>
    public static IReadOnlyDictionary<string, TargetChangeItem> BuildTargetLookup(TaskOutlineSchema outline)
    {
        ArgumentNullException.ThrowIfNull(outline);

        var lookup = new Dictionary<string, TargetChangeItem>(StringComparer.OrdinalIgnoreCase);
        foreach (var planTarget in DesignPhase.ResolveAllTargets(outline))
        {
            lookup[planTarget.Id] = planTarget;
        }

        return lookup;
    }

    public static string FormatTargetBlock(IPromptCatalog prompts, TargetChangeItem target, IReadOnlyDictionary<string, TargetChangeItem> planTargets)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(planTargets);

        var prereqs = target.DependsOn is { Count: > 0 } ? string.Join(", ", target.DependsOn) : "none";
        var instruction = GetActionInstruction(prompts, target);

        var sb = new StringBuilder();
        sb.AppendLine($"--- Target {target.Id} ---");
        sb.AppendLine($"path: {ToPosixPath(target.FilePath)}");
        sb.AppendLine($"symbol: {target.TargetSymbol}");
        sb.AppendLine($"action: {target.Action}");
        sb.AppendLine("anchor:");
        sb.AppendLine(target.SearchAnchor);
        sb.AppendLine($"needs: {prereqs}");
        AppendContract(sb, target, planTargets);
        sb.AppendLine($"desc: {target.Description}");
        sb.Append(instruction);

        return sb.ToString();
    }

    private static void AppendContract(StringBuilder sb, TargetChangeItem target, IReadOnlyDictionary<string, TargetChangeItem> planTargets)
    {
        if (HasNames(target.Provides))
        {
            sb.AppendLine($"provides (define exactly these names): {string.Join(", ", target.Provides!)}");
        }

        if (HasNames(target.Consumes))
        {
            sb.AppendLine($"consumes (existing names to use as named): {string.Join(", ", target.Consumes!)}");
        }

        if (target.DependsOn == null) return;

        foreach (var prerequisiteId in target.DependsOn)
        {
            if (planTargets.TryGetValue(prerequisiteId, out var prerequisite) && HasNames(prerequisite.Provides))
            {
                sb.AppendLine($"prerequisite {prerequisite.Id} provides: {string.Join(", ", prerequisite.Provides!)}");
            }
        }
    }

    private static bool HasNames(IReadOnlyList<string>? names) => names is { Count: > 0 };

    private static string ToPosixPath(string filePath)
    {
        return filePath.Replace('\\', '/');
    }
}
