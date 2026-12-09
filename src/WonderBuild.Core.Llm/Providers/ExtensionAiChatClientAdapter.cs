using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Schema;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.AI;
using Serilog;
using WonderBuild.Core.Llm.Schemas;
using WonderBuild.Core.Models;

namespace WonderBuild.Core.Llm.Providers;

/// <summary>
/// Adapts any Microsoft.Extensions.AI.IChatClient implementation to the WonderBuild ILlmClient interface.
/// </summary>
public sealed class ExtensionAiChatClientAdapter : ILlmClient
{
    private readonly IChatClient _innerClient;
    private readonly string _defaultModel;
    private readonly int _contextWindow;
    private readonly bool _useStrictJsonSchema;
    private readonly bool _passReasoningEffort;
    private readonly ILogger _logger;
    private readonly Func<ProviderUsageLimits?>? _usageLimitsSource;
    private readonly bool _explicitCacheBreakpoints;

    // OpenAI's Responses API behind the inner client (LlmServiceFactory, ModelProviderConfig.UsesOpenAiResponses).
    private readonly bool _useResponsesApi;

    public string ProviderId { get; }
    public string DefaultModel => _defaultModel;
    public bool PassReasoningEffort => _passReasoningEffort;
    public ProviderUsageLimits? LatestUsageLimits => _usageLimitsSource?.Invoke();

    public ExtensionAiChatClientAdapter(
        string providerId,
        string defaultModel,
        IChatClient innerClient,
        int contextWindow = 16384,
        bool useStrictJsonSchema = false,
        bool passReasoningEffort = true,
        ILogger? logger = null,
        Func<ProviderUsageLimits?>? usageLimitsSource = null,
        bool explicitCacheBreakpoints = false,
        bool useResponsesApi = false)
    {
        _useResponsesApi = useResponsesApi;
        _explicitCacheBreakpoints = explicitCacheBreakpoints;
        _usageLimitsSource = usageLimitsSource;
        ProviderId = providerId;
        _defaultModel = defaultModel;
        _innerClient = innerClient ?? throw new ArgumentNullException(nameof(innerClient));
        _contextWindow = contextWindow;
        _useStrictJsonSchema = useStrictJsonSchema;
        _passReasoningEffort = passReasoningEffort;
        _logger = (logger ?? Log.Logger).ForContext("SourceContext", $"ExtensionAiChatClientAdapter[{providerId}]");
    }

    public async Task<LlmResponse> GenerateAsync(LlmRequest request, CancellationToken ct = default)
    {
        var messages = MapMessages(request.Messages);
        var options = CreateChatOptions(request);
        LogChatOptions(options);

        int breakpointIndex = FindBreakpointIndex(request.Messages);
        using var cacheScope = PromptCacheScope.Enter(ProviderId, request.CachedContentName, breakpointIndex,
            _explicitCacheBreakpoints ? PromptCacheMarkers.Choose(request.Messages) : null, noStore: _useResponsesApi);

        var response = await _innerClient.GetResponseAsync(messages, options, ct);

        int? promptTokens = (int?)response.Usage?.InputTokenCount;
        int? completionTokens = (int?)response.Usage?.OutputTokenCount;
        int? cachedTokens = (int?)response.Usage?.CachedInputTokenCount;

        if (!cachedTokens.HasValue && response.RawRepresentation is OpenAI.Chat.ChatCompletion rawCompletion && rawCompletion.Usage != null)
        {
            cachedTokens = rawCompletion.Usage.InputTokenDetails?.CachedTokenCount;
        }

        if (OutputLimitNotice.IsOutputLimit(response.FinishReason?.Value))
        {
            _logger.Warning("[{ProviderId}] The reply stopped at the output limit (finish reason {FinishReason}); the answer is cut off.", ProviderId, response.FinishReason?.Value);
        }

        string contentText = response.Text ?? string.Empty;

        bool toolCallExpected = request.Output != null && request.UseToolCall;
        if (toolCallExpected)
        {
            var matchedToolCall = response.Messages
                .SelectMany(m => m.Contents)
                .OfType<FunctionCallContent>()
                .FirstOrDefault(fc => string.Equals(fc.Name, request.Output!.ToolName, StringComparison.OrdinalIgnoreCase));

            if (matchedToolCall?.Arguments == null)
            {
                throw MissingTool(request.Output!.ToolName, response.FinishReason?.Value);
            }

            contentText = JsonSerializer.Serialize(matchedToolCall.Arguments);
        }

        return new LlmResponse(
            Content: contentText,
            ModelUsed: response.ModelId ?? _defaultModel,
            PromptTokens: promptTokens,
            CompletionTokens: completionTokens,
            CachedTokens: cachedTokens,
            ChatHandle: ReadChatHandle(request, response.ResponseId),
            StopReason: response.FinishReason?.Value
        );
    }

