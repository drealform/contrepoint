using System;
using System.ClientModel;
using System.ClientModel.Primitives;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace WonderBuild.Core.Llm.Providers;

/// <summary>
/// The cache hints of the request being sent. <paramref name="ExplicitBreakpointIndexes"/>: messages that get OpenAI's
/// <c>prompt_cache_breakpoint</c> (null for none; see <see cref="OpenAiPromptCachePolicy"/>).
/// </summary>
public sealed record PromptCacheContext(string? ProviderId, string? CacheKey, int BreakpointMessageIndex,
    IReadOnlyList<int>? ExplicitBreakpointIndexes = null, bool NoStore = false);

public static class PromptCacheScope
{
    private static readonly AsyncLocal<PromptCacheContext?> _current = new();

    public static PromptCacheContext? Current => _current.Value;

    public static IDisposable Enter(string? providerId, string? cacheKey, int breakpointMessageIndex,
        IReadOnlyList<int>? explicitBreakpointIndexes = null, bool noStore = false)
    {
        var previous = _current.Value;
        _current.Value = new PromptCacheContext(providerId, cacheKey, breakpointMessageIndex, explicitBreakpointIndexes, noStore);
        return new ScopeDisposable(previous);
    }

    public static IDisposable Enter(string? cacheKey, int breakpointMessageIndex) =>
        Enter("openai", cacheKey, breakpointMessageIndex);

    private sealed class ScopeDisposable : IDisposable
    {
        private readonly PromptCacheContext? _previous;
        private bool _disposed;

        public ScopeDisposable(PromptCacheContext? previous)
        {
            _previous = previous;
        }

        public void Dispose()
        {
            if (!_disposed)
            {
                _disposed = true;
                _current.Value = _previous;
            }
        }
    }
}

/// <summary>
/// Adds the cache hints the OpenAI client cannot express to the request body: <c>prompt_cache_key</c>; Anthropic-style
/// <c>cache_control</c> on the first marked message (anthropic/openrouter gateways); and, for api.openai.com profiles
/// with a cache setting on, OpenAI's <c>"prompt_cache_breakpoint": {"mode": "explicit"}</c> on each chosen message.
/// </summary>
/// <remarks>
/// OpenAI's newer models write the prompt cache only at the end of the last user message unless a request marks
/// explicit breakpoints (up to 4), so without them a prefix shared by requests that end differently never hits
/// (measured live, 2026-11-25: chat completions accept the marker on a content part).
/// </remarks>
public sealed class OpenAiPromptCachePolicy : PipelinePolicy
{
    internal const string ExplicitBreakpointField = "prompt_cache_breakpoint";

    public override void Process(PipelineMessage message, IReadOnlyList<PipelinePolicy> pipeline, int currentIndex)
    {
        EnrichPayload(message);
        ProcessNext(message, pipeline, currentIndex);
    }

    public override async ValueTask ProcessAsync(PipelineMessage message, IReadOnlyList<PipelinePolicy> pipeline, int currentIndex)
    {
        EnrichPayload(message);
        await ProcessNextAsync(message, pipeline, currentIndex);
    }

