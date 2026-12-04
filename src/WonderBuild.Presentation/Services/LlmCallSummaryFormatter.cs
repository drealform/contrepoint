using System;
using System.Collections.Generic;
using System.Linq;
using WonderBuild.Core.History;
using WonderBuild.Core.Telemetry;

namespace WonderBuild.Presentation.Services;

/// <summary>
/// One-line description of the LLM calls a phase made, e.g.
/// "gpt-6-luna · Medium · JSON · 12.4s · in 4,812 / out 962 / cached 0" or, for retries and batches,
/// "3 calls (1 failed) · flash · Low · tools · 21.0s · …".
/// </summary>
public static class LlmCallSummaryFormatter
{
    public static string Format(IReadOnlyCollection<TaskLlmCallRecord> calls)
    {
        ArgumentNullException.ThrowIfNull(calls);
        if (calls.Count == 0) return string.Empty;

        var parts = new List<string>(6);
        if (calls.Count > 1)
        {
            int failed = calls.Count(c => !c.Succeeded);
            parts.Add(failed > 0 ? $"{calls.Count} calls ({failed} failed)" : $"{calls.Count} calls");
        }
        else if (!calls.First().Succeeded)
        {
            parts.Add("failed");
        }

        parts.Add(Distinct(calls, c => c.ModelName));
        parts.Add(Distinct(calls, c => string.IsNullOrWhiteSpace(c.ReasoningEffort) ? "thinking off" : Capitalize(c.ReasoningEffort!)));

        string mode = Distinct(calls, c => DescribeMode(c.OutputMode));
        if (mode.Length > 0) parts.Add(mode);

        parts.Add($"{calls.Sum(c => c.ElapsedMs) / 1000.0:0.0}s");
        parts.Add($"in {calls.Sum(c => (long)c.InputTokens):N0} / out {calls.Sum(c => (long)c.OutputTokens):N0} / cached {calls.Sum(c => (long)c.CachedTokens):N0}");
        return string.Join(" · ", parts.Where(p => p.Length > 0));
    }

    private static string DescribeMode(string outputMode) => outputMode switch
    {
        LlmOutputModes.Tools => "tools",
        LlmOutputModes.Json => "JSON",
        _ => string.Empty
    };

    private static string Distinct(IEnumerable<TaskLlmCallRecord> calls, Func<TaskLlmCallRecord, string> selector) =>
        string.Join(" / ", calls.Select(selector).Where(v => v.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase));

    private static string Capitalize(string value) =>
        value.Length == 0 ? value : char.ToUpperInvariant(value[0]) + value[1..].ToLowerInvariant();
}