    public async IAsyncEnumerable<LlmStreamChunk> GenerateStreamWithUsageAsync(
        LlmRequest request,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        string? target = request.Output != null && request.UseToolCall ? request.Output.ToolName : null;
        var first = new StreamOutcome();
        await foreach (var chunk in StreamOnceAsync(request, target, first, offset: null, ct)) yield return chunk;
        if (target == null || first.Answered) yield break;
        // As GeminiClient and ClaudeClient: a named (forced) tool is not asked again, nor a reply cut off at the output limit.
        if (!request.AnyTool || !RetriesForMissingTool(first.FinishReason)) throw MissingTool(target, first.FinishReason);

        _logger.Warning("[{ProviderId}] The reply did not call the required {Tool} tool (finish reason {FinishReason}); asking once more.",
            ProviderId, target, first.FinishReason ?? "none");
        var second = new StreamOutcome();
        await foreach (var chunk in StreamOnceAsync(GeminiClient.WithToolReminder(request, target), target, second, first.Usage, ct)) yield return chunk;
        if (!second.Answered) throw MissingTool(target, second.FinishReason);
    }

    /// <summary>What one streamed call left behind once its stream ended.</summary>
    private sealed class StreamOutcome
    {
        public bool ToolEmitted;
        // The gateway's whole final answer (ReplacementContent) stands for the answer, tool call or not.
        public bool Replaced;
        public string? FinishReason;
        public TokenUsageInfo? Usage;
        public bool Answered => ToolEmitted || Replaced;
    }

    /// <summary>A reply cut off at the output limit is not asked again: it would be cut off the same way.</summary>
    private static bool RetriesForMissingTool(string? finishReason) =>
        !string.Equals(finishReason, ChatFinishReason.Length.Value, StringComparison.OrdinalIgnoreCase);

    private InvalidOperationException MissingTool(string toolName, string? finishReason) =>
        new($"Provider '{ProviderId}' did not return the required '{toolName}' tool call (finish reason {finishReason ?? "none"}).");