    private static void EnrichPayload(PipelineMessage message)
    {
        var context = PromptCacheScope.Current;
        if (context == null)
        {
            return;
        }

        var provider = (context.ProviderId ?? "openai").ToLowerInvariant();
        bool supportsPromptCacheKey = provider is "openai" or "openrouter";
        bool supportsContentBlockCacheControl = provider is "anthropic" or "openrouter";

        bool injectCacheKey = supportsPromptCacheKey && !string.IsNullOrWhiteSpace(context.CacheKey);
        bool injectCacheControl = supportsContentBlockCacheControl && context.BreakpointMessageIndex >= 0;
        var explicitIndexes = provider == "openai" && context.ExplicitBreakpointIndexes is { Count: > 0 } chosen
            ? new HashSet<int>(chosen)
            : null;

        // The Responses API keeps responses unless told not to; Brain is stateless and never reads them back.
        bool injectNoStore = provider == "openai" && context.NoStore;

        if (!injectCacheKey && !injectCacheControl && explicitIndexes == null && !injectNoStore)
        {
            return;
        }

        if (message.Request.Content == null)
        {
            return;
        }

        byte[] payloadBytes;
        using (var ms = new MemoryStream())
        {
            message.Request.Content.WriteTo(ms, CancellationToken.None);
            payloadBytes = ms.ToArray();
        }

        if (payloadBytes.Length == 0)
        {
            return;
        }

        using var doc = JsonDocument.Parse(payloadBytes);
        using var outMs = new MemoryStream(payloadBytes.Length + 256);
        using (var writer = new Utf8JsonWriter(outMs))
        {
            writer.WriteStartObject();

            foreach (var prop in doc.RootElement.EnumerateObject())
            {
                if (prop.NameEquals("messages") && (injectCacheControl || explicitIndexes != null))
                {
                    writer.WriteStartArray("messages");
                    int msgIdx = 0;
                    foreach (var msg in prop.Value.EnumerateArray())
                    {
                        writer.WriteStartObject();
                        foreach (var msgProp in msg.EnumerateObject())
                        {
                            bool marker = msgProp.NameEquals("content")
                                && ((injectCacheControl && msgIdx == context.BreakpointMessageIndex)
                                    || (explicitIndexes != null && explicitIndexes.Contains(msgIdx)));
                            string markerName = explicitIndexes != null ? ExplicitBreakpointField : "cache_control";
                            if (marker)
                            {
                                writer.WriteStartArray("content");
                                if (msgProp.Value.ValueKind == JsonValueKind.Array)
                                {
                                    int partCount = msgProp.Value.GetArrayLength();
                                    int partIdx = 0;
                                    foreach (var part in msgProp.Value.EnumerateArray())
                                    {
                                        writer.WriteStartObject();
                                        bool hasMarker = false;
                                        foreach (var p in part.EnumerateObject())
                                        {
                                            if (p.NameEquals(markerName)) hasMarker = true;
                                            p.WriteTo(writer);
                                        }
                                        if (!hasMarker && partIdx == partCount - 1)
                                        {
                                            WriteMarker(writer, markerName);
                                        }
                                        writer.WriteEndObject();
                                        partIdx++;
                                    }
                                }
                                else
                                {
                                    writer.WriteStartObject();
                                    writer.WriteString("type", "text");
                                    writer.WriteString("text", msgProp.Value.GetString() ?? string.Empty);
                                    WriteMarker(writer, markerName);
                                    writer.WriteEndObject();
                                }
                                writer.WriteEndArray();
                            }
                            else
                            {
                                msgProp.WriteTo(writer);
                            }
                        }
                        writer.WriteEndObject();
                        msgIdx++;
                    }
                    writer.WriteEndArray();
                }
                else if (prop.NameEquals("input") && explicitIndexes != null && prop.Value.ValueKind == JsonValueKind.Array)
                {
                    WriteResponsesInput(writer, prop.Value, explicitIndexes);
                }
                else if (prop.NameEquals("store") && injectNoStore)
                {
                    writer.WriteBoolean("store", false);
                }
                else
                {
                    prop.WriteTo(writer);
                }
            }

            if (injectNoStore && doc.RootElement.TryGetProperty("input", out _) && !doc.RootElement.TryGetProperty("store", out _))
            {
                writer.WriteBoolean("store", false);
            }

            if (injectCacheKey && !doc.RootElement.TryGetProperty("prompt_cache_key", out _))
            {
                writer.WriteString("prompt_cache_key", context.CacheKey);
            }

            writer.WriteEndObject();
        }

        message.Request.Content = BinaryContent.Create(BinaryData.FromBytes(outMs.ToArray()));
    }

    /// <summary>
    /// The Responses API's <c>input</c> with the explicit marker on the last content part of each chosen message. Its
    /// message items come in the order of the request's messages (one item each), so their position is the index.
    /// </summary>
    private static void WriteResponsesInput(Utf8JsonWriter writer, JsonElement input, HashSet<int> marked)
    {
        writer.WriteStartArray("input");
        int msgIdx = 0;
        foreach (var item in input.EnumerateArray())
        {
            bool isMessage = item.ValueKind == JsonValueKind.Object && item.TryGetProperty("role", out var role);
            if (!isMessage || !marked.Contains(msgIdx))
            {
                item.WriteTo(writer);
                if (isMessage) msgIdx++;
                continue;
            }

            string partType = item.TryGetProperty("role", out var r) && r.GetString() == "assistant" ? "output_text" : "input_text";
            writer.WriteStartObject();
            foreach (var p in item.EnumerateObject())
            {
                if (!p.NameEquals("content"))
                {
                    p.WriteTo(writer);
                    continue;
                }

                writer.WriteStartArray("content");
                if (p.Value.ValueKind == JsonValueKind.Array)
                {
                    int count = p.Value.GetArrayLength(), idx = 0;
                    foreach (var part in p.Value.EnumerateArray())
                    {
                        writer.WriteStartObject();
                        foreach (var field in part.EnumerateObject())
                        {
                            if (!field.NameEquals(ExplicitBreakpointField)) field.WriteTo(writer);
                        }
                        if (idx == count - 1) WriteMarker(writer, ExplicitBreakpointField);
                        writer.WriteEndObject();
                        idx++;
                    }
                }
                else
                {
                    writer.WriteStartObject();
                    writer.WriteString("type", partType);
                    writer.WriteString("text", p.Value.GetString() ?? string.Empty);
                    WriteMarker(writer, ExplicitBreakpointField);
                    writer.WriteEndObject();
                }
                writer.WriteEndArray();
            }
            writer.WriteEndObject();
            msgIdx++;
        }
        writer.WriteEndArray();
    }

    private static void WriteMarker(Utf8JsonWriter writer, string markerName)
    {
        writer.WriteStartObject(markerName);
        if (markerName == ExplicitBreakpointField)
        {
            writer.WriteString("mode", "explicit");
        }
        else
        {
            writer.WriteString("type", "ephemeral");
        }
        writer.WriteEndObject();
    }
}
