using System;
using System.Collections.Generic;
using System.Globalization;

namespace WonderBuild.Core.Llm;

/// <summary>One of a provider's usage windows (e.g. "5h", "weekly", "tokens") and how much of it is used.</summary>
public sealed record ProviderUsageWindow(string Name, double UsedPercent);

/// <summary>
/// A provider's usage limits as its last response reported them in its headers. Nothing is requested for it:
/// the figures ride on the completion responses the app makes anyway.
/// </summary>
public sealed record ProviderUsageLimits(IReadOnlyList<ProviderUsageWindow> Windows, DateTime ObservedAtUtc)
{
    /// <summary>Every usage window by name, e.g. <c>5h=0%;weekly=5%;age=120s</c>, from a gateway that reports them.</summary>
    public const string WindowsHeader = "x-gemini-usage";

    private static readonly string[] _rateLimitKinds = { "tokens", "requests" };

    /// <summary>
    /// Reads the limits from a response's headers: the per-window header when the provider sends one, otherwise
    /// OpenAI's <c>x-ratelimit-limit-*</c> / <c>x-ratelimit-remaining-*</c> pairs. Null when the response carries neither.
    /// </summary>
    public static ProviderUsageLimits? FromHeaders(Func<string, string?> header, DateTime observedAtUtc)
    {
        ArgumentNullException.ThrowIfNull(header);

        var windows = ParseWindowsHeader(header(WindowsHeader));
        if (windows.Count == 0)
        {
            foreach (string kind in _rateLimitKinds)
            {
                if (TryParseNumber(header($"x-ratelimit-limit-{kind}"), out double limit) && limit > 0 &&
                    TryParseNumber(header($"x-ratelimit-remaining-{kind}"), out double remaining))
                {
                    windows.Add(new ProviderUsageWindow(kind, Math.Clamp((limit - remaining) / limit * 100.0, 0.0, 100.0)));
                }
            }
        }

        return windows.Count == 0 ? null : new ProviderUsageLimits(windows, observedAtUtc);
    }

    private static List<ProviderUsageWindow> ParseWindowsHeader(string? value)
    {
        var windows = new List<ProviderUsageWindow>();
        if (string.IsNullOrWhiteSpace(value)) return windows;

        foreach (string part in value.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            int separator = part.IndexOf('=');
            // Entries that are not percentages (the snapshot's age) are not windows.
            if (separator <= 0 || !part.EndsWith('%')) continue;

            if (TryParseNumber(part[(separator + 1)..^1], out double percent))
            {
                windows.Add(new ProviderUsageWindow(part[..separator], Math.Clamp(percent, 0.0, 100.0)));
            }
        }

        return windows;
    }

    private static bool TryParseNumber(string? text, out double value) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
}
