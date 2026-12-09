using System;

namespace WonderBuild.Core.Llm.Providers;

/// <summary>
/// What a provider client reports when the model stopped at its output limit. The cut answer is still handed on (a
/// caller may use it: Phase 0 retries a truncated file list, an Ask is readable up to the cut), so the stop reason is
/// said in the run's log instead of being dropped: without it a cut-off answer looks like a complete one.
/// </summary>
internal static class OutputLimitNotice
{
    /// <summary>Anthropic's <c>max_tokens</c>, an OpenAI-compatible <c>length</c> and Gemini's <c>MAX_TOKENS</c>.</summary>
    public static bool IsOutputLimit(string? stopReason) =>
        string.Equals(stopReason, "max_tokens", StringComparison.OrdinalIgnoreCase)
        || string.Equals(stopReason, "length", StringComparison.OrdinalIgnoreCase);

    public static string Text(string providerId, string? stopReason) =>
        $"[{DateTime.Now:HH:mm:ss.fff}] [OUTPUT LIMIT] Provider '{providerId}' stopped at the model's output limit (stop reason {stopReason}); the answer is cut off.";

    /// <summary>
    /// A stream chunk that carries only the notice and the stop reason: no text, so it is neither content nor part of
    /// the answer.
    /// </summary>
    public static LlmStreamChunk Chunk(string providerId, string? stopReason) =>
        new(null, LogMessage: Text(providerId, stopReason), StopReason: stopReason);
}
