using System;
using System.Collections.Generic;
using System.Linq;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.History;
using WonderBuild.Core.Orchestration.Pipelines.Phases;
using WonderBuild.Core.Orchestration.Schemas;

namespace WonderBuild.Core.Orchestration.Plans;

/// <summary>
/// A re-plan in flight: the plan it revises, the ids the current tasks were given in the request (t1, t2, ... by
/// position) and which of them are pinned. The planning call's answer is applied against it.
/// </summary>
public sealed record PlanRevisionRun(
    Guid PreviousPlanId,
    string Goal,
    string? ProfileName,
    string? ReasoningLevel,
    PlanRevisionRequest Revision,
    IReadOnlyDictionary<string, Guid> TaskIdsBySentId,
    IReadOnlySet<Guid> PinnedTaskIds,

    // How the plan's task prompts were written (PlanRecord.TaskPromptStyle); null for a plan from before the choice
    // existed, which re-plans with the prompt bar's current choice.
    PlanTaskPromptStyle? TaskPromptStyle = null);

/// <summary>
/// Re-planning with notes (docs/plan-feature.md, decision 19 and "Keeping what the user wrote"). The model sees the
/// current plan and the notes; pinned tasks (the user's, and every task that already ran) are then restored in code,
/// not left to the model.
/// </summary>
public static class PlanRevision
{
    /// <summary>A task that ran (or is running) is part of history: a re-plan never changes it.</summary>
    public static bool IsAlwaysPinned(PlannedTask task) => task.Status != PlanTaskStatus.Pending;

    public static bool IsPinned(PlannedTask task) => task.IsPinned || IsAlwaysPinned(task);

    /// <summary>Builds the request: the plan as the planner's schema (ids by position), the pinned ids and the notes.</summary>
    public static PlanRevisionRun Prepare(PlanRecord plan, string? planNote, IReadOnlyDictionary<Guid, string> taskNotes, bool enableCraftMode = false)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(taskNotes);

        var ordered = plan.Tasks.OrderBy(t => t.Order).ToList();
        var sentIds = ordered.Select((t, i) => (Task: t, Id: $"t{i + 1}")).ToList();
        var idOf = sentIds.ToDictionary(x => x.Task.Id, x => x.Id);

        var current = new PlanDraftSchema(
            ParseLevel(plan.ChallengeLevel),
            plan.Approach ?? string.Empty,
            (plan.Challenges ?? Array.Empty<PlanRootChallenge>())
                .Where(c => Enum.TryParse<PlanChallengeCategory>(c.Category, true, out _))
                .Select(c => new PlanChallengeItem(
                    Enum.Parse<PlanChallengeCategory>(c.Category, true),
                    c.Description,
                    Enum.TryParse<Core.Llm.Schemas.ChallengeSeverity>(c.Severity, true, out var severity) ? severity : Core.Llm.Schemas.ChallengeSeverity.Major))
                .ToList(),
            sentIds.Select(x => new PlanDraftTask(
                x.Id,
                FormatRevisionTitle(x.Task, enableCraftMode),
                x.Task.Prompt,
                x.Task.ExpectedFiles,
                (x.Task.DependsOn ?? Array.Empty<Guid>()).Where(idOf.ContainsKey).Select(d => idOf[d]).ToList(),
                ParseLevel(x.Task.ChallengeLevel),
                x.Task.Check,
                StillListedNewFiles(x.Task))).ToList());

        var pinned = ordered.Where(IsPinned).Select(t => t.Id).ToHashSet();
        var notes = new List<string>();
        if (!string.IsNullOrWhiteSpace(planNote)) notes.Add($"plan: {planNote.Trim()}");
        foreach (var (taskId, note) in taskNotes)
        {
            if (!string.IsNullOrWhiteSpace(note) && idOf.TryGetValue(taskId, out var sentId)) notes.Add($"{sentId}: {note.Trim()}");
        }

        if (notes.Count == 0) throw new InvalidOperationException("A re-plan needs a note on the plan or on a task.");

