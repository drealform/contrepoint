using System;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace WonderBuild.Core.Llm;

internal static class JsonExtraction
{
    public static bool TryDeserializeBalancedJson<T>(
        string rawContent,
        JsonTypeInfo<T> jsonTypeInfo,
        Func<T, int> scoreCandidate,
        [NotNullWhen(true)] out T? value,
        out string? error)
    {
        ArgumentNullException.ThrowIfNull(jsonTypeInfo);

        value = default;
        error = null;

        if (string.IsNullOrWhiteSpace(rawContent))
        {
            error = "Empty response payload.";
            return false;
        }

        var text = rawContent.Trim();

        if (text.StartsWith("```"))
        {
            int firstNewline = text.IndexOf('\n');
            if (firstNewline != -1) text = text[(firstNewline + 1)..];
            int lastFence = text.LastIndexOf("```", StringComparison.Ordinal);
            if (lastFence != -1) text = text[..lastFence];
            text = text.Trim();
        }

        T? bestValue = default;
        int bestScore = -1;

        // 1. Whole-payload stabilized repair path (primary: avoids brace truncation on malformed unescaped strings)
        try
        {
            string repairedWhole = JsonStabilizer.Repair(text);
            int start = repairedWhole.IndexOf('{');
            int end = repairedWhole.LastIndexOf('}');
            if (start != -1 && end > start)
            {
                string wholeCandidate = repairedWhole.Substring(start, end - start + 1);
                var parsed = JsonSerializer.Deserialize(wholeCandidate, jsonTypeInfo);
                if (parsed != null)
                {
                    int score = scoreCandidate(parsed);
                    if (score > bestScore)
                    {
                        bestValue = parsed;
                        bestScore = score;
                    }
                }
            }
        }
        catch
        {
            // Fall through to slice scanning
        }

        // 2. Scan balanced block candidates for embedded objects in conversational prose.
        // Braces inside JSON string values (e.g. code payloads) are skipped: candidates
        // sliced from mid-string are guaranteed-invalid and only burn parse attempts.
        var stringMask = BuildStringMask(text);
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] != '{' || stringMask[i]) continue;

            int end = FindMatchingBrace(text, i);
            if (end <= i) continue;

            string candidate = text.Substring(i, end - i + 1);

            // 1. Direct deserialize fast path
            try
            {
                var parsed = JsonSerializer.Deserialize(candidate, jsonTypeInfo);
                if (parsed != null)
                {
                    int score = scoreCandidate(parsed);
                    if (score > bestScore)
                    {
                        bestValue = parsed;
                        bestScore = score;
                    }
                    continue;
                }
            }
            catch
            {
                // Fall through to stabilization repair
            }

            // 2. Fault-tolerant stabilization fallback
            try
            {
                string repaired = JsonStabilizer.Repair(candidate);
                var parsed = JsonSerializer.Deserialize(repaired, jsonTypeInfo);
                if (parsed != null)
                {
                    int score = scoreCandidate(parsed);
                    if (score > bestScore)
                    {
                        bestValue = parsed;
                        bestScore = score;
                    }
                }
            }
            catch
            {
                // Continue scanning
            }
        }

        // 3. Whole-payload repair fallback for truncated or bracket-unbalanced outputs
        if (bestScore <= 0 || bestValue == null)
        {
            try
            {
                string repaired = JsonStabilizer.Repair(text);
                int start = repaired.IndexOf('{');
                int end = repaired.LastIndexOf('}');
                if (start != -1 && end > start)
                {
                    string candidate = repaired.Substring(start, end - start + 1);
                    var parsed = JsonSerializer.Deserialize(candidate, jsonTypeInfo);
                    if (parsed != null)
                    {
                        int score = scoreCandidate(parsed);
                        if (score > 0)
                        {
                            bestValue = parsed;
                            bestScore = score;
                        }
                    }
                }
            }
            catch
            {
                // Exhausted
            }
        }

        if (bestScore > 0 && bestValue != null)
        {
            value = bestValue;
            return true;
        }

        error = "No valid JSON object found in response.";
        return false;
    }

    public static bool TryDeserializeBalancedJson<T>(
        string rawContent,
        JsonSerializerOptions options,
        Func<T, int> scoreCandidate,
        [NotNullWhen(true)] out T? value,
        out string? error)
    {
        ArgumentNullException.ThrowIfNull(options);

        var typeInfo = options.TypeInfoResolver != null ? options.GetTypeInfo(typeof(T)) as JsonTypeInfo<T> : null;
        if (typeInfo != null)
        {
            return TryDeserializeBalancedJson(rawContent, typeInfo, scoreCandidate, out value, out error);
        }

        value = default;
        error = null;

        if (string.IsNullOrWhiteSpace(rawContent))
        {
            error = "Empty response payload.";
            return false;
        }

        var text = rawContent.Trim();

        if (text.StartsWith("```"))
        {
            int firstNewline = text.IndexOf('\n');
            if (firstNewline != -1) text = text[(firstNewline + 1)..];
            int lastFence = text.LastIndexOf("```", StringComparison.Ordinal);
            if (lastFence != -1) text = text[..lastFence];
            text = text.Trim();
        }

        T? bestValue = default;
        int bestScore = -1;

        // 1. Whole-payload stabilized repair path (primary: avoids brace truncation on malformed unescaped strings)
        try
        {
            string repairedWhole = JsonStabilizer.Repair(text);
            int start = repairedWhole.IndexOf('{');
            int end = repairedWhole.LastIndexOf('}');
            if (start != -1 && end > start)
            {
                string wholeCandidate = repairedWhole.Substring(start, end - start + 1);
                var parsed = JsonSerializer.Deserialize<T>(wholeCandidate, options);
                if (parsed != null)
                {
                    int score = scoreCandidate(parsed);
                    if (score > bestScore)
                    {
                        bestValue = parsed;
                        bestScore = score;
                    }
                }
            }
        }
        catch
        {
            // Fall through to slice scanning
        }

        // 2. Scan balanced block candidates for embedded objects in conversational prose.
        // Braces inside JSON string values (e.g. code payloads) are skipped: candidates
        // sliced from mid-string are guaranteed-invalid and only burn parse attempts.
        var stringMask = BuildStringMask(text);
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] != '{' || stringMask[i]) continue;

            int end = FindMatchingBrace(text, i);
            if (end <= i) continue;

            string candidate = text.Substring(i, end - i + 1);

            // 1. Direct deserialize fast path
            try
            {
                var parsed = JsonSerializer.Deserialize<T>(candidate, options);
                if (parsed != null)
                {
                    int score = scoreCandidate(parsed);
                    if (score > bestScore)
                    {
                        bestValue = parsed;
                        bestScore = score;
                    }
                    continue;
                }
            }
            catch
            {
                // Fall through to stabilization repair
            }

            // 2. Fault-tolerant stabilization fallback
            try
            {
                string repaired = JsonStabilizer.Repair(candidate);
                var parsed = JsonSerializer.Deserialize<T>(repaired, options);
                if (parsed != null)
                {
                    int score = scoreCandidate(parsed);
                    if (score > bestScore)
                    {
                        bestValue = parsed;
                        bestScore = score;
                    }
                }
            }
            catch
            {
                // Continue scanning
            }
        }

        // 3. Whole-payload repair fallback for truncated or bracket-unbalanced outputs
        if (bestScore <= 0 || bestValue == null)
        {
            try
            {
                string repaired = JsonStabilizer.Repair(text);
                int start = repaired.IndexOf('{');
                int end = repaired.LastIndexOf('}');
                if (start != -1 && end > start)
                {
                    string candidate = repaired.Substring(start, end - start + 1);
                    var parsed = JsonSerializer.Deserialize<T>(candidate, options);
                    if (parsed != null)
                    {
                        int score = scoreCandidate(parsed);
                        if (score > 0)
                        {
                            bestValue = parsed;
                            bestScore = score;
                        }
                    }
                }
            }
            catch
            {
                // Exhausted
            }
        }

        if (bestScore > 0 && bestValue != null)
        {
            value = bestValue;
            return true;
        }

        error = "No valid JSON object found in response.";
        return false;
    }

    private static bool[] BuildStringMask(string text)
    {
        var mask = new bool[text.Length];
        bool inString = false;
        bool escape = false;

        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];

            if (inString)
            {
                mask[i] = true;
                if (escape)
                {
                    escape = false;
                    continue;
                }
                if (c == '\\')
                {
                    escape = true;
                    continue;
                }
                if (c == '"')
                {
                    inString = false;
                }
                continue;
            }

            if (c == '"')
            {
                inString = true;
                mask[i] = true;
            }
        }

        return mask;
    }

    private static int FindMatchingBrace(string text, int startIndex)
    {
        int depth = 0;
        bool inString = false;
        bool escape = false;

        for (int i = startIndex; i < text.Length; i++)
        {
            char c = text[i];

            if (inString)
            {
                if (escape)
                {
                    escape = false;
                    continue;
                }

                if (c == '\\')
                {
                    escape = true;
                    continue;
                }

                if (c == '"')
                {
                    inString = false;
                }

                continue;
            }

            if (c == '"')
            {
                inString = true;
                continue;
            }

            if (c == '{')
            {
                depth++;
            }
            else if (c == '}')
            {
                depth--;
                if (depth == 0)
                {
                    return i;
                }
            }
        }

        return -1;
    }
}
