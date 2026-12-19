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

    public static string Compose(string prompt, IReadOnlyList<PlanRootChallenge>? challenges, bool hasLaterTasks = false, string? goal = null)
    {
        ArgumentNullException.ThrowIfNull(prompt);

        var passed = (challenges ?? Array.Empty<PlanRootChallenge>())
            .Where(IsPassable)
            .ToList();
        bool hasGoal = !string.IsNullOrWhiteSpace(goal);
        if (passed.Count == 0 && !hasLaterTasks && !hasGoal) return prompt;

        var sb = new StringBuilder(prompt.TrimEnd());
        if (hasLaterTasks)
        {
            sb.AppendLine();
            sb.AppendLine();
            sb.Append(ScopeLine);
        }
        if (hasGoal)
        {
            sb.AppendLine();
            sb.AppendLine();
            sb.Append(GoalSection(goal!));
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

    /// <summary>How the goal section begins. The planner's rule 5 relies on it: task prompts carry the design, not the
    /// goal's requirements, because every task receives the goal itself.</summary>
    public const string GoalStart = "PLAN GOAL: the user's request this plan was made from, word for word.";

    /// <summary>
    /// The user's goal, fenced (a goal may hold code or its own fences). INVARIANT: every task run receives it, so the
    /// planner writes each task as design and never has to copy the user's exact requirements into it.
    /// </summary>
    private static string GoalSection(string goal)
    {
        string text = goal.Trim();
        string fence = PredecessorDeltaPrompt.FenceFor(text);
        return $"{GoalStart} Take this step's exact requirements (names, formats, cases, values) from it; build only "
               + $"what this task's step asks for.\n{fence}\n{text}\n{fence}";
    }

    /// <summary>
    /// <paramref name="prompt"/> without its goal section, for the journal: the goal is the plan's, not this turn's, and
    /// repeating it in every task's entry would only cost tokens. A prompt without the section is returned as it is.
    /// </summary>
    public static string WithoutGoal(string prompt)
    {
        ArgumentNullException.ThrowIfNull(prompt);
        // Only the goal section is cut; the sections after it and every line ending stay as they are.
        return GoalSectionPattern.Replace(prompt, string.Empty, 1);
    }

    private static readonly System.Text.RegularExpressions.Regex GoalSectionPattern = new(
        @"(?:\r?\n){2}" + System.Text.RegularExpressions.Regex.Escape(GoalStart) + @"[^\n]*\n(?<fence>`{3,}|~{3,})\r?\n.*?\r?\n\k<fence>(?=\r?\n|$)",
        System.Text.RegularExpressions.RegexOptions.Singleline | System.Text.RegularExpressions.RegexOptions.Compiled);

    /// <summary>Passed and worth sending: an Alternative is a different plan, not something a task handles.</summary>
    public static bool IsPassable(PlanRootChallenge challenge) =>
        challenge.PassToTasks
        && !string.IsNullOrWhiteSpace(challenge.Description)
        && !string.Equals(challenge.Category, "Alternative", StringComparison.OrdinalIgnoreCase);
}