    /// <summary>
    /// One streamed call. With <paramref name="target"/>, only that tool's arguments are the answer (another tool's call
    /// is left out, and text streams as reasoning, as GeminiClient and ClaudeClient do). <paramref name="offset"/> is an
    /// earlier call's usage, added to this call's so the run counts both.
    /// </summary>
    private async IAsyncEnumerable<LlmStreamChunk> StreamOnceAsync(
        LlmRequest request,
        string? target,
        StreamOutcome outcome,
        TokenUsageInfo? offset,
        [EnumeratorCancellation] CancellationToken ct)
    {
        var messages = MapMessages(request.Messages);
        var options = CreateChatOptions(request);
        LogChatOptions(options);
        bool finished = false;
        bool receivedContent = false;
        string? providerError = null;

        int breakpointIndex = FindBreakpointIndex(request.Messages);
        using var cacheScope = PromptCacheScope.Enter(ProviderId, request.CachedContentName, breakpointIndex,
            _explicitCacheBreakpoints ? PromptCacheMarkers.Choose(request.Messages) : null, noStore: _useResponsesApi);

        await foreach (var update in _innerClient.GetStreamingResponseAsync(messages, options, ct))
        {
            if (update.FinishReason is { } finishReason)
            {
                finished = true;
                outcome.FinishReason = finishReason.Value;
            }
            if (_useResponsesApi && ResponsesStreamEnd(update.RawRepresentation) is { } end)
            {
                finished |= end.Completed;
                providerError ??= end.Error;
            }

            TokenUsageInfo? usage = null;

            // 1. Extract Usage
            var usageContent = update.Contents?.OfType<UsageContent>().FirstOrDefault();
            if (usageContent?.Details != null)
            {
                var d = usageContent.Details;
                int input = (int)(d.InputTokenCount ?? 0);
                int output = (int)(d.OutputTokenCount ?? 0);
                int total = (int)(d.TotalTokenCount ?? (input + output));
                int cached = (int)(d.CachedInputTokenCount ?? 0);

                if (cached == 0 && update.RawRepresentation is OpenAI.Chat.StreamingChatCompletionUpdate rawUp && rawUp.Usage?.InputTokenDetails != null)
                {
                    cached = rawUp.Usage.InputTokenDetails.CachedTokenCount;
                }

                usage = new TokenUsageInfo(input, output, total, cached);
            }
            else if (update.RawRepresentation is OpenAI.Chat.StreamingChatCompletionUpdate rawUpdate && rawUpdate.Usage != null)
            {
                int cached = rawUpdate.Usage.InputTokenDetails?.CachedTokenCount ?? 0;
                usage = new TokenUsageInfo(
                    rawUpdate.Usage.InputTokenCount,
                    rawUpdate.Usage.OutputTokenCount,
                    rawUpdate.Usage.TotalTokenCount,
                    cached);
            }

            // 2. Extract Standard Text
            string? text = update.Text;
            bool isReasoning = false;

            if (string.IsNullOrEmpty(text) && update.Contents != null)
            {
                foreach (var content in update.Contents)
                {
                    if (content is TextContent tc && !string.IsNullOrEmpty(tc.Text))
                    {
                        text = tc.Text;
                        break;
                    }
                }
            }

            // 3. Tool call payload. With a tool expected, only that tool's call counts, also next to text in the same
            // update; without one (the tool manifest only), any call's arguments stand in for missing text, as before.
            string? toolArguments = null;
            if (!outcome.ToolEmitted && update.Contents != null && (target != null || string.IsNullOrEmpty(text)))
            {
                var toolCall = update.Contents
                    .OfType<FunctionCallContent>()
                    .FirstOrDefault(fc => target == null || string.Equals(fc.Name, target, StringComparison.OrdinalIgnoreCase));

                if (toolCall?.Arguments != null)
                {
                    toolArguments = JsonSerializer.Serialize(toolCall.Arguments);
                    outcome.ToolEmitted = true;
                }
            }

            // 4. Raw delta
            string? replacement = null;
            if (string.IsNullOrEmpty(text) && toolArguments == null && update.RawRepresentation is OpenAI.Chat.StreamingChatCompletionUpdate rawChunk)
            {
                string rawJson = SerializeRaw(rawChunk);
                (text, isReasoning) = ExtractRawDelta(rawJson);

                // Error and replacement frames carry no delta text, so only frames that end up without any are inspected.
                if (string.IsNullOrEmpty(text))
                {
                    providerError ??= ExtractStreamError(rawJson);
                    if (request.ReplaceOk) replacement = ExtractReplacement(rawJson);
                }
            }

            // With a tool call expected, prose is progress only: the answer is the tool's arguments.
            if (target != null && !string.IsNullOrEmpty(text)) isReasoning = true;

            if (toolArguments != null)
            {
                if (!string.IsNullOrEmpty(text))
                {
                    receivedContent = true;
                    yield return new LlmStreamChunk(text, IsReasoning: true);
                }

                text = toolArguments;
                isReasoning = false;
            }

            if (usage != null)
            {
                outcome.Usage = usage;
                if (offset != null)
                {
                    usage = usage with
                    {
                        InputTokens = usage.InputTokens + offset.InputTokens,
                        OutputTokens = usage.OutputTokens + offset.OutputTokens,
                        TotalTokens = usage.TotalTokens + offset.TotalTokens,
                        CachedTokens = usage.CachedTokens + offset.CachedTokens,
                    };
                }
            }

            if (replacement != null) outcome.Replaced = true;

            // A kept new chat's early chunks may carry the usual chatcmpl- id; the closing ones carry the handle.
            string? chatHandle = ReadChatHandle(request, update.ResponseId);
            if (text != null || usage != null || chatHandle != null || replacement != null)
            {
                if (!string.IsNullOrEmpty(text) || !string.IsNullOrEmpty(replacement)) receivedContent = true;
                yield return new LlmStreamChunk(text, usage, IsReasoning: isReasoning, ChatHandle: chatHandle, ReplacementContent: replacement);
            }
        }

        // The OpenAI client parses an error frame (e.g. a gateway timeout) as an empty update and just ends the stream,
        // so the error is raised here: mid-answer it means a cut-off answer, and before any content it is the reason the
        // stream is empty (the transport would otherwise report an empty stream with no error).
        if (providerError != null)
        {
            throw new InvalidOperationException(receivedContent
                ? $"Provider '{ProviderId}' reported an error mid-answer; the response is incomplete: {providerError}"
                : $"Provider '{ProviderId}' reported an error before any content: {providerError}");
        }

        // An OpenAI-compatible stream ends with a finish_reason; without one a cut-off answer would be handed on as if it
        // were complete. A stream with no content at all is reported by the transport.
        if (receivedContent && !finished)
        {
            throw new InvalidOperationException($"Provider '{ProviderId}' stream ended without a finish reason; the response is incomplete.");
        }

        // Cut at the output limit: the caller still gets the cut answer, and the run's log says it is one.
        if (OutputLimitNotice.IsOutputLimit(outcome.FinishReason))
        {
            _logger.Warning("[{ProviderId}] The reply stopped at the output limit (finish reason {FinishReason}); the answer is cut off.", ProviderId, outcome.FinishReason);
            yield return OutputLimitNotice.Chunk(ProviderId, outcome.FinishReason);
        }
    }

