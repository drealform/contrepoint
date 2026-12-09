using System;
using System.Collections.Generic;
using System.Text.Json;
using WonderBuild.Core.Llm.Schemas;
using WonderBuild.Core.Models;
using WonderBuild.Core.Prompts;

namespace WonderBuild.Core.Llm;

public enum LlmRole
{
    System,
    User,
    Assistant
}

/// <summary>
/// One chat message. <paramref name="IsCacheBreakpoint"/> marks the end of a prefix worth caching (Claude: a
/// <c>cache_control</c> marker); <paramref name="LongCacheLifetime"/> asks that marker to live 1 hour instead of 5
/// minutes, for prefixes reused across tasks.
/// </summary>
public record LlmChatMessage(
    LlmRole Role,
    string Content,
    IReadOnlyList<PromptAttachment>? Attachments = null,
    bool IsCacheBreakpoint = false,
    bool LongCacheLifetime = false);

public sealed record StructuredOutputSpec
{
    private static readonly System.Text.RegularExpressions.Regex _nameRegex =
        new("^[a-zA-Z0-9_-]{1,64}$", System.Text.RegularExpressions.RegexOptions.Compiled);

    /// <summary>The answer's payload type; it names the schema in a JSON response format and in the logs.</summary>
    public Type SchemaType { get; init; }

    /// <summary>The JSON schema the model is given, built by <see cref="ModelSchemaFactory"/>; every transport sends this one.</summary>
    public JsonElement Schema { get; init; }

    public string ToolName { get; init; }
    public string ToolDescription { get; init; }

    public StructuredOutputSpec(Type schemaType, JsonElement schema, string toolName, string toolDescription)
    {
        SchemaType = schemaType ?? throw new ArgumentNullException(nameof(schemaType));
        if (schema.ValueKind != JsonValueKind.Object)
        {
            throw new ArgumentException($"The schema of tool '{toolName}' must be a JSON object, got {schema.ValueKind}.", nameof(schema));
        }

        Schema = schema;
        ArgumentException.ThrowIfNullOrWhiteSpace(toolName);
        if (!_nameRegex.IsMatch(toolName))
        {
            throw new ArgumentException($"Tool name '{toolName}' is invalid. Must match '^[a-zA-Z0-9_-]{{1,64}}$'.", nameof(toolName));
        }

        ToolName = toolName;
        ToolDescription = toolDescription ?? string.Empty;
    }

    /// <summary>How the answer is asked for (forced tool call or JSON reply); required to send this spec.</summary>
    public StructuredOutputPrompts? Prompts { get; init; }

    /// <summary>A spec whose description, field descriptions and output instructions come from the prompt catalog, read now.</summary>
    public static StructuredOutputSpec FromCatalog(IPromptCatalog prompts, Type schemaType, string toolName, string descriptionId)
    {
        ArgumentNullException.ThrowIfNull(prompts);
        ArgumentNullException.ThrowIfNull(schemaType);
        return new StructuredOutputSpec(schemaType, ModelSchemaFactory.Create(schemaType, prompts), toolName, prompts.Get(descriptionId))
        {
            Prompts = new StructuredOutputPrompts(
                prompts.Format(PromptIds.SystemOutputTool, ("tool_name", toolName)),
                prompts.Get(PromptIds.SystemOutputJson),
                prompts.Get(PromptIds.SystemOutputJsonEscaping))
        };
    }

    public void Deconstruct(out Type schemaType, out string toolName, out string toolDescription)
    {
        schemaType = SchemaType;
        toolName = ToolName;
        toolDescription = ToolDescription;
    }
}

/// <summary>The prose that asks for a structured answer: a forced tool call, or a JSON reply (the schema follows it).</summary>
public sealed record StructuredOutputPrompts(string ToolInstruction, string JsonInstruction, string JsonEscaping);

public record LlmRequest(
    IReadOnlyList<LlmChatMessage> Messages,
    string? ModelOverride = null,
    double Temperature = 0.2,
    string? ReasoningEffort = null,
    int? MaxTokens = null,
    string? CachedContentName = null,
    StructuredOutputSpec? Output = null,
    bool UseToolCall = true,

    // Gateway only (ModelProviderConfig.KeepProxyChats): keep this call's proxy chat, or continue the kept chat
    // with this handle (KeptChatHandle.Handle).
    bool KeepChat = false,
    string? ContinueChat = null,

    // Gateway only (ModelProviderConfig.KeepProxyChats): a streamed answer whose text changed after it was
    // streamed ends with the whole final answer (LlmStreamChunk.ReplacementContent) instead of failing.
    bool ReplaceOk = false,

    // With UseToolCall: require a call to one of the tools without naming Output.ToolName in the request settings; the
    // prompt names it (StructuredOutputInstructions). Every phase then sends the same tool setting, which Gemini's prompt
    // cache needs to reuse one phase's request in the next (PromptCacheShape.ContinuesPhase1).
    bool AnyTool = false
);

public record LlmResponse(
    string Content,
    string ModelUsed,
    int? PromptTokens = null,
    int? CompletionTokens = null,
    int? CachedTokens = null,

    // The kept proxy chat's handle (wbchat-...) when the request kept or continued one.
    string? ChatHandle = null,

    // Why the model stopped, in the provider's own word (end_turn, stop, STOP, max_tokens, length, MAX_TOKENS...); null
    // when the provider gave none. Only OutputLimitNotice.IsOutputLimit interprets it.
    string? StopReason = null
);

public sealed record LlmStreamChunk(
    string? Text,
    TokenUsageInfo? Usage = null,
    string? LogMessage = null,
    bool IsReasoning = false,

    // The kept proxy chat's handle (wbchat-...) this chunk carries; read the last one.
    string? ChatHandle = null,

    // The provider's whole final answer, which replaces every text chunk streamed so far (LlmRequest.ReplaceOk).
    string? ReplacementContent = null,

    // Why the model stopped, in the provider's own word, on the chunk that reports the stop: today a stream says so only
    // when it was cut at the output limit (OutputLimitNotice.Chunk). Read the last one that is not null.
    string? StopReason = null
);
