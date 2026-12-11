using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using WonderBuild.Core.History;

namespace WonderBuild.Core.Plans;

/// <summary>
/// The prompt a plan task is sent with: its planned prompt, the scope line when later tasks follow, then the plan
/// challenges the user chose to pass to the tasks. The planned prompt stays as written; the rest is added only when
/// the task runs.
/// </summary>
public static class PlanTaskPrompt
{
    /// <summary>
    /// INVARIANT: a task with later tasks is told to keep to its step. Without it a task did a later task's work too
    /// (2026-12-10, Meta on plan-chained-slug, twice: "Add TextSlug helper" also created the tests file of "Add TextSlug
    /// tests", whose own CreateFile then conflicted).
    /// </summary>
    public const string ScopeLine = "Do only this task's step; later tasks of the plan do the rest.";

    public static string Compose(string prompt, IReadOnlyList<PlanRootChallenge>? challenges, bool hasLaterTasks = false)
    {
        ArgumentNullException.ThrowIfNull(prompt);

        var passed = (challenges ?? Array.Empty<PlanRootChallenge>())
            .Where(IsPassable)
            .ToList();
        if (passed.Count == 0 && !hasLaterTasks) return prompt;

        var sb = new StringBuilder(prompt.TrimEnd());
        if (hasLaterTasks)
        {
            sb.AppendLine();
            sb.AppendLine();
            sb.Append(ScopeLine);
        }
        if (passed.Count == 0) return sb.ToString();

        sb.AppendLine();
        sb.AppendLine();
        sb.AppendLine("PLAN CHALLENGES: the whole plan must handle these; handle the ones that apply to this task's code:");
        foreach (var c in passed)
        {
            sb.AppendLine($"- [{c.Category}, {c.Severity}] {c.Description.Trim()}");
        }

        return sb.ToString().TrimEnd();
    }

    /// <summary>Passed and worth sending: an Alternative is a different plan, not something a task handles.</summary>
    public static bool IsPassable(PlanRootChallenge challenge) =>
        challenge.PassToTasks
        && !string.IsNullOrWhiteSpace(challenge.Description)
        && !string.Equals(challenge.Category, "Alternative", StringComparison.OrdinalIgnoreCase);
}