    /// <summary>The message of an OpenAI-style error frame ({"error":{"message":...}}) the client parsed as an empty update.</summary>
    internal static string? ExtractStreamError(OpenAI.Chat.StreamingChatCompletionUpdate rawFrame) =>
        ExtractStreamError(SerializeRaw(rawFrame));

    private static string? ExtractStreamError(string rawJson)
    {
        if (!rawJson.Contains("\"error\"", StringComparison.Ordinal)) return null;

        try
        {
            using var doc = JsonDocument.Parse(rawJson);
            if (!doc.RootElement.TryGetProperty("error", out var error)) return null;
            return error.ValueKind == JsonValueKind.Object && error.TryGetProperty("message", out var message) && message.ValueKind == JsonValueKind.String
                ? message.GetString()
                : error.ToString();
        }
        catch (JsonException)
        {
            return null;
        }
    }

    internal ChatOptions CreateChatOptions(LlmRequest request)
    {
        var provider = ProviderId.ToLowerInvariant();

        float? effectiveTemperature = (float?)request.Temperature;
        if (provider == "kimi" && (!effectiveTemperature.HasValue || Math.Abs(effectiveTemperature.Value - 1.0f) >= 0.001f))
        {
            effectiveTemperature = 1f;
        }

        var modelId = (request.ModelOverride ?? _defaultModel).ToLowerInvariant();

        // Reasoning models on the Responses API take no sampling settings (chat completions let a temperature of 1 pass).
        if (_useResponsesApi && IsOpenAiReasoningModel(modelId)) effectiveTemperature = null;

        var chatOptions = new ChatOptions
        {
            ModelId = request.ModelOverride ?? _defaultModel,
            Temperature = effectiveTemperature,
            MaxOutputTokens = request.MaxTokens
        };

        if (request.Output != null)
        {
            if (request.UseToolCall)
            {
                UnifiedToolRegistry.ApplyUnifiedTools(chatOptions, request.Output.ToolName);
            }
            else
            {
                var schema = request.Output.Schema;
                if (provider == "kimi")
                {
                    schema = JsonSchemaRefInliner.Inline(schema);
                }
                ApplyJsonSchemaFormat(chatOptions, request.Output.SchemaType, schema, provider);
            }
        }
        else if (SendsTools(request))
        {
            // Preserve T0 tool manifest tokens in the HTTP payload for prefix cache preservation
            UnifiedToolRegistry.ApplyUnifiedTools(chatOptions, targetToolName: null);
        }

        if (provider == "ollama")
        {
            chatOptions.AdditionalProperties = new AdditionalPropertiesDictionary
            {
                ["options"] = new Dictionary<string, object>
                {
                    ["num_ctx"] = _contextWindow
                }
            };
        }

        if (!_passReasoningEffort)
        {
            chatOptions.Reasoning = null;
            if (chatOptions.AdditionalProperties != null)
            {
                chatOptions.AdditionalProperties.Remove("reasoning_effort");
                chatOptions.AdditionalProperties.Remove("thinking");
            }

            if (provider == "openai" && IsOpenAiReasoningModel(modelId))
            {
                chatOptions.Reasoning = new ReasoningOptions { Effort = ReasoningEffort.None };
            }
        }
        else if (!string.IsNullOrWhiteSpace(request.ReasoningEffort))
        {
            var level = request.ReasoningEffort.Trim().ToLowerInvariant();

            if (provider == "openai" && level == "minimal" && !_useResponsesApi)
            {
                // The library's levels have no Minimal, so it is sent as the raw field (PatchExtraFieldsIntoBody). OpenAI
                // has "minimal" on some models only, and Meta's OpenAI-compatible API has it as its lowest level and
                // rejects "none" (muse-ember-1.1, 2026-12-09). The Responses route takes no extra fields: Low there.
                chatOptions.AdditionalProperties ??= new AdditionalPropertiesDictionary();
                chatOptions.AdditionalProperties["reasoning_effort"] = "minimal";
            }
            else if (provider == "openai")
            {
                var reasoningEffort = level switch
                {
                    "none" or "off" => ReasoningEffort.None,
                    "low" or "minimal" => ReasoningEffort.Low,
                    "high" or "max" => ReasoningEffort.High,
                    _ => ReasoningEffort.Medium
                };
                chatOptions.Reasoning = new ReasoningOptions { Effort = reasoningEffort };
            }
            else if (provider == "kimi")
            {
                chatOptions.AdditionalProperties ??= new AdditionalPropertiesDictionary();
                if (modelId.Contains("kimi-k3"))
                {
                    var effort = level switch
                    {
                        "none" or "off" or "low" or "minimal" => "low",
                        "medium" => "high",
                        _ => "max"
                    };
                    chatOptions.AdditionalProperties["reasoning_effort"] = effort;
                }
                else if (modelId.Contains("kimi-k2.7-code"))
                {
                    chatOptions.AdditionalProperties["thinking"] = new Dictionary<string, object>
                    {
                        ["type"] = "enabled",
                        ["keep"] = "all"
                    };
                }
                else
                {
                    chatOptions.AdditionalProperties["thinking"] = new Dictionary<string, object>
                    {
                        ["type"] = level is "none" or "off" ? "disabled" : "enabled"
                    };
                }
            }
            else if (provider is "deepseek" or "glm" or "ollama" or "gemini-openai")
            {
                chatOptions.AdditionalProperties ??= new AdditionalPropertiesDictionary();
                // None of these is known to take "minimal" (Gemini's OpenAI-compatible endpoint rejects it): Minimal is
                // sent as their lowest level that still thinks.
                chatOptions.AdditionalProperties["reasoning_effort"] = level switch
                {
                    "none" or "off" => "none",
                    "minimal" => "low",
                    _ => level
                };
            }
        }

        if (provider == "openai" && !string.IsNullOrWhiteSpace(request.CachedContentName))
        {
            chatOptions.AdditionalProperties ??= new AdditionalPropertiesDictionary();
            chatOptions.AdditionalProperties["prompt_cache_key"] = request.CachedContentName;
        }

        ApplyGatewayChatFields(chatOptions, request);
        // The body patch builds chat-completion options; the Responses route has no extra fields (prompt_cache_key and
        // the breakpoints are written by OpenAiPromptCachePolicy).
        if (!_useResponsesApi) PatchExtraFieldsIntoBody(chatOptions);
        return chatOptions;
    }

