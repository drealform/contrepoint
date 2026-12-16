using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Anthropic;
using Anthropic.Exceptions;
using Anthropic.Models.Messages;
using Serilog;
using WonderBuild.Core.Llm.Schemas;
using WonderBuild.Core.Llm.Transport;
using WonderBuild.Core.Models;

namespace WonderBuild.Core.Llm.Providers;

/// <summary>
/// Claude on Anthropic's Messages API (provider id <c>anthropic</c>), through the official Anthropic SDK. Anthropic's
/// OpenAI-compatible endpoint is no substitute: it does not cache prompts.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>Caching: a message marked <see cref="LlmChatMessage.IsCacheBreakpoint"/> gets a <c>cache_control</c> marker on its
/// last block, at most <see cref="MaxCacheMarkers"/> per request (the first and last marked messages, the rest spread
/// between); <see cref="LlmChatMessage.LongCacheLifetime"/> asks for 1 hour. A 1-hour marker after a 5-minute one is
/// sent as 5 minutes, since the API wants longer lifetimes first.</item>
/// <item>Structured output: the unified tools with <c>tool_choice: auto</c>; newer Claude models reject a forced tool choice,
/// so the prompt names the tool (StructuredOutputInstructions); a reply without the call is asked once more with a
/// reminder after the cached prefix (WithToolReminder), then fails the attempt. Without tool calls,
/// a strict-schema profile sends the schema as <c>output_config.format</c>.</item>
/// <item>Reasoning: the level maps to <c>output_config.effort</c> with adaptive thinking. "none" sends low effort and turns
/// thinking off where the model allows it (<see cref="ThinkingOffFor"/>); elsewhere it sends no thinking setting, which on
/// Opus 5.5 and Fable still thinks at low effort. No temperature is sent (newer models reject values below 1).</item>
/// <item>Usage: input counts the cached and cache-written tokens too; cached is the cache read.</item>
/// </list>
/// </remarks>
public sealed class ClaudeClient : ILlmClient
{
    public const string Provider = "anthropic";
    public const int MaxCacheMarkers = 4;
    public const int DefaultMaxTokens = 32000;

    // One connection pool for every ClaudeClient: the factory rebuilds its clients on each settings save and benchmarks
    // build one per call, and an SDK-owned HttpClient each time is never disposed. The SDK applies its own Timeout per
    // request and adds every header (the API key too) to the request, so profiles share it safely; an HttpClient timeout
    // other than infinite would cut long streams. Pooled connections are renewed so a DNS change is picked up.
    // INVARIANT: never call Dispose on an AnthropicClient made here: it disposes this shared HttpClient.
    private static readonly HttpClient SharedHttpClient = new(new SocketsHttpHandler
    {
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        AutomaticDecompression = DecompressionMethods.All,
        UseCookies = false,
    })
    {
        Timeout = System.Threading.Timeout.InfiniteTimeSpan,
    };

    private readonly IAnthropicClient _client;
    private readonly ModelProviderConfig _config;
    private readonly ILogger _logger;

    public string ProviderId => Provider;
    public string DefaultModel => _config.ModelName;

    public ClaudeClient(ModelProviderConfig config, ILogger? logger = null)
    {
        _config = config ?? throw new ArgumentNullException(nameof(config));
        _logger = (logger ?? Log.Logger).ForContext("SourceContext", "ClaudeClient");
        _client = new AnthropicClient
        {
            HttpClient = SharedHttpClient,
            ApiKey = config.ApiKey,
            MaxRetries = 0,
            Timeout = TimeSpan.FromMinutes(5),
        };
        if (!string.IsNullOrWhiteSpace(config.BaseUrl))
        {
            _client = _client.WithOptions(options => options with { BaseUrl = config.BaseUrl.TrimEnd('/') });
        }
    }

