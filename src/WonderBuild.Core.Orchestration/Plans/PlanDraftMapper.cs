using System;
using System.Collections.Generic;
using System.Linq;
using WonderBuild.Core.History;
using WonderBuild.Core.Orchestration.Pipelines.Phases;
using WonderBuild.Core.Orchestration.Schemas;

namespace WonderBuild.Core.Orchestration.Plans;

/// <summary>Turns an accepted planning answer into a draft <see cref="PlanRecord"/> (docs/plan-feature.md).</summary>
public static class PlanDraftMapper
{
    /// <summary>
    /// The plan id is the one chosen when the planning call started, so the call's history record already names it.
    /// The planner's ids (t1, t2, ...) become Guids; <c>needs</c> keeps pointing at the same tasks.
    /// </summary>
    public static PlanRecord ToDraft(PlanDraftReceived received, Guid sessionId, DateTime nowUtc, Guid? revisedFromPlanId = null)
    {
        ArgumentNullException.ThrowIfNull(received);
        var draft = received.Outcome.Draft
            ?? throw new InvalidOperationException($"The planning answer was rejected: {received.Outcome.Error}");

        var tasks = draft.Tasks ?? Array.Empty<PlanDraftTask>();
        var ids = new Dictionary<string, Guid>(StringComparer.OrdinalIgnoreCase);
        foreach (var task in tasks) ids[task.Id.Trim()] = Guid.NewGuid();

        var planned = tasks.Select((task, index) =>
        {
            var (cleanTitle, isCraft) = ParseCraftTag(task.Title);
            return new PlannedTask(
                Id: ids[task.Id.Trim()],
                Order: index,
                Prompt: task.Prompt.Trim(),
                ProfileName: null,
                ReasoningLevel: null,
                DependsOn: (task.Needs ?? Array.Empty<string>()).Select(need => ids[need.Trim()]).Distinct().ToList(),
                CanRunInParallel: false, // not asked of the model until parallel runs exist (plan-feature.md, decision 49)
                ExpectedFiles: PlanDraftValidator.FilesOf(task)
                    .Select(PlanDraftValidator.NormalizePath)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList(),
                ActualFiles: null,
                Status: PlanTaskStatus.Pending,
                TaskRecordId: null,
                Title: cleanTitle,
                ChallengeLevel: task.ChallengeLevel.ToString(),
                Warnings: WarningsFor(received.Outcome.Issues, task.Id),
                DraftId: task.Id.Trim(),
                NewFiles: PlanDraftValidator.NewFilesOf(task) is { Count: > 0 } created ? created : null,
                IsCraftCandidate: isCraft,
                UseCraftStub: isCraft,
                Check: string.IsNullOrWhiteSpace(task.Check) ? null : task.Check.Trim());
        }).ToList();

        return new PlanRecord(
            Id: received.PlanId,
            SessionId: sessionId,
            Goal: received.Goal,
            CreatedAtUtc: nowUtc,
            UpdatedAtUtc: nowUtc,
            DefaultProfileName: received.ProfileName,
            DefaultReasoningLevel: received.ReasoningLevel,
            LargeOutlineConfirmed: received.LargeOutlineConfirmed,
            Tasks: planned,
            ChallengeLevel: draft.ChallengeLevel.ToString(),
            Approach: draft.Approach.Trim(),
            Challenges: (draft.Challenges ?? Array.Empty<PlanChallengeItem>())
                .Select(c => new PlanRootChallenge(c.Category.ToString(), c.Description, c.Severity.ToString()))
                .ToList(),
            State: PlanState.Draft,
            RevisedFromPlanId: revisedFromPlanId,
            PlanningTaskId: received.PlanningTaskId,
            TaskPromptStyle: received.TaskPromptStyle.ToString());
    }

    private const string CraftTag = "[Craft]";

    private static readonly char[] CraftSeparators = { ':', '-', '–', '—' };

    /// <summary>
    /// Extracts a leading or trailing <c>[Craft]</c> tag (case-insensitive) emitted by Plan mode's Craft Radar,
    /// returning the cleaned title for display/editing and whether the task was flagged.
    /// </summary>
    public static (string Title, bool IsCraftCandidate) ParseCraftTag(string? rawTitle)
    {
        string trimmed = (rawTitle ?? string.Empty).Trim();
        if (trimmed.Length < CraftTag.Length) return (trimmed, false);

        if (trimmed.StartsWith(CraftTag, StringComparison.OrdinalIgnoreCase))
        {
            string rest = trimmed[CraftTag.Length..].TrimStart().TrimStart(CraftSeparators).TrimStart();
            return (rest.Length > 0 ? rest : trimmed, true);
        }

        if (trimmed.EndsWith(CraftTag, StringComparison.OrdinalIgnoreCase))
        {
            string rest = trimmed[..^CraftTag.Length].TrimEnd().TrimEnd(CraftSeparators).TrimEnd();
            return (rest.Length > 0 ? rest : trimmed, true);
        }

        return (trimmed, false);
    }

    private static IReadOnlyList<string>? WarningsFor(IReadOnlyList<PlanDraftIssue> issues, string taskId)
    {
        var warnings = issues
            .Where(i => !i.IsError && string.Equals(i.TaskId, taskId.Trim(), StringComparison.OrdinalIgnoreCase))
            .Select(i => i.Message)
            .ToList();
        return warnings.Count > 0 ? warnings : null;
    }
}