    internal const string KeepChatField = "wb_keep_chat";
    internal const string ContinueChatField = "wb_continue_chat";
    internal const string ReplaceOkField = "wb_replace_ok";
    internal const string ReplaceContentField = "wb_replace_content";

    /// <summary>The local proxy's kept-chat fields; <see cref="PatchExtraFieldsIntoBody"/> sends them.</summary>
    private static void ApplyGatewayChatFields(ChatOptions chatOptions, LlmRequest request)
    {
        if (!request.KeepChat && request.ContinueChat == null && !request.ReplaceOk) return;

        chatOptions.AdditionalProperties ??= new AdditionalPropertiesDictionary();
        if (request.KeepChat) chatOptions.AdditionalProperties[KeepChatField] = true;
        if (request.ContinueChat != null) chatOptions.AdditionalProperties[ContinueChatField] = request.ContinueChat;
        if (request.ReplaceOk) chatOptions.AdditionalProperties[ReplaceOkField] = true;
    }

    // Written into the body by OpenAiPromptCachePolicy, which also decides when it applies.
    private const string PromptCacheKeyField = "prompt_cache_key";

    /// <summary>
    /// INVARIANT: the OpenAI chat client does not serialize ChatOptions.AdditionalProperties, so every top-level field put
    /// there (reasoning_effort, thinking, options, the gateway's fields) is patched into the request body here; the
    /// dictionary keeps them for the ChatOptions log line.
    /// </summary>
    private static void PatchExtraFieldsIntoBody(ChatOptions chatOptions)
    {
        var fields = chatOptions.AdditionalProperties?
            .Where(p => p.Key != PromptCacheKeyField && p.Value != null)
            .Select(p => (Path: System.Text.Encoding.UTF8.GetBytes("$." + p.Key), Json: BinaryData.FromObjectAsJson(p.Value)))
            .ToList();
        if (fields is not { Count: > 0 }) return;

        chatOptions.RawRepresentationFactory = _ =>
        {
            var raw = new OpenAI.Chat.ChatCompletionOptions();
#pragma warning disable SCME0001 // JsonPatch is experimental; it is the SDK's way to add fields the model type lacks.
            foreach (var (path, json) in fields) raw.Patch.Set(path, json);
#pragma warning restore SCME0001
            return raw;
        };
    }