    public async Task<LlmResponse> GenerateAsync(LlmRequest request, CancellationToken ct = default)
    {
        var message = await CreateAsync(BuildParams(request), ct);
        var calls = new List<Message> { message };

        string? targetTool = TargetTool(request);
        if (targetTool != null && !HasToolCall(message.Content, targetTool) && RetriesForMissingTool(message.StopReason?.ToString()))
        {
            LogToolRetry(targetTool, message.StopReason?.ToString());
            message = await CreateAsync(BuildParams(WithToolReminder(request, targetTool)), ct);
            calls.Add(message);
        }

        string content = ReadContent(request, message.Content);
        var usage = MapUsage(
            calls.Sum(m => m.Usage.InputTokens),
            calls.Sum(m => m.Usage.CacheReadInputTokens ?? 0),
            calls.Sum(m => m.Usage.CacheCreationInputTokens ?? 0),
            calls.Sum(m => m.Usage.OutputTokens));
        return new LlmResponse(content, message.Model.ToString() ?? DefaultModel, usage.InputTokens, usage.OutputTokens, usage.CachedTokens,
            StopReason: message.StopReason?.ToString());
    }

    private async Task<Message> CreateAsync(MessageCreateParams parameters, CancellationToken ct)
    {
        Message message;
        try
        {
            message = await _client.Messages.Create(parameters, ct);
        }
        catch (AnthropicApiException ex)
        {
            throw ToRequestException(ex);
        }
        ThrowOnRefusal(message.StopReason?.ToString());
        if (OutputLimitNotice.IsOutputLimit(message.StopReason?.ToString()))
        {
            _logger.Warning("[anthropic] The reply stopped at the output limit (stop reason {StopReason}); the answer is cut off.", message.StopReason?.ToString());
        }
        return message;
    }

    public async IAsyncEnumerable<LlmStreamChunk> GenerateStreamWithUsageAsync(
        LlmRequest request,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        string? targetTool = TargetTool(request);

        // Text and thinking stream as progress while a tool call is expected, so a reply without it can be asked again.
        var first = new StreamOutcome();
        await foreach (var chunk in StreamOnceAsync(BuildParams(request), targetTool, first, ct)) yield return chunk;
        var outcome = first;

        if (targetTool != null && !first.ToolEmitted && RetriesForMissingTool(first.StopReason))
        {
            LogToolRetry(targetTool, first.StopReason);
            var second = new StreamOutcome();
            await foreach (var chunk in StreamOnceAsync(BuildParams(WithToolReminder(request, targetTool)), targetTool, second, ct)) yield return chunk;
            outcome = second;
        }

        if (targetTool != null && !outcome.ToolEmitted)
        {
            throw new InvalidOperationException($"Provider '{Provider}' did not return the required '{targetTool}' tool call (stop reason {outcome.StopReason ?? "none"}).");
        }

        var usage = ReferenceEquals(outcome, first)
            ? MapUsage(first.Input, first.CacheRead, first.CacheWrite, first.Output)
            : MapUsage(first.Input + outcome.Input, first.CacheRead + outcome.CacheRead, first.CacheWrite + outcome.CacheWrite, first.Output + outcome.Output);
        yield return new LlmStreamChunk(null, usage with { IsFinal = true });
    }

    /// <summary>What one streamed call left behind once its stream ended.</summary>
    private sealed class StreamOutcome
    {
        public long Input, CacheRead, CacheWrite, Output;
        public string? StopReason;
        public bool ToolEmitted;
    }