        var revision = new PlanRevisionRequest(current, pinned.Select(id => idOf[id]).ToList(), notes);
        return new PlanRevisionRun(
            plan.Id, plan.Goal, plan.DefaultProfileName, plan.DefaultReasoningLevel, revision,
            sentIds.ToDictionary(x => x.Id, x => x.Task.Id, StringComparer.OrdinalIgnoreCase),
            pinned,
            PlanTaskPromptStyles.TryParse(plan.TaskPromptStyle));
    }

    /// <summary>
    /// Restores the pinned tasks of <paramref name="previous"/> onto the revised <paramref name="draft"/>: a pinned task
    /// that already ran comes first, as it was (order and needs); any other pinned task the model returned (same id) is
    /// replaced by the original, keeping its new position and needs, and one it dropped is put back at the end.
    /// Needs on tasks that no longer exist are removed, with a warning on the task.
    /// </summary>
    public static PlanRecord Apply(PlanRecord draft, PlanRecord previous, PlanRevisionRun run)
    {
        ArgumentNullException.ThrowIfNull(draft);
        ArgumentNullException.ThrowIfNull(previous);
        ArgumentNullException.ThrowIfNull(run);

        var previousTasks = previous.Tasks.Select(WithoutRevisionWarnings).ToList();
        var previousById = previousTasks.ToDictionary(t => t.Id);
        var tasks = new List<PlannedTask>();
        var restored = new HashSet<Guid>();

        // Tasks that already ran are history: they come first, in their order and with their needs, whatever the model
        // returned for them. Everything the model plans comes after them.
        var sentIdOf = run.TaskIdsBySentId.ToDictionary(x => x.Value, x => x.Key);
        foreach (var ran in previousTasks.Where(t => run.PinnedTaskIds.Contains(t.Id) && IsAlwaysPinned(t)).OrderBy(t => t.Order))
        {
            tasks.Add(ran with { Order = tasks.Count, DraftId = sentIdOf.TryGetValue(ran.Id, out var sentId) ? sentId : ran.DraftId });
            restored.Add(ran.Id);
        }

        // Where each need now points. A restored task keeps its original id, so needs on the model's copy of it (draft id)
        // are pointed back at the original; a kept unpinned task gets a new id (PlanDraftMapper), so a pinned task left
        // out, which comes back with its original needs, is pointed from the original id to the new one. INVARIANT: one
        // map holds both kinds of key, since Guids never collide.
        var finalIdOf = new Dictionary<Guid, Guid>();
        foreach (var task in draft.Tasks.OrderBy(t => t.Order))
        {
            Guid originalId = Guid.Empty;
            PlannedTask? original = null;
            bool matchedPrevious = task.DraftId != null
                && run.TaskIdsBySentId.TryGetValue(task.DraftId, out originalId)
                && previousById.TryGetValue(originalId, out original);

            if (!matchedPrevious || !run.PinnedTaskIds.Contains(originalId))
            {
                // Preserve any explicit Craft stub tick/untick the user made on an unpinned task kept by its id.
                bool useCraftStub = matchedPrevious && original!.UseCraftStub != original.IsCraftCandidate
                    ? original.UseCraftStub
                    : task.UseCraftStub;
                // The planner never sends a profile or reasoning level, so the ones the user set on that task stay.
                tasks.Add(task with
                {
                    Order = tasks.Count,
                    UseCraftStub = useCraftStub,
                    ProfileName = matchedPrevious ? original!.ProfileName : task.ProfileName,
                    ReasoningLevel = matchedPrevious ? original!.ReasoningLevel : task.ReasoningLevel
                });
                if (matchedPrevious) finalIdOf.TryAdd(originalId, task.Id);
            }
            else if (restored.Contains(originalId))
            {
                finalIdOf[task.Id] = originalId; // the model's copy of a task that ran: already placed
            }
            else
            {
                finalIdOf[task.Id] = original!.Id;
                tasks.Add(original with { DependsOn = task.DependsOn, Order = tasks.Count, DraftId = task.DraftId });
                restored.Add(originalId);
            }
        }

        // A pinned task the model left out comes back, in its previous order, after the tasks it needed when they are
        // still there.
        foreach (var original in run.PinnedTaskIds.Where(id => !restored.Contains(id)).Select(id => previousById[id]).OrderBy(t => t.Order))
        {
            tasks.Add(original with
            {
                Order = tasks.Count,
                Warnings = Append(original.Warnings, LeftOutWarning)
            });
        }

        // After the left-out tasks are back, so their original needs on kept unpinned tasks follow those tasks' new ids.
        for (int i = 0; i < tasks.Count; i++)
        {
            if (tasks[i].DependsOn is { Count: > 0 } needs)
            {
                tasks[i] = tasks[i] with { DependsOn = needs.Select(id => finalIdOf.TryGetValue(id, out var final) ? final : id).Distinct().ToList() };
            }
        }

        var present = tasks.Select(t => t.Id).ToHashSet();
        var earlier = new HashSet<Guid>();
        for (int i = 0; i < tasks.Count; i++)
        {
            var task = tasks[i];
            var needs = task.DependsOn ?? Array.Empty<Guid>();
            var kept = needs.Where(earlier.Contains).ToList();
            if (kept.Count != needs.Count)
            {
                string reason = needs.Any(n => !present.Contains(n)) ? "a task it depended on was removed" : "a task it depended on now runs after it";
                tasks[i] = task with { DependsOn = kept, Warnings = Append(task.Warnings, $"{NeedsChangedWarning}: {reason}.") };
            }

            earlier.Add(task.Id);
        }

        return draft with
        {
            Tasks = tasks,
            RevisedFromPlanId = previous.Id,
            Challenges = KeepPassedChallenges(draft.Challenges, previous.Challenges),
            GraphLayoutOrientation = previous.GraphLayoutOrientation,
            // A pinned task keeps its id (and its run), so its bookmark stays; any other task is gone or not run yet.
            BookmarkedChange = previous.BookmarkedChange is { } bookmark && present.Contains(bookmark.TaskId) ? bookmark : null
        };
    }

    /// <summary>A challenge the re-plan returns with the same wording stays passed to the tasks if it was.</summary>
    private static IReadOnlyList<PlanRootChallenge>? KeepPassedChallenges(
        IReadOnlyList<PlanRootChallenge>? revised, IReadOnlyList<PlanRootChallenge>? previous)
    {
        if (revised is not { Count: > 0 } || previous is not { Count: > 0 }) return revised;

        var passed = previous.Where(c => c.PassToTasks)
            .Select(c => c.Description.Trim())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (passed.Count == 0) return revised;

        return revised.Select(c => passed.Contains(c.Description.Trim()) ? c with { PassToTasks = true } : c).ToList();
    }

    /// <summary>The task's new files that are still among its expected files (the user may have removed some).</summary>
    public static IReadOnlyList<string>? StillListedNewFiles(PlannedTask task)
    {
        var expected = task.ExpectedFiles ?? Array.Empty<string>();
        var still = (task.NewFiles ?? Array.Empty<string>()).Where(n => expected.Contains(n, StringComparer.OrdinalIgnoreCase)).ToList();
        return still.Count > 0 ? still : null;
    }

    private const string LeftOutWarning = "The re-plan left this pinned task out; it was kept.";
    private const string NeedsChangedWarning = "Dependencies changed by the re-plan";

    /// <summary>A re-plan's warnings speak of that re-plan only: a task restored again drops those an earlier one gave it.</summary>
    private static PlannedTask WithoutRevisionWarnings(PlannedTask task)
    {
        if (task.Warnings is not { Count: > 0 } warnings || !warnings.Any(IsRevisionWarning)) return task;
        var kept = warnings.Where(w => !IsRevisionWarning(w)).ToList();
        return task with { Warnings = kept.Count > 0 ? kept : null };
    }

    private static bool IsRevisionWarning(string warning) =>
        warning == LeftOutWarning || warning.StartsWith(NeedsChangedWarning, StringComparison.Ordinal);

    private static IReadOnlyList<string> Append(IReadOnlyList<string>? warnings, string warning) =>
        (warnings ?? Array.Empty<string>()).Append(warning).ToList();

    private static string FormatRevisionTitle(PlannedTask task, bool enableCraftMode)
    {
        string title = task.Title ?? string.Empty;
        if (!enableCraftMode || !task.IsCraftCandidate || title.StartsWith("[Craft]", StringComparison.OrdinalIgnoreCase))
        {
            return title;
        }

        return string.IsNullOrWhiteSpace(title) ? "[Craft]" : $"[Craft] {title}";
    }

    private static PlanLevel ParseLevel(string? level) =>
        Enum.TryParse<PlanLevel>(level, ignoreCase: true, out var parsed) ? parsed : PlanLevel.Moderate;
}
