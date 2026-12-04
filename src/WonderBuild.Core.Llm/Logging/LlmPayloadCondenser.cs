using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace WonderBuild.Core.Llm.Logging;

public static class LlmPayloadCondenser
{
    public static string CondenseResponse(string? responseText)
    {
        if (string.IsNullOrWhiteSpace(responseText))
        {
            return "(Empty response)";
        }

        var trimmed = responseText.Trim();
        if ((trimmed.StartsWith('{') && trimmed.EndsWith('}')) ||
            (trimmed.StartsWith('[') && trimmed.EndsWith(']')))
        {
            try
            {
                using var doc = JsonDocument.Parse(trimmed);
                var root = doc.RootElement;
                if (root.ValueKind == JsonValueKind.Object)
                {
                    var sb = new StringBuilder();

                    // 1. Check for Architectural Notes or intent
                    string? notes = GetStringProperty(root, "notes", "architectural_notes", "ArchitecturalNotes", "intent", "reasoning");
                    string? level = GetStringProperty(root, "level", "challenge_level", "ChallengeLevel");
                    if (!string.IsNullOrWhiteSpace(level) || !string.IsNullOrWhiteSpace(notes))
                    {
                        if (!string.IsNullOrWhiteSpace(level)) sb.Append($"Level: {level} | ");
                        if (!string.IsNullOrWhiteSpace(notes)) sb.Append($"Notes: {TrimOneLine(notes, 160)}");
                        sb.AppendLine();
                    }

                    // 2. Check for missing files
                    if (TryGetArrayProperty(root, out var missingFiles, "missing_files", "MissingFiles") && missingFiles.Count > 0)
                    {
                        sb.AppendLine($"Missing Files ({missingFiles.Count}): {string.Join(", ", missingFiles.Select(Path.GetFileName))}");
                    }

                    // 3. Check for discovery files
                    if (TryGetArrayProperty(root, out var discoveryFiles, "files_to_load", "filesToLoad", "files") && discoveryFiles.Count > 0)
                    {
                        sb.AppendLine($"Requested Files ({discoveryFiles.Count}): {string.Join(", ", discoveryFiles.Select(Path.GetFileName))}");
                    }

                    // 4. Check for mutations / changes
                    if (TryGetElementProperty(root, out var changesElem, "changes", "mutations", "tasks") &&
                        changesElem.ValueKind == JsonValueKind.Array)
                    {
                        int count = changesElem.GetArrayLength();
                        sb.AppendLine($"Mutations ({count}):");
                        int previewCount = Math.Min(count, 5);
                        int i = 0;
                        foreach (var item in changesElem.EnumerateArray())
                        {
                            if (i >= previewCount) break;
                            string id = GetStringProperty(item, "id", "Id") ?? $"mut_{i + 1}";
                            string action = GetStringProperty(item, "action", "Action") ?? "Edit";
                            string path = GetStringProperty(item, "path", "file_path", "FilePath") ?? "";
                            string symbol = GetStringProperty(item, "symbol", "target_symbol", "TargetSymbol") ?? "";
                            string fileName = !string.IsNullOrEmpty(path) ? Path.GetFileName(path) : "File";

                            if (!string.IsNullOrEmpty(symbol))
                            {
                                sb.AppendLine($"  - [{action}] {fileName} -> {symbol} ({id})");
                            }
                            else
                            {
                                sb.AppendLine($"  - [{action}] {fileName} ({id})");
                            }
                            i++;
                        }
                        if (count > previewCount)
                        {
                            sb.AppendLine($"  ... and {count - previewCount} more mutation(s)");
                        }
                    }

                    // 5. Check for code result (Phase 2 single mutation)
                    string? targetId = GetStringProperty(root, "target_id", "TargetId");
                    string? code = GetStringProperty(root, "code", "ReplacementCode");
                    if (!string.IsNullOrEmpty(targetId) && code != null)
                    {
                        int lines = code.Split('\n').Length;
                        sb.AppendLine($"Generated code for '{targetId}': {lines} lines (~{code.Length} chars)");
                    }

                    // 6. Check for challenges / risks
                    if (TryGetElementProperty(root, out var risksElem, "risks", "challenges") &&
                        risksElem.ValueKind == JsonValueKind.Array)
                    {
                        int count = risksElem.GetArrayLength();
                        if (count > 0)
                        {
                            sb.AppendLine($"Identified Risks/Challenges ({count})");
                        }
                    }

                    if (sb.Length > 0)
                    {
                        sb.Append("[Full JSON payload saved to prompts log]");
                        return sb.ToString().TrimEnd();
                    }
                }
            }
            catch
            {
                // Parsing failed, proceed to fallback preview
            }
        }

        // Plain text, markdown, or unstructured JSON fallback
        return GetCondensedPreview(trimmed, 300);
    }