    /// <summary>
    /// One streamed call: text and thinking as they come (text is progress only while <paramref name="targetTool"/> is
    /// expected), then that tool's input as the answer. Usage and the stop reason are left in <paramref name="outcome"/>.
    /// </summary>
    private async IAsyncEnumerable<LlmStreamChunk> StreamOnceAsync(
        MessageCreateParams parameters,
        string? targetTool,
        StreamOutcome outcome,
        [EnumeratorCancellation] CancellationToken ct)
    {
        long input = 0, cacheRead = 0, cacheWrite = 0, output = 0;
        string? stopReason = null;
        var toolNames = new Dictionary<long, string>();
        var toolJson = new Dictionary<long, StringBuilder>();
        bool toolEmitted = false;

        await using var events = Stream(parameters, ct).GetAsyncEnumerator(ct);
        while (true)
        {
            RawMessageStreamEvent streamEvent;
            try
            {
                if (!await events.MoveNextAsync()) break;
                streamEvent = events.Current;
            }
            catch (AnthropicApiException ex)
            {
                throw ToRequestException(ex);
            }

            if (streamEvent.TryPickStart(out var start))
            {
                input = start.Message.Usage.InputTokens;
                cacheRead = start.Message.Usage.CacheReadInputTokens ?? 0;
                cacheWrite = start.Message.Usage.CacheCreationInputTokens ?? 0;
                output = start.Message.Usage.OutputTokens;
            }
            else if (streamEvent.TryPickContentBlockStart(out var blockStart))
            {
                if (blockStart.ContentBlock.TryPickToolUse(out var toolUse))
                {
                    toolNames[blockStart.Index] = toolUse.Name;
                    toolJson[blockStart.Index] = new StringBuilder();
                }
            }
            else if (streamEvent.TryPickContentBlockDelta(out var blockDelta))
            {
                if (blockDelta.Delta.TryPickText(out var text) && !string.IsNullOrEmpty(text.Text))
                {
                    // With a tool call expected, prose is progress only: the answer is the tool's input.
                    yield return new LlmStreamChunk(text.Text, IsReasoning: targetTool != null);
                }
                else if (blockDelta.Delta.TryPickInputJson(out var json) && toolJson.TryGetValue(blockDelta.Index, out var sb))
                {
                    sb.Append(json.PartialJson);
                }
                else if (blockDelta.Delta.TryPickThinking(out var thinking) && !string.IsNullOrEmpty(thinking.Thinking))
                {
                    yield return new LlmStreamChunk(thinking.Thinking, IsReasoning: true);
                }
            }
            else if (streamEvent.TryPickContentBlockStop(out var blockStop))
            {
                if (!toolEmitted && targetTool != null
                    && toolNames.TryGetValue(blockStop.Index, out var name)
                    && string.Equals(name, targetTool, StringComparison.OrdinalIgnoreCase))
                {
                    string args = toolJson[blockStop.Index].ToString();
                    toolEmitted = true;
                    yield return new LlmStreamChunk(string.IsNullOrWhiteSpace(args) ? "{}" : args);
                }
            }
            else if (streamEvent.TryPickDelta(out var messageDelta))
            {
                stopReason = messageDelta.Delta.StopReason?.ToString() ?? stopReason;
                output = messageDelta.Usage.OutputTokens;
                if (messageDelta.Usage.InputTokens is { } deltaInput) input = deltaInput;
                if (messageDelta.Usage.CacheReadInputTokens is { } deltaRead) cacheRead = deltaRead;
                if (messageDelta.Usage.CacheCreationInputTokens is { } deltaWrite) cacheWrite = deltaWrite;
            }
        }

        ThrowOnRefusal(stopReason);
        if (OutputLimitNotice.IsOutputLimit(stopReason))
        {
            _logger.Warning("[anthropic] The reply stopped at the output limit (stop reason {StopReason}); the answer is cut off.", stopReason);
            yield return OutputLimitNotice.Chunk(Provider, stopReason);
        }
        outcome.Input = input;
        outcome.CacheRead = cacheRead;
        outcome.CacheWrite = cacheWrite;
        outcome.Output = output;
        outcome.StopReason = stopReason;
        outcome.ToolEmitted = toolEmitted;
    }

    private static string? TargetTool(LlmRequest request) =>
        request.Output != null && request.UseToolCall ? request.Output.ToolName : null;

