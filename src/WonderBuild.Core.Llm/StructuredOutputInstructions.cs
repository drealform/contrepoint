using System;
using System.Collections.Generic;

namespace WonderBuild.Core.Llm;

/// <summary>
/// Resolves how a structured response is requested (forced tool call vs. JSON schema response format)
/// and builds the matching output-format instruction appended to the system prompt.
/// </summary>
public static class StructuredOutputInstructions
{
    /// <summary>
    /// <paramref name="messages"/> as the transport sends them for <paramref name="output"/>: the tool instruction, or the
    /// JSON instruction (with the schema when the profile sends it in the prompt), joined to the last user message.
    /// Phase 2 resends Phase 1's request this way when it continues it (RunChat), so it must match the transport.
    /// </summary>
    public static IReadOnlyList<LlmChatMessage> AsSent(
        IReadOnlyList<LlmChatMessage> messages, ModelProviderConfig profile, StructuredOutputSpec? output, string? reasoningEffort)
    {
        ArgumentNullException.ThrowIfNull(messages);
        ArgumentNullException.ThrowIfNull(profile);
        if (output == null) return messages;
        if (UsesToolCall(profile, output, reasoningEffort)) return Apply(messages, BuildToolInstruction(output));
        return !profile.UseStrictJsonSchema || profile.SendJsonSchemaInPrompt
            ? Apply(messages, BuildJsonInstruction(output, profile.SendJsonSchemaInPrompt))
            : messages;
    }

    public static bool UsesToolCall(ModelProviderConfig profile, StructuredOutputSpec? output, string? reasoningEffort)
    {
        ArgumentNullException.ThrowIfNull(profile);

        return profile.UsesForcedToolChoice(reasoningEffort)
            && !string.IsNullOrWhiteSpace(output?.ToolName);
    }

    public static List<LlmChatMessage> Apply(IReadOnlyList<LlmChatMessage> messages, string instruction)
    {
        var result = new List<LlmChatMessage>(messages);
        int userIndex = result.FindLastIndex(m => m.Role == LlmRole.User);

        if (userIndex < 0)
        {
            result.Add(new LlmChatMessage(LlmRole.User, instruction));
            return result;
        }

        result[userIndex] = result[userIndex] with { Content = $"{result[userIndex].Content}\n\n{instruction}" };
        return result;
    }

    public static string BuildToolInstruction(StructuredOutputSpec output)
    {
        return RequirePrompts(output).ToolInstruction;
    }

    public static string BuildJsonInstruction(StructuredOutputSpec output, bool includeEscapingDirective)
    {
        var prompts = RequirePrompts(output);
        var schema = output.Schema.GetRawText();
        string instruction = prompts.JsonInstruction + "\n" + schema;
        if (includeEscapingDirective)
        {
            instruction += "\n\n" + prompts.JsonEscaping;
        }

        return instruction;
    }

    private static StructuredOutputPrompts RequirePrompts(StructuredOutputSpec output)
    {
        ArgumentNullException.ThrowIfNull(output);
        return output.Prompts
            ?? throw new InvalidOperationException($"Structured output '{output.ToolName}' carries no output instructions; create it with StructuredOutputSpec.FromCatalog.");
    }
}