    public static string CondensePrompt(IReadOnlyList<LlmChatMessage> messages, int inputTokens)
    {
        if (messages == null || messages.Count == 0) return "(No messages)";

        var userMsg = messages.LastOrDefault(m => m.Role == LlmRole.User);
        string userText = userMsg?.Content ?? string.Empty;

        string promptPreview = ExtractUserPromptSnippet(userText);
        if (string.IsNullOrWhiteSpace(promptPreview))
        {
            promptPreview = TrimOneLine(userText, 120);
        }

        return $"User Prompt: \"{promptPreview}\" | Payload: ~{inputTokens:N0} tokens across {messages.Count} message(s)";
    }

    public static string GetCondensedPreview(string? text, int maxLength = 300)
    {
        if (string.IsNullOrWhiteSpace(text)) return string.Empty;

        var trimmed = text.Trim();
        if (trimmed.Length <= maxLength)
        {
            return trimmed;
        }

        return $"{trimmed[..maxLength].TrimEnd()}... [Full content ({trimmed.Length:N0} chars) saved to prompts log]";
    }

    // The current request is a line of its own starting "Request:" (PromptLayoutComposer, PromptPayloadBuilder). The
    // session history above it repeats earlier turns as "User Prompt: ...", so that marker is only the fallback.
    private static readonly Regex RequestLine = new(@"^Request:[ \t]*(\S.*)$", RegexOptions.Multiline | RegexOptions.Compiled);

    private static string ExtractUserPromptSnippet(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return string.Empty;

        var requests = RequestLine.Matches(text);
        if (requests.Count > 0)
        {
            return TrimOneLine(requests[requests.Count - 1].Groups[1].Value, 120);
        }

        var marker = "USER PROMPT:";
        int idx = text.LastIndexOf(marker, StringComparison.OrdinalIgnoreCase);
        if (idx >= 0)
        {
            var after = text[(idx + marker.Length)..].Trim();
            return TrimOneLine(after, 120);
        }

        return TrimOneLine(text, 120);
    }

    private static string TrimOneLine(string text, int maxLen)
    {
        if (string.IsNullOrWhiteSpace(text)) return string.Empty;
        var firstLine = text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim() ?? string.Empty;
        if (firstLine.Length > maxLen)
        {
            return firstLine[..maxLen] + "...";
        }
        return firstLine;
    }

    private static string? GetStringProperty(JsonElement element, params string[] propertyNames)
    {
        foreach (var name in propertyNames)
        {
            if (element.TryGetProperty(name, out var prop))
            {
                if (prop.ValueKind == JsonValueKind.String)
                {
                    return prop.GetString();
                }
                if (prop.ValueKind == JsonValueKind.Array)
                {
                    return string.Join(" ", prop.EnumerateArray().Select(e => e.GetString()).Where(s => !string.IsNullOrEmpty(s)));
                }
            }
        }
        return null;
    }

    private static bool TryGetArrayProperty(JsonElement element, out List<string> items, params string[] propertyNames)
    {
        items = new List<string>();
        foreach (var name in propertyNames)
        {
            if (element.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in prop.EnumerateArray())
                {
                    if (item.ValueKind == JsonValueKind.String)
                    {
                        var s = item.GetString();
                        if (!string.IsNullOrEmpty(s)) items.Add(s);
                    }
                }
                return true;
            }
        }
        return false;
    }

    private static bool TryGetElementProperty(JsonElement element, out JsonElement result, params string[] propertyNames)
    {
        foreach (var name in propertyNames)
        {
            if (element.TryGetProperty(name, out result))
            {
                return true;
            }
        }
        result = default;
        return false;
    }
}
