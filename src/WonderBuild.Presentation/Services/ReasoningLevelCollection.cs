using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using WonderBuild.Core.Llm;

namespace WonderBuild.Presentation.Services;

/// <summary>Keeps a picker's level list equal to a profile's levels (<see cref="ThinkingLevels.For(ModelProviderConfig?)"/>).</summary>
public static class ReasoningLevelCollection
{
    /// <summary>
    /// Makes <paramref name="target"/> hold <paramref name="levels"/>, in <see cref="ThinkingLevels.All"/>'s order,
    /// changing only the levels that differ. The new levels are added first, then <paramref name="beforeRemove"/> runs,
    /// then the old ones go: a picker bound to the list can move its choice to a new level before its own disappears,
    /// so it never sees a choice missing from the list (a WPF ComboBox writes back null then). Returns whether it changed.
    /// </summary>
    public static bool Sync(ObservableCollection<string> target, IReadOnlyList<string> levels, Action? beforeRemove = null)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(levels);

        bool changed = false;
        foreach (string level in levels)
        {
            if (target.Contains(level)) continue;
            int order = ThinkingLevels.OrderOf(level);
            int at = 0;
            while (at < target.Count && ThinkingLevels.OrderOf(target[at]) < order) at++;
            target.Insert(at, level);
            changed = true;
        }

        beforeRemove?.Invoke();

        for (int i = target.Count - 1; i >= 0; i--)
        {
            if (Contains(levels, target[i])) continue;
            target.RemoveAt(i);
            changed = true;
        }

        return changed;
    }

    private static bool Contains(IReadOnlyList<string> levels, string level)
    {
        foreach (string candidate in levels)
        {
            if (string.Equals(candidate, level, StringComparison.Ordinal)) return true;
        }
        return false;
    }
}
