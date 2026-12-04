using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using WonderBuild.Core.History;

namespace WonderBuild.Core.Plans;

/// <summary>
/// The prompt a plan task is sent with: its planned prompt, then the plan challenges the user chose to pass to the
/// tasks. The planned prompt stays as written; the challenges are added only when the task runs.
/// </summary>
public static class PlanTaskPrompt
{
    public static string Compose(string prompt, IReadOnlyList<PlanRootChallenge>? challenges)
    {
        ArgumentNullException.ThrowIfNull(prompt);

        var passed = (challenges ?? Array.Empty<PlanRootChallenge>())
            .Where(IsPassable)
            .ToList();
        if (passed.Count == 0) return prompt;

        var sb = new StringBuilder(prompt.TrimEnd());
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