    /// <summary>The gateway's kept-chat handle in a response id, read only when the request kept or continued a chat.</summary>
    internal static string? ReadChatHandle(LlmRequest request, string? responseId) =>
        (request.KeepChat || request.ContinueChat != null) && KeptChatHandle.IsHandle(responseId) ? responseId : null;

    private static string SerializeRaw(OpenAI.Chat.StreamingChatCompletionUpdate rawChunk) =>
        System.ClientModel.Primitives.ModelReaderWriter
            .Write(rawChunk, new System.ClientModel.Primitives.ModelReaderWriterOptions("J"))
            .ToString();

    /// <summary>The gateway's whole final answer (top-level <c>wb_replace_content</c>), which replaces the streamed text.</summary>
    private static string? ExtractReplacement(string rawJson)
    {
        if (!rawJson.Contains(ReplaceContentField, StringComparison.Ordinal)) return null;

        using var doc = JsonDocument.Parse(rawJson);
        return doc.RootElement.TryGetProperty(ReplaceContentField, out var content) && content.ValueKind == JsonValueKind.String
            ? content.GetString()
            : null;
    }

    private static (string? Text, bool IsReasoning) ExtractRawDelta(string rawJson)
    {
        bool hasReasoning = rawJson.Contains("reasoning_content", StringComparison.Ordinal);
        if (!hasReasoning && !rawJson.Contains("\"content\"", StringComparison.Ordinal))
        {
            return (null, false);
        }

        using var doc = JsonDocument.Parse(rawJson);
        if (!doc.RootElement.TryGetProperty("choices", out var choices) ||
            choices.GetArrayLength() == 0 ||
            !choices[0].TryGetProperty("delta", out var delta))
        {
            return (null, false);
        }

        if (delta.TryGetProperty("reasoning_content", out var reasoning) && reasoning.ValueKind == JsonValueKind.String)
        {
            return (reasoning.GetString(), true);
        }

        if (delta.TryGetProperty("content", out var contentProp) && contentProp.ValueKind == JsonValueKind.String)
        {
            return (contentProp.GetString(), false);
        }

        return (null, false);
    }

