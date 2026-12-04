using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Prompts;

namespace WonderBuild.Presentation.Services;

/// <summary>
/// The messages of a Quick Ask: a short instruction, the chosen context with the thread's first question, then the
/// thread as user and assistant turns, and the new question last. Free text: no schema.
/// </summary>
public static class QuickAskPrompt
{
    public static IReadOnlyList<LlmChatMessage> Compose(
        IPromptCatalog prompts, IReadOnlyList<QuickAskBlock> blocks, IReadOnlyList<QuickAskExchange> earlier, string question)
    {
        ArgumentNullException.ThrowIfNull(prompts);
        ArgumentNullException.ThrowIfNull(blocks);
        ArgumentNullException.ThrowIfNull(earlier);
        ArgumentException.ThrowIfNullOrWhiteSpace(question);

        var questions = earlier.Select(e => e.Question).Append(question).ToList();
        var messages = new List<LlmChatMessage> { new(LlmRole.System, prompts.Get(PromptIds.AskQuickInstruction)) };
        messages.Add(new LlmChatMessage(LlmRole.User, WithContext(blocks, questions[0].Trim())));
        for (int i = 0; i < earlier.Count; i++)
        {
            messages.Add(new LlmChatMessage(LlmRole.Assistant, earlier[i].Answer));
            messages.Add(new LlmChatMessage(LlmRole.User, questions[i + 1].Trim()));
        }

        return messages;
    }

    private static string WithContext(IReadOnlyList<QuickAskBlock> blocks, string question)
    {
        var sent = blocks.Where(b => !string.IsNullOrWhiteSpace(b.Text)).ToList();
        if (sent.Count == 0) return question;

        var sb = new StringBuilder();
        foreach (var block in sent)
        {
            sb.AppendLine($"=== {block.Title.ToUpperInvariant()} ===");
            sb.AppendLine(block.Text);
            sb.AppendLine();
        }

        sb.AppendLine("=== QUESTION ===");
        sb.Append(question);
        return sb.ToString();
    }
}
