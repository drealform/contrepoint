using System;

namespace WonderBuild.Hands.Host.Core;

/// <summary>
/// Where the core's log lines go (core/logger.ts): <see cref="Sink"/>, set by the host (its log), or nowhere. A line reads
/// "[HH:mm:ss.fff] [LEVEL] [scope] message", the time in UTC.
/// </summary>
public static class Logger
{
    /// <summary>The host's log; null drops the lines.</summary>
    public static volatile Action<string>? Sink;

    public static void Info(string scope, string msg) => Write("INFO", scope, msg);

    public static void Warn(string scope, string msg) => Write("WARN", scope, msg);

    public static void Error(string scope, string msg) => Write("ERROR", scope, msg);

    private static void Write(string level, string scope, string msg)
    {
        var sink = Sink;
        if (sink == null) return;
        sink($"[{DateTime.UtcNow:HH:mm:ss.fff}] [{level}] [{scope}] {msg}");
    }
}
