using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.Logging;

namespace WonderBuild.Core.Llm.Logging;

public static class LlmPayloadLogger
{
    public static void LogPromptDispatched(
        string correlationId,
        ModelProviderConfig profile,
        string endpoint,
        string? schemaName,
        int estimatedInputTokens,
        int payloadBytes,
        IReadOnlyList<LlmChatMessage> messages,
        StructuredOutputSpec? output = null,
        bool toolsOffered = false)
    {
        try
        {
            var sb = new StringBuilder();
            sb.AppendLine("================================================================================");
            sb.AppendLine($"[PROMPT DISPATCH] ID: {correlationId} | Time: {DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}");
            sb.AppendLine($"Profile: {profile.ProfileName} | Model: {profile.ModelName} | Endpoint: {endpoint} | Schema: {schemaName ?? "None"}");
            sb.AppendLine($"Payload: ~{estimatedInputTokens:N0} tokens ({payloadBytes / 1024.0:0.0} KB) | Messages: {messages.Count}");
            sb.AppendLine("--------------------------------------------------------------------------------");

            for (int i = 0; i < messages.Count; i++)
            {
                var msg = messages[i];
                sb.AppendLine($">>> MESSAGE #{i + 1} [{msg.Role}] (Chars: {msg.Content?.Length ?? 0:N0}, Breakpoint: {msg.IsCacheBreakpoint}) >>>");
                sb.AppendLine(msg.Content);

                if (msg.Attachments != null && msg.Attachments.Count > 0)
                {
                    sb.AppendLine($"[Attachments ({msg.Attachments.Count}): {string.Join(", ", msg.Attachments.Select(a => $"{a.FileName} ({a.ByteLength} bytes)"))}]");
                }

                sb.AppendLine($"<<< END MESSAGE #{i + 1} <<<");
            }

            AppendDefinitions(sb, output, toolsOffered);
            sb.AppendLine("================================================================================");

            AppLogger.PromptLogger.Information("{PromptPayload}", sb.ToString());
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "[LlmPayloadLogger] Failed to write prompt dispatch payload to prompts log.");
        }
    }

    private static readonly object DefinitionsGate = new();
    private static (object? Log, DateOnly Day, Dictionary<string, string> FirstWritten) _definitions =
        (null, default, new Dictionary<string, string>(StringComparer.Ordinal));

    /// <summary>
    /// What the request sends besides the messages: the tool definitions when it offers tools, else the answer's JSON
    /// schema (a response format; some profiles also put it in the prompt). Each is written in full the first time it
    /// appears in the day's log, then referred to by its hash.
    /// </summary>
    private static void AppendDefinitions(StringBuilder sb, StructuredOutputSpec? output, bool toolsOffered)
    {
        if (toolsOffered)
        {
            string required = output == null ? "none (offered so the prompt cache prefix stays the same)" : output.ToolName;
            string manifest;
            try
            {
                manifest = Schemas.UnifiedToolRegistry.ToolsManifestJson;
            }
            catch (InvalidOperationException)
            {
                sb.AppendLine($">>> TOOLS (call required: {required}): no tools are registered >>>");
                return;
            }
            AppendDefinition(sb, $"TOOLS (call required: {required})", manifest);
        }
        else if (output != null)
        {
            AppendDefinition(sb, $"ANSWER SCHEMA ({output.SchemaType.Name})", output.Schema.GetRawText());
        }
    }

    private static void AppendDefinition(StringBuilder sb, string title, string json)
    {
        string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json)))[..12].ToLowerInvariant();
        string now = DateTime.Now.ToString("HH:mm:ss.fff");
        string? writtenAt;
        lock (DefinitionsGate)
        {
            // INVARIANT: "written in full at" points into the same day's log: a new log (AppLogger.Initialize) or a new
            // day starts the record again.
            var day = DateOnly.FromDateTime(DateTime.Now);
            if (!ReferenceEquals(_definitions.Log, AppLogger.PromptLogger) || _definitions.Day != day)
            {
                _definitions = (AppLogger.PromptLogger, day, new Dictionary<string, string>(StringComparer.Ordinal));
            }
            if (!_definitions.FirstWritten.TryGetValue(hash, out writtenAt)) _definitions.FirstWritten[hash] = now;
        }

        if (writtenAt != null)
        {
            sb.AppendLine($">>> {title}, sha256 {hash}: as written in full at {writtenAt} >>>");
            return;
        }
        sb.AppendLine($">>> {title}, sha256 {hash} (Chars: {json.Length:N0}, indented here for reading) >>>");
        sb.AppendLine(Readable(json));
        sb.AppendLine($"<<< END {title.Split(' ')[0]} <<<");
    }

    private static readonly JsonSerializerOptions ReadableJson = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    /// <summary>The same JSON, indented and without \u escapes; the hash in the header is of the text as sent.</summary>
    private static string Readable(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            return JsonSerializer.Serialize(doc.RootElement, ReadableJson);
        }
        catch (JsonException)
        {
            return json;
        }
    }

    public static void LogDispatchSummaryToMainLog(
        string correlationId,
        ModelProviderConfig profile,
        string? schemaName,
        int estimatedInputTokens,
        IReadOnlyList<LlmChatMessage> messages)
    {
        try
        {
            string promptCondensed = LlmPayloadCondenser.CondensePrompt(messages, estimatedInputTokens);
            Serilog.Log.Information(
                "[LlmTransport] API Dispatch Started (ID: {CorrelationId}): Profile={ProfileName}, Model={ModelName}, Schema={Schema}. {PromptSummary} (Full prompt in prompts log).",
                correlationId,
                profile.ProfileName,
                profile.ModelName,
                schemaName ?? "None",
                promptCondensed);
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "[LlmPayloadLogger] Failed to write dispatch summary to main log.");
        }
    }

    public static void LogResponseReceived(
        string correlationId,
        string profileName,
        string modelName,
        TimeSpan elapsed,
        int chunks,
        TokenUsageInfo usage,
        string responseContent)
    {
        try
        {
            var sb = new StringBuilder();
            sb.AppendLine("================================================================================");
            sb.AppendLine($"[RESPONSE RECEIVED] ID: {correlationId} | Time: {DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}");
            sb.AppendLine($"Profile: {profileName} | Model: {modelName} | Elapsed: {elapsed.TotalSeconds:F2}s | Chunks: {chunks}");
            sb.AppendLine($"Tokens: In={usage.InputTokens:N0}, Out={usage.OutputTokens:N0}, Cached={usage.CachedTokens:N0}, Total={usage.TotalTokens:N0}");
            sb.AppendLine("--------------------------------------------------------------------------------");
            sb.AppendLine($">>> FULL RESPONSE CONTENT (Length: {responseContent.Length:N0} chars) >>>");
            sb.AppendLine(responseContent);
            sb.AppendLine("<<< END RESPONSE <<<");
            sb.AppendLine("================================================================================");

            AppLogger.PromptLogger.Information("{ResponsePayload}", sb.ToString());
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "[LlmPayloadLogger] Failed to write response payload to prompts log.");
        }
    }

    public static void LogResponseCancelled(
        string correlationId,
        string profileName,
        string modelName,
        TimeSpan elapsed)
    {
        try
        {
            AppLogger.PromptLogger.Information(
                "[RESPONSE CANCELLED] ID: {CorrelationId} | Profile: {ProfileName} | Model: {ModelName} | Elapsed: {Elapsed:F2}s",
                correlationId,
                profileName,
                modelName,
                elapsed.TotalSeconds);
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "[LlmPayloadLogger] Failed to log cancellation to prompts log.");
        }
    }

    public static void LogResponseError(
        string correlationId,
        string profileName,
        string modelName,
        TimeSpan elapsed,
        Exception ex,
        string? partialResponse = null)
    {
        try
        {
            var sb = new StringBuilder();
            sb.AppendLine("================================================================================");
            sb.AppendLine($"[RESPONSE ERROR] ID: {correlationId} | Time: {DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}");
            sb.AppendLine($"Profile: {profileName} | Model: {modelName} | Elapsed: {elapsed.TotalSeconds:F2}s");
            sb.AppendLine($"Error: {ex.GetType().Name}: {ex.Message}");
            sb.AppendLine(ex.StackTrace);

            if (!string.IsNullOrEmpty(partialResponse))
            {
                sb.AppendLine("--------------------------------------------------------------------------------");
                sb.AppendLine(">>> PARTIAL RESPONSE RECEIVED BEFORE ERROR >>>");
                sb.AppendLine(partialResponse);
                sb.AppendLine("<<< END PARTIAL RESPONSE <<<");
            }

            sb.AppendLine("================================================================================");

            AppLogger.PromptLogger.Error(ex, "{ErrorPayload}", sb.ToString());
        }
        catch (Exception logEx)
        {
            Serilog.Log.Warning(logEx, "[LlmPayloadLogger] Failed to write error payload to prompts log.");
        }
    }
}