    private static bool HasToolCall(IReadOnlyList<ContentBlock> blocks, string toolName) =>
        blocks.Any(b => b.TryPickToolUse(out var toolUse) && string.Equals(toolUse.Name, toolName, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// A reply that answered in text or called another tool is asked once more; a reply cut off at the output limit is
    /// not, since asking again would be cut off the same way.
    /// </summary>
    internal static bool RetriesForMissingTool(string? stopReason) =>
        !string.Equals(stopReason, "max_tokens", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The request again with a reminder after the last message, which joins the final user turn. Tool choice stays
    /// <c>auto</c> (newer models reject a forced one, and changing it would drop the cached messages); the cached prefix
    /// ends before the reminder, so the second call still reads it.
    /// </summary>
    internal static LlmRequest WithToolReminder(LlmRequest request, string toolName) =>
        request with
        {
            Messages = request.Messages
                .Append(new LlmChatMessage(LlmRole.User,
                    $"Answer by calling the `{toolName}` tool with the complete result. Do not answer in text or call any other tool."))
                .ToList(),
        };

    private void LogToolRetry(string toolName, string? stopReason) =>
        _logger.Warning("[anthropic] The reply did not call the required {Tool} tool (stop reason {StopReason}); asking once more.",
            toolName, stopReason ?? "none");

    public async IAsyncEnumerable<string> GenerateStreamAsync(LlmRequest request, [EnumeratorCancellation] CancellationToken ct = default)
    {
        await foreach (var chunk in GenerateStreamWithUsageAsync(request, ct).WithCancellation(ct))
        {
            if (!string.IsNullOrEmpty(chunk.Text) && !chunk.IsReasoning) yield return chunk.Text;
        }
    }

    private IAsyncEnumerable<RawMessageStreamEvent> Stream(MessageCreateParams parameters, CancellationToken ct) =>
        _client.Messages.CreateStreaming(parameters, ct);

    /// <summary>The request as sent to the Messages API.</summary>
    internal MessageCreateParams BuildParams(LlmRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        var system = request.Messages
            .Where(m => m.Role == LlmRole.System && !string.IsNullOrWhiteSpace(m.Content))
            .Select(m => new TextBlockParam { Text = m.Content })
            .ToList();
        var conversation = request.Messages.Where(m => m.Role != LlmRole.System).ToList();
        var markers = CacheMarkers(conversation);

        // Consecutive messages of one role become one turn with a block each, so every block keeps its own marker.
        var messages = new List<MessageParam>();
        LlmRole? turnRole = null;
        List<ContentBlockParam>? turn = null;
        for (int i = 0; i < conversation.Count; i++)
        {
            var source = conversation[i];
            if (turn == null || turnRole != source.Role)
            {
                if (turn != null) messages.Add(ToMessage(turnRole!.Value, turn));
                turn = new List<ContentBlockParam>();
                turnRole = source.Role;
            }

            var blocks = ToBlocks(source);
            if (markers.TryGetValue(i, out var ttl) && blocks.Count > 0)
            {
                blocks[^1] = WithCacheControl(blocks[^1], ttl);
            }
            turn.AddRange(blocks);
        }
        if (turn != null) messages.Add(ToMessage(turnRole!.Value, turn));

        var parameters = new MessageCreateParams
        {
            Model = request.ModelOverride ?? _config.ModelName,
            MaxTokens = request.MaxTokens ?? _config.MaxOutputTokens ?? DefaultMaxTokens,
            Messages = messages,
        };
        if (system.Count > 0)
        {
            parameters = parameters with { System = system };
        }

        parameters = ApplyOutput(parameters, request);
        parameters = ApplyEffort(parameters, request);
        return parameters;
    }

    private MessageCreateParams ApplyOutput(MessageCreateParams parameters, LlmRequest request)
    {
        if (request.UseToolCall)
        {
            // The same tool list on every call keeps the cached prefix valid; only tool_choice says whether one is wanted.
            var tools = UnifiedToolRegistry.AllSpecs.Select(spec => (ToolUnion)new Tool
            {
                Name = spec.ToolName,
                Description = spec.ToolDescription,
                InputSchema = InputSchema.FromRawUnchecked(ToDictionary(spec.Schema)),
            }).ToList();
            ToolChoice choice = request.Output != null ? new ToolChoiceAuto { DisableParallelToolUse = true } : new ToolChoiceNone();
            return parameters with { Tools = tools, ToolChoice = choice };
        }

        if (request.Output != null && _config.UseStrictJsonSchema)
        {
            return parameters with
            {
                OutputConfig = (parameters.OutputConfig ?? new OutputConfig()) with
                {
                    Format = new JsonOutputFormat { Schema = ToDictionary(request.Output.Schema) },
                },
            };
        }

        return parameters;
    }

    private MessageCreateParams ApplyEffort(MessageCreateParams parameters, LlmRequest request)
    {
        if (!_config.PassReasoningEffort || string.IsNullOrWhiteSpace(request.ReasoningEffort))
        {
            return parameters;
        }

        string level = request.ReasoningEffort.Trim().ToLowerInvariant();
        Effort effort = level switch
        {
            "none" or "off" or "minimal" or "low" => Effort.Low,
            "high" => Effort.High,
            "xhigh" or "max" => Effort.Max,
            _ => Effort.Medium,
        };

        parameters = parameters with { OutputConfig = (parameters.OutputConfig ?? new OutputConfig()) with { Effort = effort } };
        if (level is not ("none" or "off")) return parameters with { Thinking = new ThinkingConfigAdaptive() };

        return ThinkingOffFor(request.ModelOverride ?? _config.ModelName) switch
        {
            ThinkingOff.Disabled => parameters with { Thinking = new ThinkingConfigDisabled() },
            ThinkingOff.BetweenTools => parameters with { Thinking = new ThinkingConfigBetweenTools() },
            _ => parameters,
        };
    }

    internal enum ThinkingOff
    {
        /// <summary>Send no thinking setting: thinking is off by default (Claude 4.x and older), cannot be turned off
        /// (Opus 5.5, Fable, Mythos), or the model is unknown and might reject a setting.</summary>
        NoSetting,
        Disabled,
        BetweenTools,
    }

    // claude-<family>-<major>[-<minor>], the minor one or two digits so a date suffix (-20260115) is not read as one.
    private static readonly System.Text.RegularExpressions.Regex ClaudeVersion = new(
        @"claude-(haiku|sonnet|opus)-(\d+)(?:-(\d{1,2}))?(?!\d)",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>
    /// How reasoning "none" turns thinking off on <paramref name="model"/>. Claude 5.x models think by default when no
    /// setting is sent. Haiku 5.5, Sonnet 5 and Opus 5 accept <c>disabled</c> at effort high or below (none sends low);
    /// Sonnet 5.5 rejects <c>disabled</c> and takes <c>between_tools</c>; Opus 5.5, Fable and Mythos reject both.
    /// INVARIANT: only models listed here get a setting, since a rejected one fails the whole call.
    /// </summary>
    internal static ThinkingOff ThinkingOffFor(string? model)
    {
        var match = ClaudeVersion.Match(model ?? string.Empty);
        if (!match.Success) return ThinkingOff.NoSetting;

        string family = match.Groups[1].Value.ToLowerInvariant();
        string version = match.Groups[2].Value + "." + (match.Groups[3].Success ? match.Groups[3].Value : "0");
        return (family, version) switch
        {
            ("haiku", "5.5") or ("sonnet", "5.0") or ("opus", "5.0") => ThinkingOff.Disabled,
            ("sonnet", "5.5") => ThinkingOff.BetweenTools,
            _ => ThinkingOff.NoSetting,
        };
    }

    /// <summary>
    /// The conversation messages that get a cache marker, and its lifetime: at most <see cref="MaxCacheMarkers"/>, the first
    /// and last marked messages and the rest spread evenly between. A 1-hour marker after a 5-minute one becomes 5 minutes.
    /// </summary>
    internal static Dictionary<int, bool> CacheMarkers(IReadOnlyList<LlmChatMessage> conversation)
    {
        var chosen = PromptCacheMarkers.Choose(conversation, MaxCacheMarkers);

        var result = new Dictionary<int, bool>();
        bool shortSeen = false;
        foreach (int index in chosen)
        {
            bool longLived = conversation[index].LongCacheLifetime && !shortSeen;
            shortSeen |= !longLived;
            result[index] = longLived;
        }
        return result;
    }

    private static List<ContentBlockParam> ToBlocks(LlmChatMessage message)
    {
        var blocks = new List<ContentBlockParam>();
        if (!string.IsNullOrEmpty(message.Content))
        {
            blocks.Add(new TextBlockParam { Text = message.Content });
        }

        foreach (var attachment in message.Attachments ?? Array.Empty<PromptAttachment>())
        {
            if (attachment.Kind == AttachmentKind.Image)
            {
                blocks.Add(new ImageBlockParam
                {
                    Source = new Base64ImageSource { Data = Convert.ToBase64String(attachment.Data.Span), MediaType = attachment.MimeType },
                });
            }
            else
            {
                string fileText = Encoding.UTF8.GetString(attachment.Data.Span);
                blocks.Add(new TextBlockParam { Text = $"[Attached File: {attachment.FileName}]\n```\n{fileText}\n```" });
            }
        }

        if (blocks.Count == 0)
        {
            // The API rejects an empty turn.
            blocks.Add(new TextBlockParam { Text = "(empty)" });
        }
        return blocks;
    }

    private static ContentBlockParam WithCacheControl(ContentBlockParam block, bool longLived)
    {
        var cacheControl = longLived ? new CacheControlEphemeral { Ttl = Ttl.Ttl1h } : new CacheControlEphemeral();
        if (block.TryPickText(out var text)) return text with { CacheControl = cacheControl };
        if (block.TryPickImage(out var image)) return image with { CacheControl = cacheControl };
        return block;
    }

    private static MessageParam ToMessage(LlmRole role, List<ContentBlockParam> blocks) => role == LlmRole.Assistant
        ? new AssistantMessageParam { Content = blocks }
        : new UserMessageParam { Content = blocks };

    private static string ReadContent(LlmRequest request, IReadOnlyList<ContentBlock> blocks)
    {
        if (request.Output != null && request.UseToolCall)
        {
            foreach (var block in blocks)
            {
                if (block.TryPickToolUse(out var toolUse) && string.Equals(toolUse.Name, request.Output.ToolName, StringComparison.OrdinalIgnoreCase))
                {
                    return JsonSerializer.Serialize(toolUse.Input);
                }
            }
            throw new InvalidOperationException($"Provider '{Provider}' did not return the required '{request.Output.ToolName}' tool call.");
        }

        var sb = new StringBuilder();
        foreach (var block in blocks)
        {
            if (block.TryPickText(out var text)) sb.Append(text.Text);
        }
        return sb.ToString();
    }

    private static void ThrowOnRefusal(string? stopReason)
    {
        if (string.Equals(stopReason, "refusal", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"Provider '{Provider}' declined the request (stop reason refusal).");
        }
    }

    internal static TokenUsageInfo MapUsage(long input, long? cacheRead, long? cacheWrite, long output)
    {
        long read = cacheRead ?? 0;
        long totalInput = input + read + (cacheWrite ?? 0);
        return new TokenUsageInfo((int)totalInput, (int)output, (int)(totalInput + output), (int)read);
    }

    private static Dictionary<string, JsonElement> ToDictionary(JsonElement schema) =>
        schema.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.Clone());

    private LlmProviderRequestException ToRequestException(AnthropicApiException ex)
    {
        int status = (int)ex.StatusCode;
        string? body = ex.ResponseBody;
        _logger.Warning("[anthropic] Request failed with HTTP {Status}", status);
        return new LlmProviderRequestException(status, LlmProviderRequestException.ExtractProviderMessage(body), body, ex);
    }
}
