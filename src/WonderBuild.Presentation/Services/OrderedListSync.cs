using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;

namespace WonderBuild.Presentation.Services;

/// <summary>Keeps a picker's list equal to a source list, in the source's order, changing only what differs.</summary>
public static class OrderedListSync
{
    /// <summary>
    /// Makes <paramref name="target"/> hold <paramref name="items"/> in that order: an item already in place is left
    /// alone, one elsewhere in the list is moved, a new one inserted, and the rest removed. When the lists match nothing
    /// is raised, so an open picker bound to the list keeps its rows (a Clear and refill collapsed and redrew its popup).
    /// Returns whether it changed.
    /// </summary>
    public static bool Sync(ObservableCollection<string> target, IReadOnlyList<string> items)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(items);

        bool changed = false;
        for (int i = 0; i < items.Count; i++)
        {
            string item = items[i];
            if (i < target.Count && string.Equals(target[i], item, StringComparison.Ordinal)) continue;
            int at = -1;
            for (int j = i + 1; j < target.Count; j++)
            {
                if (string.Equals(target[j], item, StringComparison.Ordinal)) { at = j; break; }
            }
            if (at >= 0) target.Move(at, i);
            else target.Insert(i, item);
            changed = true;
        }
        while (target.Count > items.Count)
        {
            target.RemoveAt(target.Count - 1);
            changed = true;
        }
        return changed;
    }
}
