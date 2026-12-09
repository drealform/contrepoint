using System;
using System.Collections.Generic;

namespace WonderBuild.Core.Llm;

/// <summary>
/// The thinking (reasoning effort) levels a request can run with, lowest first.
/// <para>
/// INVARIANT: this is the one list. The prompt bar, the benchmark window, the profile settings and the leaderboard take
/// their levels and their order from here; a level added here shows everywhere.
/// </para>
/// <para>
/// <see cref="Minimal"/> is for models that cannot turn thinking off: OpenAI's "minimal" on the models that have it,
/// and the lowest level of Meta's API, which rejects "none". Each provider client decides what it sends for a level;
/// one without a minimal sends its lowest level that still thinks.
/// </para>
/// </summary>
public static class ThinkingLevels
{
    public const string None = "None";
    public const string Minimal = "Minimal";
    public const string Low = "Low";
    public const string Medium = "Medium";
    public const string High = "High";

    public static IReadOnlyList<string> All { get; } = new[] { None, Minimal, Low, Medium, High };

    /// <summary>The level in its usual spelling ("Minimal" for " minimal "); null for a text that is no level.</summary>
    public static string? Canonical(string? level)
    {
        if (string.IsNullOrWhiteSpace(level)) return null;
        string trimmed = level.Trim();
        foreach (string known in All)
        {
            if (string.Equals(known, trimmed, StringComparison.OrdinalIgnoreCase)) return known;
        }
        return null;
    }

    /// <summary>The level's place in <see cref="All"/> (0 for None); the list's length for a text that is no level.</summary>
    public static int OrderOf(string? level)
    {
        string? known = Canonical(level);
        for (int i = 0; i < All.Count; i++)
        {
            if (ReferenceEquals(All[i], known)) return i;
        }
        return All.Count;
    }
}