    public async IAsyncEnumerable<string> GenerateStreamAsync(
        LlmRequest request,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        await foreach (var chunk in GenerateStreamWithUsageAsync(request, ct).WithCancellation(ct))
        {
            if (chunk.ReplacementContent != null)
            {
                // Plain text chunks cannot take back what was yielded; only the usage stream can carry a replacement.
                throw new InvalidOperationException(
                    $"Provider '{ProviderId}' replaced its streamed answer; read the stream with {nameof(GenerateStreamWithUsageAsync)}.");
            }

            if (!string.IsNullOrEmpty(chunk.Text) && !chunk.IsReasoning)
            {
                yield return chunk.Text;
            }
        }
    }

    private static void ApplyToolCallFormat(ChatOptions chatOptions, StructuredOutputSpec output, JsonElement schema)
    {
        var tool = new SchemaTool(output.ToolName, output.ToolDescription, schema);
        chatOptions.Tools = new List<AITool> { tool };
        chatOptions.ToolMode = ChatToolMode.RequireAny;
        chatOptions.AllowMultipleToolCalls = false;
    }

    // When strict JSON schema is disabled or provider does not support it (e.g. GLM),
    // fall back to standard JSON mode so schema lives in the prompt.
    private void ApplyJsonSchemaFormat(ChatOptions chatOptions, Type schemaType, JsonElement schema, string provider)
    {
        if (!_useStrictJsonSchema || provider == "glm")
        {
            chatOptions.ResponseFormat = ChatResponseFormat.Json;
            return;
        }

        chatOptions.ResponseFormat = ChatResponseFormat.ForJsonSchema(
            schema: schema,
            schemaName: schemaType.Name,
            schemaDescription: $"Schema for {schemaType.Name}");
    }

    private static List<ChatMessage> MapMessages(IReadOnlyList<LlmChatMessage> source)
    {
        return source.Select(m =>
        {
            var role = m.Role switch
            {
                LlmRole.System => ChatRole.System,
                LlmRole.User => ChatRole.User,
                LlmRole.Assistant => ChatRole.Assistant,
                _ => ChatRole.User
            };

            ChatMessage chatMsg;

            if (m.Attachments is { Count: > 0 })
            {
                var contents = new List<AIContent>(m.Attachments.Count + 1);

                if (!string.IsNullOrEmpty(m.Content))
                {
                    contents.Add(new TextContent(m.Content));
                }

                foreach (var att in m.Attachments)
                {
                    if (att.Kind == AttachmentKind.Image)
                    {
                        // Microsoft.Extensions.AI represents raw binary/image data as DataContent
                        contents.Add(new DataContent(att.Data, att.MimeType));
                    }
                    else if (att.Kind == AttachmentKind.TextFile)
                    {
                        string fileText = System.Text.Encoding.UTF8.GetString(att.Data.Span);
                        contents.Add(new TextContent($"[Attached File: {att.FileName}]\n```\n{fileText}\n```"));
                    }
                    else
                    {
                        contents.Add(new DataContent(att.Data, att.MimeType));
                    }
                }

                chatMsg = new ChatMessage(role, contents);
            }
            else
            {
                chatMsg = new ChatMessage(role, m.Content);
            }

            if (m.IsCacheBreakpoint)
            {
                chatMsg.AdditionalProperties ??= new AdditionalPropertiesDictionary();
                chatMsg.AdditionalProperties["cache_control"] = new Dictionary<string, object> { ["type"] = "ephemeral" };
            }

            return chatMsg;
        }).ToList();
    }

    private static int FindBreakpointIndex(IReadOnlyList<LlmChatMessage> messages)
    {
        for (int i = 0; i < messages.Count; i++)
        {
            if (messages[i].IsCacheBreakpoint)
            {
                return i;
            }
        }
        return -1;
    }

