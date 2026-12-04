using System;
using System.Collections.Generic;
using Serilog;

namespace WonderBuild.Presentation.Staging.Services;

/// <summary>
/// Follows a change's needs, and the needs of those, to the first unapplied file creation. Only declared needs are
/// followed: list order and sharing a file add nothing, so a change that needs nothing is never blocked.
/// </summary>
public static class PrerequisiteChain
{
    public static T? FindBlockingFileCreation<T>(
        T start,
        Func<T, string> idOf,
        Func<string, T?> findById,
        Func<T, IReadOnlyList<string>> needsOf,
        Func<T, bool> isUnappliedFileCreation)
        where T : class
    {
        // Compared by id, not reference: the caller's item may be an older copy of the one findById returns.
        string startId = idOf(start);
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var pending = new Queue<string>(needsOf(start));

        while (pending.Count > 0)
        {
            string id = pending.Dequeue();
            // A change that needs itself (directly or through a cycle) cannot wait for itself: that need is ignored.
            if (string.Equals(id, startId, StringComparison.OrdinalIgnoreCase))
            {
                // Debug, not Warning: the chain is walked on every staging refresh, so the slip would repeat each time.
                Log.Debug("[PrerequisiteChain] Change '{Id}' needs itself through its needs chain; that need is ignored.", id);
                continue;
            }
            if (!visited.Add(id)) continue;

            var needed = findById(id);
            if (needed == null) continue;
            if (isUnappliedFileCreation(needed)) return needed;

            foreach (var next in needsOf(needed)) pending.Enqueue(next);
        }

        return null;
    }
}
