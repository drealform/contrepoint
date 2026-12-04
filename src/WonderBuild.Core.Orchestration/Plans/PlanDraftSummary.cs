using System.Linq;
using System.Text;
using WonderBuild.Core.Orchestration.Pipelines.Phases;

namespace WonderBuild.Core.Orchestration.Plans;

/// <summary>
/// The readable form of a planning answer. A Plan run's response is this text, not the raw JSON, so the staging card,
/// the history snapshot and the conversation journal (later prompts' context) all carry the plan in a few lines.
/// </summary>
public static class PlanDraftSummary
{
    public static string ToMarkdown(PlanDraftOutcome outcome)
    {
        if (!outcome.Succeeded) return $"**Plan rejected:** {outcome.Error}";

        var draft = outcome.Draft!;
        var tasks = draft.Tasks ?? [];
        var sb = new StringBuilder();
        sb.AppendLine(tasks.Count == 0 ? $"**Plan ({draft.ChallengeLevel}): no tasks, the goal is too big for one plan.**" : $"**Plan ({draft.ChallengeLevel}, {tasks.Count} task(s))**");
        sb.AppendLine();
        sb.AppendLine(draft.Approach.Trim());

        if (tasks.Count > 0)
        {
            sb.AppendLine();
            for (int i = 0; i < tasks.Count; i++)
            {
                var task = tasks[i];
                string needs = task.Needs is { Count: > 0 } ? $" (after {string.Join(", ", task.Needs)})" : string.Empty;
                sb.AppendLine($"{i + 1}. **{task.Title.Trim()}** [{task.Id}]{needs}: {task.Prompt.Trim()}");
            }
        }

        var challenges = draft.Challenges ?? [];
        if (challenges.Count > 0)
        {
            sb.AppendLine();
            foreach (var challenge in challenges.OrderBy(c => c.Category == Core.Orchestration.Schemas.PlanChallengeCategory.Alternative))
            {
                sb.AppendLine($"- {challenge.Category} ({challenge.Severity}): {challenge.Description.Trim()}");
            }
        }

        return sb.ToString().TrimEnd();
    }
}