    /// <summary>
    /// How a Responses stream ended, read from its closing event: completed, or an error text for an incomplete (cut at
    /// the output limit), failed or error event. Null for the events in between.
    /// </summary>
    private static (bool Completed, string? Error)? ResponsesStreamEnd(object? raw)
    {
#pragma warning disable OPENAI001
        return raw switch
        {
            OpenAI.Responses.StreamingResponseCompletedUpdate => (true, null),
            // Cut at the output limit ends like chat completions' finish_reason "length": the caller sees the cut answer
            // (Phase 0 retries a truncated file list). Any other reason (a content filter) stays an error.
            OpenAI.Responses.StreamingResponseIncompleteUpdate incomplete =>
                incomplete.Response?.IncompleteStatusDetails?.Reason == OpenAI.Responses.ResponseIncompleteStatusReason.MaxOutputTokens
                    ? (true, null)
                    : (false, $"the response is incomplete ({incomplete.Response?.IncompleteStatusDetails?.Reason?.ToString() ?? "no reason given"})"),
            OpenAI.Responses.StreamingResponseFailedUpdate => (false, "the response failed"),
            OpenAI.Responses.StreamingResponseErrorUpdate error => (false, error.Message ?? "error event"),
            _ => null,
        };
#pragma warning restore OPENAI001
    }

    public bool SendsTools(LlmRequest request) => request.Output != null
        ? request.UseToolCall
        : request.UseToolCall && !IsOpenAiReasoningModel((request.ModelOverride ?? _defaultModel).ToLowerInvariant());

    internal static bool IsOpenAiReasoningModel(string modelId)
    {
        if (string.IsNullOrWhiteSpace(modelId)) return false;
        var m = modelId.ToLowerInvariant();
        return m.Contains("gpt-6")
            || m.Contains("luna")
            || m.StartsWith("o1")
            || m.StartsWith("o3")
            || m.StartsWith("o4")
            || m.Contains("reason");
    }

    private void LogChatOptions(ChatOptions options)
    {
        var tools = options.Tools != null && options.Tools.Count > 0
            ? string.Join(", ", options.Tools.Select(t => t.Name))
            : "None";

        var additionalProps = FormatAdditionalProperties(options.AdditionalProperties);

        _logger.Information(
            "[{ProviderId}] ChatOptions: ModelId={ModelId}, Temperature={Temperature}, MaxOutputTokens={MaxOutputTokens}, ReasoningEffort={ReasoningEffort}, ResponseFormat={ResponseFormat}, Tools=[{Tools}], ToolMode={ToolMode}, AdditionalProperties=[{AdditionalProperties}]",
            ProviderId,
            options.ModelId,
            options.Temperature,
            options.MaxOutputTokens,
            options.Reasoning?.Effort?.ToString() ?? "None",
            options.ResponseFormat?.GetType().Name ?? "Default",
            tools,
            options.ToolMode?.ToString() ?? "Default",
            additionalProps);
    }

    private static string FormatAdditionalProperties(IReadOnlyDictionary<string, object?>? props)
    {
        if (props == null || props.Count == 0) return "None";
        return string.Join("; ", props.Select(kv => $"{kv.Key}={FormatPropValue(kv.Value)}"));
    }

    private static string FormatPropValue(object? val)
    {
        if (val == null) return "null";
        if (val is string s) return s;
        if (val is System.Collections.IEnumerable and not string)
        {
            try { return JsonSerializer.Serialize(val); } catch { return val.ToString() ?? "null"; }
        }
        return val.ToString() ?? "null";
    }

    private sealed class SchemaTool : AIFunction
    {
        private readonly JsonElement _schema;

        public SchemaTool(string name, string description, JsonElement schema)
        {
            Name = name;
            Description = description;
            _schema = schema;
        }

        public override string Name { get; }
        public override string Description { get; }
        public override JsonElement JsonSchema => _schema;

        protected override ValueTask<object?> InvokeCoreAsync(AIFunctionArguments arguments, CancellationToken cancellationToken)
        {
            throw new NotSupportedException($"SchemaTool '{Name}' is a schema carrier for structured output and does not support local invocation.");
        }
    }
}

