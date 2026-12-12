using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using WonderBuild.Core.Llm.Schemas;
using WonderBuild.Core.Models;

namespace WonderBuild.Core.Llm.Providers;

// Open question: Gemini's implicit prompt cache may not cover requests with tools, so each call can pay again for the
// shared prompt prefix. Not investigated yet.
public sealed class GeminiClient : ILlmClient
{
    /// <summary>INVARIANT: the key goes in this header, never in the URL, where proxies and logs could keep it.</summary>
    private const string ApiKeyHeader = "x-goog-api-key";

    // One client for every GeminiClient made without one: benchmarks build a client per call, and a new HttpClient each
    // time leaves its sockets open. The pooled connections are renewed so a DNS change is picked up.
    private static readonly HttpClient SharedHttpClient = new(new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(5) })
    {
        Timeout = TimeSpan.FromMinutes(3)
    };

    private readonly HttpClient _httpClient;

    internal HttpClient Http => _httpClient;

    /// <summary>Maximum idle time between SSE lines once headers arrive (HttpClient.Timeout only covers headers with ResponseHeadersRead).</summary>
    internal TimeSpan StreamReadTimeout { get; set; } = TimeSpan.FromMinutes(3);
    private readonly string _apiKey;
    private readonly string _defaultModel;
    private readonly string _baseUrl;

    public string ProviderId => "gemini";
    public string DefaultModel => _defaultModel;
    public bool PassReasoningEffort => _passReasoningEffort;

    private readonly bool _passReasoningEffort;

    public GeminiClient(ModelProviderConfig config, HttpClient? httpClient = null)
    {
        _apiKey = config.ApiKey;
        _defaultModel = string.IsNullOrWhiteSpace(config.ModelName) ? "gemini-2.5-flash" : config.ModelName;
        _baseUrl = string.IsNullOrWhiteSpace(config.BaseUrl) || config.BaseUrl.Contains("/openai", StringComparison.OrdinalIgnoreCase)
            ? "https://generativelanguage.googleapis.com/v1beta"
            : config.BaseUrl.TrimEnd('/');
        _passReasoningEffort = config.PassReasoningEffort;
        if (httpClient != null)
        {
            httpClient.Timeout = TimeSpan.FromMinutes(3);
        }

        _httpClient = httpClient ?? SharedHttpClient;
    }

    private HttpRequestMessage CreateRequest(string url, HttpContent content)
    {
        var httpRequest = new HttpRequestMessage(HttpMethod.Post, url) { Content = content };
        httpRequest.Headers.TryAddWithoutValidation(ApiKeyHeader, _apiKey);
        return httpRequest;
    }

    public async Task<LlmResponse> GenerateAsync(LlmRequest request, CancellationToken ct = default)
    {
        var first = await GenerateOnceAsync(request, ct);
        string? target = TargetTool(request);
        if (target == null || first.Content != null || !request.AnyTool)
        {
            var res = first.Response ?? throw MissingTool(target, first.FinishReason);
            ValidateFinishReason(first.FinishReason);
            return res;
        }
        if (!RetriesForMissingTool(first.FinishReason)) throw MissingTool(target, first.FinishReason);

        LogToolRetry(target, first.FinishReason);
        var second = await GenerateOnceAsync(WithToolReminder(request, target), ct);
        var answer = second.Response ?? throw MissingTool(target, second.FinishReason);
        ValidateFinishReason(second.FinishReason);
        var firstUsage = first.Usage;
        return answer with
        {
            PromptTokens = answer.PromptTokens + firstUsage.Prompt,
            CompletionTokens = answer.CompletionTokens + firstUsage.Completion,
            CachedTokens = answer.CachedTokens + firstUsage.Cached,
        };
    }

    /// <summary>One call. Response is null when a tool call was expected and the reply held none for that tool.</summary>
    private async Task<(LlmResponse? Response, string? Content, string? FinishReason, (int Prompt, int Completion, int Cached) Usage)> GenerateOnceAsync(
        LlmRequest request, CancellationToken ct)
    {
        var model = request.ModelOverride ?? _defaultModel;
        var url = $"{_baseUrl}/models/{model}:generateContent";

        var payload = BuildGeminiPayload(request, model);
        using var httpContent = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");

        using var httpRequest = CreateRequest(url, httpContent);
        using var response = await _httpClient.SendAsync(httpRequest, ct);
        if (!response.IsSuccessStatusCode)
        {
            var err = await response.Content.ReadAsStringAsync(ct);
            throw WonderBuild.Core.Llm.Transport.LlmProviderRequestException.FromHttpResponse((int)response.StatusCode, response.ReasonPhrase, err);
        }

        var json = await response.Content.ReadAsStringAsync(ct);
        using var doc = JsonDocument.Parse(json);

        var text = ExtractResponseText(doc.RootElement, UsesToolCall(request), request.Output?.ToolName, out string? finishReason);

        int? promptTokens = null;
        int? completionTokens = null;
        int? cachedTokens = null;
        if (doc.RootElement.TryGetProperty("usageMetadata", out var usageMeta))
        {
            if (usageMeta.TryGetProperty("promptTokenCount", out var pt) && pt.TryGetInt32(out var ptv)) promptTokens = ptv;
            completionTokens = OutputTokens(usageMeta);
            if (usageMeta.TryGetProperty("cachedContentTokenCount", out var ccProp) && ccProp.TryGetInt32(out var ccv)) cachedTokens = ccv;
        }

        var usage = (promptTokens ?? 0, completionTokens ?? 0, cachedTokens ?? 0);
        return text == null
            ? (null, null, finishReason, usage)
            : (new LlmResponse(text, model, promptTokens, completionTokens, cachedTokens, StopReason: finishReason), text, finishReason, usage);
    }

    /// <summary>The answer text, or the expected tool's arguments; null when that tool call is missing.</summary>
    private static string? ExtractResponseText(JsonElement root, bool toolCallExpected, string? toolName, out string? finishReason)
    {
        finishReason = root.TryGetProperty("candidates", out var cands) && cands.GetArrayLength() > 0
            && cands[0].TryGetProperty("finishReason", out var fr) ? fr.GetString() : null;
        if (!root.TryGetProperty("candidates", out var candidates) || candidates.GetArrayLength() == 0 ||
            !candidates[0].TryGetProperty("content", out var content) ||
            !content.TryGetProperty("parts", out var parts))
        {
            throw new InvalidOperationException("Gemini response contained no candidate content.");
        }

        var textBuilder = new StringBuilder();
        foreach (var part in parts.EnumerateArray())
        {
            if (part.TryGetProperty("functionCall", out var functionCall))
            {
                if (toolCallExpected &&
                    functionCall.TryGetProperty("name", out var fnNameProp) &&
                    string.Equals(fnNameProp.GetString(), toolName, StringComparison.OrdinalIgnoreCase) &&
                    functionCall.TryGetProperty("args", out var args))
                {
                    return args.GetRawText();
                }

                continue;
            }

            bool isThought = part.TryGetProperty("thought", out var thought) && thought.ValueKind == JsonValueKind.True;
            if (!isThought && part.TryGetProperty("text", out var textProp))
            {
                textBuilder.Append(textProp.GetString());
            }
        }

        return toolCallExpected ? null : textBuilder.ToString();
    }

    private static string? TargetTool(LlmRequest request) => UsesToolCall(request) ? request.Output!.ToolName : null;

    /// <summary>A reply cut off at the output limit is not asked again: it would be cut off the same way.</summary>
    internal static bool RetriesForMissingTool(string? finishReason) =>
        !string.Equals(finishReason, "MAX_TOKENS", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The request again with a reminder after the last message. The tool setting stays the same (naming the tool now
    /// would change the request settings and lose the prompt cache), so the second call still reads the cached prefix.
    /// </summary>
    internal static LlmRequest WithToolReminder(LlmRequest request, string toolName) =>
        request with
        {
            Messages = request.Messages
                .Append(new LlmChatMessage(LlmRole.User,
                    $"Answer by calling the `{toolName}` tool with the complete result. Do not answer in text or call any other tool."))
                .ToList(),
        };

    private static InvalidOperationException MissingTool(string? toolName, string? finishReason) =>
        new($"Gemini response did not contain the required '{toolName}' function call (finish reason {finishReason ?? "none"}).");

    private static void LogToolRetry(string toolName, string? finishReason) =>
        Serilog.Log.Warning("[gemini] The reply did not call the required {Tool} tool (finish reason {FinishReason}); asking once more.",
            toolName, finishReason ?? "none");

    internal Dictionary<string, object> BuildGeminiPayload(LlmRequest request, string model)
    {
        var generationConfig = new Dictionary<string, object>
        {
            ["temperature"] = request.Temperature
        };

        if (request.MaxTokens.HasValue)
        {
            generationConfig["maxOutputTokens"] = request.MaxTokens.Value;
        }

        if (_passReasoningEffort)
        {
            ApplyThinkingConfig(generationConfig, request, model);
        }
        else
        {
            generationConfig.Remove("thinkingConfig");
        }

        var (contents, systemText) = BuildContents(request.Messages);
        var payload = new Dictionary<string, object>
        {
            ["contents"] = contents,
            ["generationConfig"] = generationConfig
        };

        if (systemText != null)
        {
            payload["systemInstruction"] = new { parts = new[] { new { text = systemText } } };
        }

        if (request.Output != null)
        {
            if (UsesToolCall(request))
            {
                UnifiedToolRegistry.ApplyUnifiedToolsGemini(payload, request.AnyTool ? null : request.Output.ToolName);
            }
            else
            {
                var schema = UnifiedToolRegistry.ConvertToGeminiResponseSchema(request.Output.Schema);
                generationConfig["responseMimeType"] = "application/json";
                generationConfig["responseSchema"] = schema;
            }
        }

        return payload;
    }

    public async IAsyncEnumerable<string> GenerateStreamAsync(
        LlmRequest request,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        await foreach (var chunk in GenerateStreamWithUsageAsync(request, ct).WithCancellation(ct))
        {
            if (!string.IsNullOrEmpty(chunk.Text))
            {
                yield return chunk.Text;
            }
        }
    }

    /// <summary>
    /// The output tokens Gemini bills: the answer (candidatesTokenCount) plus the thinking (thoughtsTokenCount), as other
    /// providers report reasoning in their output count; null when the response gives neither.
    /// </summary>
    internal static int? OutputTokens(JsonElement usageMetadata)
    {
        int? answer = usageMetadata.TryGetProperty("candidatesTokenCount", out var c) && c.TryGetInt32(out var cv) ? cv : null;
        int? thinking = usageMetadata.TryGetProperty("thoughtsTokenCount", out var t) && t.TryGetInt32(out var tv) ? tv : null;
        return answer == null && thinking == null ? null : (answer ?? 0) + (thinking ?? 0);
    }

    public async IAsyncEnumerable<LlmStreamChunk> GenerateStreamWithUsageAsync(
        LlmRequest request,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        string? target = TargetTool(request);
        var first = new StreamOutcome();
        await foreach (var chunk in StreamOnceAsync(request, target, first, offset: null, ct)) yield return chunk;
        if (target == null || first.ToolEmitted)
        {
            if (ValidateFinishReason(first.FinishReason)) yield return OutputLimitNotice.Chunk(ProviderId, first.FinishReason);
            yield break;
        }
        // As without streaming: a named (forced) tool is not asked again, and a reply cut off at the limit is not either.
        if (!request.AnyTool || !RetriesForMissingTool(first.FinishReason)) throw MissingTool(target, first.FinishReason);

        // No tool was named (AnyTool), so the reply may have called another one: ask once more, as ClaudeClient does.
        LogToolRetry(target, first.FinishReason);
        var second = new StreamOutcome();
        await foreach (var chunk in StreamOnceAsync(WithToolReminder(request, target), target, second, first.Usage, ct)) yield return chunk;
        if (!second.ToolEmitted) throw MissingTool(target, second.FinishReason);
        if (ValidateFinishReason(second.FinishReason)) yield return OutputLimitNotice.Chunk(ProviderId, second.FinishReason);
    }

    /// <summary>
    /// Throws unless the reply ended normally or at the output limit; true when it was cut at the limit. INVARIANT: a
    /// reply cut at the output limit is handed on with its stop reason, as every provider client does: who may use a cut
    /// answer is the caller's decision (an Ask shows it with a notice, a task's phases refuse it). Any other reason
    /// (SAFETY, RECITATION...) still fails the call.
    /// </summary>
    private bool ValidateFinishReason(string? finishReason)
    {
        if (string.IsNullOrEmpty(finishReason) || string.Equals(finishReason, "STOP", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        if (OutputLimitNotice.IsOutputLimit(finishReason))
        {
            Serilog.Log.Warning("[gemini] The reply stopped at the output limit (finish reason {FinishReason}); the answer is cut off.", finishReason);
            return true;
        }
        throw new InvalidOperationException(
            $"Provider '{ProviderId}' ended before completing the response (finish reason {finishReason}).");
    }

    /// <summary>What one streamed call left behind once its stream ended.</summary>
    private sealed class StreamOutcome
    {
        public bool ToolEmitted;
        public string? FinishReason;
        public TokenUsageInfo? Usage;
    }

    /// <summary>
    /// One streamed call. With <paramref name="target"/>, only that tool's arguments are the answer (another tool's call
    /// is left out, and text streams as reasoning, as ClaudeClient does). <paramref name="offset"/> is an earlier call's
    /// usage, added to this call's so the run counts both.
    /// </summary>
    private async IAsyncEnumerable<LlmStreamChunk> StreamOnceAsync(
        LlmRequest request,
        string? target,
        StreamOutcome outcome,
        TokenUsageInfo? offset,
        [EnumeratorCancellation] CancellationToken ct)
    {
        var model = request.ModelOverride ?? _defaultModel;
        var url = $"{_baseUrl}/models/{model}:streamGenerateContent?alt=sse";

        var payload = BuildGeminiPayload(request, model);
        using var httpContent = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");

        var sw = System.Diagnostics.Stopwatch.StartNew();

        using var httpRequest = CreateRequest(url, httpContent);
        using var response = await _httpClient.SendAsync(httpRequest, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!response.IsSuccessStatusCode)
        {
            var err = await response.Content.ReadAsStringAsync(ct);
            throw WonderBuild.Core.Llm.Transport.LlmProviderRequestException.FromHttpResponse((int)response.StatusCode, response.ReasonPhrase, err);
        }

        var handshakeMs = sw.ElapsedMilliseconds;
        yield return new LlmStreamChunk(
            null,
            null,
            LogMessage: $"[{DateTime.Now:HH:mm:ss.fff}] [HTTP 200 OK] Handshake established in {handshakeMs}ms. Waiting for model prefill & first token..."
        );

        using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var reader = new StreamReader(stream);
        using var readCts = CancellationTokenSource.CreateLinkedTokenSource(ct);

        bool firstChunk = true;
        bool receivedContent = false;
        while (!ct.IsCancellationRequested)
        {
            readCts.CancelAfter(StreamReadTimeout);
            string? line;
            try
            {
                line = await reader.ReadLineAsync(readCts.Token);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new TimeoutException(
                    $"Provider '{ProviderId}' stream stalled for {StreamReadTimeout.TotalSeconds:0}s without sending data.");
            }
            if (line is null) break;
            if (string.IsNullOrWhiteSpace(line) || !line.StartsWith("data: ")) continue;

            var data = line["data: ".Length..].Trim();
            using var doc = JsonDocument.Parse(data);

            TokenUsageInfo? usage = null;
            if (doc.RootElement.TryGetProperty("usageMetadata", out var usageMeta))
            {
                int promptTokens = usageMeta.TryGetProperty("promptTokenCount", out var pt) && pt.TryGetInt32(out var ptv) ? ptv : 0;
                int candidatesTokens = OutputTokens(usageMeta) ?? 0;
                int totalTokens = usageMeta.TryGetProperty("totalTokenCount", out var tt) && tt.TryGetInt32(out var ttv) ? ttv : (promptTokens + candidatesTokens);
                int cachedTokens = usageMeta.TryGetProperty("cachedContentTokenCount", out var ccProp) && ccProp.TryGetInt32(out var ccv) ? ccv : 0;

                usage = new TokenUsageInfo(promptTokens, candidatesTokens, totalTokens, cachedTokens);
                outcome.Usage = usage;
                if (offset != null)
                {
                    usage = new TokenUsageInfo(promptTokens + offset.InputTokens, candidatesTokens + offset.OutputTokens,
                        totalTokens + offset.TotalTokens, cachedTokens + offset.CachedTokens);
                }
            }

            string? text = null;
            var thoughtBuilder = new StringBuilder();
            if (doc.RootElement.TryGetProperty("candidates", out var candidates) &&
                candidates.GetArrayLength() > 0)
            {
                var candidate = candidates[0];
                if (candidate.TryGetProperty("finishReason", out var finish)) outcome.FinishReason = finish.GetString();
                if (candidate.TryGetProperty("content", out var content) &&
                 content.TryGetProperty("parts", out var parts) &&
                 parts.GetArrayLength() > 0)
                {
                    var sb = new StringBuilder();
                    foreach (var part in parts.EnumerateArray())
                    {
                        // Thought summaries (includeThoughts) are the model's reasoning, never part of the answer.
                        if (part.TryGetProperty("thought", out var thoughtFlag) && thoughtFlag.ValueKind == JsonValueKind.True)
                        {
                            if (part.TryGetProperty("text", out var thoughtText) && thoughtText.GetString() is { Length: > 0 } summary)
                            {
                                thoughtBuilder.Append(summary);
                            }
                            continue;
                        }

                        if (part.TryGetProperty("functionCall", out var functionCall))
                        {
                            bool wanted = target == null
                                || (functionCall.TryGetProperty("name", out var fnName)
                                    && string.Equals(fnName.GetString(), target, StringComparison.OrdinalIgnoreCase));
                            if (wanted && functionCall.TryGetProperty("args", out var args))
                            {
                                var partText = args.GetRawText();
                                if (!string.IsNullOrEmpty(partText)) sb.Append(partText);
                                outcome.ToolEmitted = true;
                            }
                        }
                        else if (part.TryGetProperty("text", out var textProp))
                        {
                            var partText = textProp.GetString();
                            if (!string.IsNullOrEmpty(partText))
                            {
                                // With a tool call expected, prose is progress only: the answer is the tool's arguments.
                                if (target != null) thoughtBuilder.Append(partText);
                                else sb.Append(partText);
                            }
                        }
                    }
                    if (sb.Length > 0) text = sb.ToString();
                }
            }

            string? logMessage = null;
            if (firstChunk && (!string.IsNullOrEmpty(text) || usage != null))
            {
                firstChunk = false;
                var ttftMs = sw.ElapsedMilliseconds;
                logMessage = $"[{DateTime.Now:HH:mm:ss.fff}] [STREAM START] First token received (TTFT: {ttftMs}ms). Receiving architectural plan stream...";
            }

            if (thoughtBuilder.Length > 0)
            {
                receivedContent = true;
                yield return new LlmStreamChunk(thoughtBuilder.ToString(), null, IsReasoning: true);
            }

            if (!string.IsNullOrEmpty(text) || usage != null || logMessage != null)
            {
                if (!string.IsNullOrEmpty(text)) receivedContent = true;
                yield return new LlmStreamChunk(text, usage, logMessage);
            }
        }

        if (!ct.IsCancellationRequested && receivedContent && string.IsNullOrEmpty(outcome.FinishReason))
        {
            throw new InvalidOperationException(
                $"Provider '{ProviderId}' stream ended without a finish reason; the response is incomplete.");
        }
    }

    public bool SendsTools(LlmRequest request) => UsesToolCall(request);

    private static bool UsesToolCall(LlmRequest request)
    {
        return request.Output != null && request.UseToolCall;
    }

    private static void ApplyThinkingConfig(Dictionary<string, object> generationConfig, LlmRequest request, string model)
    {
        var level = request.ReasoningEffort?.Trim().ToLowerInvariant() ?? "none";
        bool isGemini3 = model.Contains("gemini-3", StringComparison.OrdinalIgnoreCase);

        if (isGemini3)
        {
            var thinkingLevel = level switch
            {
                "medium" => "medium",
                "high" => "high",
                _ => "low"
            };
            generationConfig["thinkingConfig"] = new { thinkingLevel, includeThoughts = true };
            return;
        }

        if (level is "none" or "off")
        {
            generationConfig["thinkingConfig"] = new { thinkingBudget = 0 };
            return;
        }

        int budget = level switch
        {
            "medium" => 4096,
            "high" => 8192,
            _ => 512
        };
        generationConfig["thinkingConfig"] = new { thinkingBudget = budget, includeThoughts = true };
    }

    /// <summary>
    /// Maps chat messages to Gemini contents. The system message is returned separately for systemInstruction.
    /// </summary>
    internal static (List<object> Contents, string? SystemText) BuildContents(IReadOnlyList<LlmChatMessage> messages)
    {
        var contents = new List<object>();
        string? systemText = messages.LastOrDefault(m => m.Role == LlmRole.System)?.Content;

        foreach (var msg in messages)
        {
            if (msg.Role == LlmRole.System)
            {
                continue;
            }

            var partsList = new List<object>();

            if (!string.IsNullOrEmpty(msg.Content))
            {
                partsList.Add(new { text = msg.Content });
            }

            if (msg.Attachments is { Count: > 0 })
            {
                foreach (var att in msg.Attachments)
                {
                    if (att.Kind == AttachmentKind.TextFile)
                    {
                        string fileText = Encoding.UTF8.GetString(att.Data.Span);
                        partsList.Add(new { text = $"[Attached File: {att.FileName}]\n```\n{fileText}\n```" });
                    }
                    else
                    {
                        partsList.Add(new
                        {
                            inlineData = new
                            {
                                mimeType = att.MimeType,
                                data = Convert.ToBase64String(att.Data.Span)
                            }
                        });
                    }
                }
            }

            if (partsList.Count == 0)
            {
                partsList.Add(new { text = string.Empty });
            }

            contents.Add(new
            {
                role = msg.Role == LlmRole.Assistant ? "model" : "user",
                parts = partsList
            });
        }

        if (contents.Count == 0 && systemText != null)
        {
            contents.Add(new { role = "user", parts = new[] { new { text = "Please proceed." } } });
        }

        return (contents, systemText);
    }

    private static void ApplyToolCallFormat(Dictionary<string, object> payload, string toolName, string? toolDescription, object schema)
    {
        var tool = new Dictionary<string, object>
        {
            ["functionDeclarations"] = new[]
            {
                new
                {
                    name = toolName,
                    description = toolDescription ?? "Submits structured payload",
                    parameters = schema
                }
            }
        };

        payload["tools"] = new[] { tool };
        payload["toolConfig"] = new
        {
            functionCallingConfig = new
            {
                mode = "ANY",
                allowedFunctionNames = new[] { toolName }
            }
        };
    }

    private static void ApplyResponseSchemaFormat(Dictionary<string, object> generationConfig, object schema)
    {
        generationConfig["responseMimeType"] = "application/json";
        generationConfig["responseSchema"] = schema;
    }

    private static object ConvertToGeminiResponseSchema(JsonElement schema)
    {
        var definitions = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        CollectDefinitions(schema, definitions);
        return ConvertSchemaNode(schema, definitions);
    }

    private static void CollectDefinitions(JsonElement schema, Dictionary<string, JsonElement> definitions)
    {
        if (schema.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        if (schema.TryGetProperty("$defs", out var defs))
        {
            foreach (var property in defs.EnumerateObject())
            {
                definitions[property.Name] = property.Value;
            }
        }

        if (schema.TryGetProperty("definitions", out var legacyDefs))
        {
            foreach (var property in legacyDefs.EnumerateObject())
            {
                definitions[property.Name] = property.Value;
            }
        }
    }

    private static object ConvertSchemaNode(JsonElement schema, Dictionary<string, JsonElement> definitions)
    {
        if (schema.ValueKind == JsonValueKind.True)
        {
            return new Dictionary<string, object> { ["type"] = "string" };
        }

        if (schema.ValueKind == JsonValueKind.False)
        {
            return new Dictionary<string, object>();
        }

        if (schema.ValueKind != JsonValueKind.Object)
        {
            return new Dictionary<string, object>();
        }

        if (schema.TryGetProperty("$ref", out var refProperty))
        {
            var reference = refProperty.GetString();
            if (!string.IsNullOrEmpty(reference))
            {
                var segmentIndex = reference.LastIndexOf('/');
                var key = segmentIndex >= 0 ? reference.Substring(segmentIndex + 1) : reference;
                if (definitions.TryGetValue(key, out var definition))
                {
                    return ConvertSchemaNode(definition, definitions);
                }
            }
        }

        if (schema.TryGetProperty("anyOf", out var anyOf) || schema.TryGetProperty("oneOf", out anyOf))
        {
            var nonNullBranch = TryExtractNonNullBranch(anyOf);
            if (nonNullBranch.ValueKind != JsonValueKind.Undefined)
            {
                return ConvertSchemaNode(nonNullBranch, definitions);
            }
        }

        var result = new Dictionary<string, object?>();

        foreach (var property in schema.EnumerateObject())
        {
            switch (property.Name)
            {
                case "type":
                    var typeName = GetGeminiType(property.Value);
                    if (!string.IsNullOrEmpty(typeName))
                    {
                        result["type"] = typeName;
                    }
                    break;

                case "properties":
                    result["properties"] = ConvertProperties(property.Value, definitions);
                    break;

                case "items":
                    result["items"] = ConvertSchemaNode(property.Value, definitions);
                    break;

                case "required":
                    result["required"] = ToStringArray(property.Value);
                    break;

                case "enum":
                    result["enum"] = ToStringArray(property.Value);
                    break;

                case "description":
                case "format":
                    result[property.Name] = property.Value.GetString();
                    break;

                case "nullable":
                    result[property.Name] = property.Value.GetBoolean();
                    break;

                case "minLength":
                case "maxLength":
                case "minItems":
                case "maxItems":
                case "minimum":
                case "maximum":
                case "minProperties":
                case "maxProperties":
                case "multipleOf":
                    result[property.Name] = ToScalar(property.Value);
                    break;

                case "$ref":
                case "anyOf":
                case "oneOf":
                case "allOf":
                case "$defs":
                case "definitions":
                case "additionalProperties":
                case "discriminator":
                case "readOnly":
                case "writeOnly":
                case "deprecated":
                case "default":
                    break;
            }
        }

        return result;
    }

    private static Dictionary<string, object> ConvertProperties(JsonElement properties, Dictionary<string, JsonElement> definitions)
    {
        var result = new Dictionary<string, object>();
        if (properties.ValueKind != JsonValueKind.Object)
        {
            return result;
        }

        foreach (var property in properties.EnumerateObject())
        {
            result[property.Name] = ConvertSchemaNode(property.Value, definitions);
        }

        return result;
    }

    private static JsonElement TryExtractNonNullBranch(JsonElement anyOf)
    {
        if (anyOf.ValueKind != JsonValueKind.Array || anyOf.GetArrayLength() != 2)
        {
            return default;
        }

        var first = anyOf[0];
        var second = anyOf[1];

        if (IsNullType(first))
        {
            return second;
        }

        if (IsNullType(second))
        {
            return first;
        }

        return default;
    }

    private static bool IsNullType(JsonElement schema)
    {
        return schema.ValueKind == JsonValueKind.Object
            && schema.TryGetProperty("type", out var type)
            && type.ValueKind == JsonValueKind.String
            && type.GetString() == "null";
    }

    private static string? GetGeminiType(JsonElement type)
    {
        if (type.ValueKind == JsonValueKind.String)
        {
            return type.GetString() switch
            {
                "null" => null,
                "boolean" => "boolean",
                "integer" => "integer",
                "number" => "number",
                "string" => "string",
                "array" => "array",
                "object" => "object",
                _ => null
            };
        }

        if (type.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in type.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String && item.GetString() != "null")
                {
                    return GetGeminiType(item);
                }
            }
        }

        return null;
    }

    private static List<string> ToStringArray(JsonElement element)
    {
        var result = new List<string>();
        if (element.ValueKind != JsonValueKind.Array)
        {
            return result;
        }

        foreach (var item in element.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String)
            {
                result.Add(item.GetString() ?? string.Empty);
            }
        }

        return result;
    }

    private static object ToScalar(JsonElement element)
    {
        return element.ValueKind switch
        {
            JsonValueKind.Number => element.TryGetInt32(out var intValue) ? (object)intValue : element.GetDouble(),
            JsonValueKind.String => element.GetString() ?? string.Empty,
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => element.GetRawText()
        };
    }
}