using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using WonderBuild.Core.History;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Prompts;
using WonderBuild.Core.Telemetry;

namespace WonderBuild.Presentation.Services;

/// <summary>
/// The commit message: a default drawn from the task runs since the last commit, or one the model suggests from those
/// runs and the diff (docs/workspace-commits.md).
/// </summary>
public sealed class CommitMessageDrafter
{
    /// <summary>The most diff text sent with a suggestion request.</summary>
    public const int MaxChangeChars = 24_000;

    private const int SubjectLimit = 72;

    private readonly IPromptCatalog _prompts;
    private readonly IJournalCompactionModel _model;

    public CommitMessageDrafter(IPromptCatalog prompts, IJournalCompactionModel model)
    {
        _prompts = prompts ?? throw new ArgumentNullException(nameof(prompts));
        _model = model ?? throw new ArgumentNullException(nameof(model));
    }

    /// <summary>
    /// One task: its title. Several: the latest as the subject and every title as a body line. None: empty, for the
    /// user to type.
    /// </summary>
    public static string BuildDefault(IReadOnlyList<TaskHeaderRecord> coveredTasks)
    {
        ArgumentNullException.ThrowIfNull(coveredTasks);
        var titles = coveredTasks
            .OrderBy(t => t.Sequence)
            .Select(t => OneLine(t.Title))
            .Where(t => t.Length > 0)
            .ToList();
        if (titles.Count == 0) return string.Empty;
        if (titles.Count == 1) return Shorten(titles[0], SubjectLimit);

        var message = new StringBuilder(Shorten(titles[^1], SubjectLimit)).AppendLine().AppendLine();
        foreach (var title in titles) message.Append("- ").AppendLine(title);
        return message.ToString().TrimEnd();
    }

    public async Task<string> SuggestAsync(
        ModelProviderConfig profile,
        string? reasoningEffort,
        IReadOnlyList<TaskHeaderRecord> coveredTasks,
        string describedChanges,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(coveredTasks);
        ArgumentNullException.ThrowIfNull(describedChanges);

        var input = new StringBuilder();
        input.AppendLine("Task runs since the last commit:");
        if (coveredTasks.Count == 0) input.AppendLine("(none: the changes were made by hand)");
        foreach (var task in coveredTasks.OrderBy(t => t.Sequence))
        {
            input.Append("- ").Append(OneLine(task.Title));
            if (task.MutationSummary.TotalMutations > 0)
            {
                input.Append($" ({task.MutationSummary.AppliedMutations} of {task.MutationSummary.TotalMutations} changes applied)");
            }

            input.AppendLine();
        }

        input.AppendLine().Append(describedChanges);

        var messages = new[]
        {
            new LlmChatMessage(LlmRole.System, _prompts.Get(PromptIds.AskCommitMessage)),
            new LlmChatMessage(LlmRole.User, input.ToString())
        };
        string answer = (await _model.CompleteAsync(profile, reasoningEffort, messages, LlmDispatchPhases.CommitMessage, ct)).Trim();
        answer = StripFence(answer);
        return answer.Length > 0 ? answer : throw new InvalidOperationException("The model returned an empty commit message.");
    }

    private static string StripFence(string text)
    {
        if (!text.StartsWith("```", StringComparison.Ordinal)) return text;
        var lines = text.Split('\n').ToList();
        lines.RemoveAt(0);
        if (lines.Count > 0 && lines[^1].TrimEnd().StartsWith("```", StringComparison.Ordinal)) lines.RemoveAt(lines.Count - 1);
        return string.Join('\n', lines).Trim();
    }

    private static string OneLine(string? text) =>
        string.Join(' ', (text ?? string.Empty).Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)).Trim();

    private static string Shorten(string text, int limit) => text.Length <= limit ? text : text[..(limit - 1)].TrimEnd() + "…";
}
