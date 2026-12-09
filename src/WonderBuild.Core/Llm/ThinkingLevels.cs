using System;
using System.Collections.Generic;

namespace WonderBuild.Core.Llm;

/// <summary>
/// The thinking (reasoning effort) levels a request can run with, lowest first.
/// <para>
/// INVARIANT: this is the one list. The prompt bar, the benchmark window, the profile settings and the leaderboard take
/// their levels and their order from here; a level added here shows everywhere. A picker tied to a profile offers that
/// profile's levels (<see cref="For(ModelProviderConfig?)"/>).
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

    /// <summary>
    /// The levels <paramref name="profile"/>'s model takes, lowest first: <see cref="All"/> without None or Minimal when
    /// the profile says it lacks them (<see cref="ModelProviderConfig.HasNone"/>, <see cref="ModelProviderConfig.HasMinimal"/>).
    /// Every level when there is no profile.
    /// </summary>
    public static IReadOnlyList<string> For(ModelProviderConfig? profile) =>
        profile == null ? All : For(profile.HasNone, profile.HasMinimal);

    /// <inheritdoc cref="For(ModelProviderConfig?)"/>
    public static IReadOnlyList<string> For(bool hasNone, bool hasMinimal)
    {
        if (hasNone && hasMinimal) return All;
        var levels = new List<string>(All.Count);
        foreach (string level in All)
        {
            if (!hasNone && ReferenceEquals(level, None)) continue;
            if (!hasMinimal && ReferenceEquals(level, Minimal)) continue;
            levels.Add(level);
        }
        return levels;
    }

    /// <summary>
    /// <paramref name="level"/> when <paramref name="available"/> has it, else the closest level it has (the higher one
    /// on a tie, as a client without Minimal sends its lowest level that still thinks); the first available level for a
    /// text that is no level.
    /// </summary>
    public static string Nearest(string? level, IReadOnlyList<string> available)
    {
        ArgumentNullException.ThrowIfNull(available);
        if (available.Count == 0) throw new ArgumentException("No thinking level is available.", nameof(available));

        string? known = Canonical(level);
        if (known == null) return available[0];
        foreach (string candidate in available)
        {
            if (string.Equals(candidate, known, StringComparison.OrdinalIgnoreCase)) return candidate;
        }

        int order = OrderOf(known);
        string best = available[0];
        int bestDistance = int.MaxValue;
        foreach (string candidate in available)
        {
            int distance = Math.Abs(OrderOf(candidate) - order);
            if (distance < bestDistance || (distance == bestDistance && OrderOf(candidate) > OrderOf(best)))
            {
                best = candidate;
                bestDistance = distance;
            }
        }
        return best;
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
