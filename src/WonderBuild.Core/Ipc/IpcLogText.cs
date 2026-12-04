using System;

namespace WonderBuild.Core.Ipc;

/// <summary>
/// Shortens IPC bodies for the log. Full bodies are logged only when the environment variable
/// <c>WONDERBUILD_IPC_TRACE=1</c> is set before start (read once).
/// </summary>
internal static class IpcLogText
{
    public const int PreviewChars = 1024;
    public const string TraceVariable = "WONDERBUILD_IPC_TRACE";

    public static readonly bool FullTrace =
        string.Equals(Environment.GetEnvironmentVariable(TraceVariable), "1", StringComparison.Ordinal);

    /// <summary>The body for a log line: whole under <see cref="FullTrace"/>, otherwise <see cref="Preview"/>.</summary>
    public static string ForLog(string text) => FullTrace ? text : Preview(text, PreviewChars);

    /// <summary>The first <paramref name="maxChars"/> chars, then "…(+N chars)" when cut; never splits a surrogate pair.</summary>
    public static string Preview(string text, int maxChars)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentOutOfRangeException.ThrowIfNegative(maxChars);
        if (text.Length <= maxChars) return text;

        int cut = maxChars > 0 && char.IsHighSurrogate(text[maxChars - 1]) ? maxChars - 1 : maxChars;
        return string.Concat(text.AsSpan(0, cut), $"…(+{text.Length - cut} chars)");
    }
}
