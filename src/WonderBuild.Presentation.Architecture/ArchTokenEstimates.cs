using System;
using System.Collections.Generic;
using System.Linq;

namespace WonderBuild.Presentation.Architecture;

/// <summary>
/// The paid calls' token estimates, cached: an estimate builds the whole prompt the click would send, and the shell and
/// inspector ask for it on every redraw. One entry per call kind and target (a project, a room, an area), kept while
/// what the prompt is built from is the same: the same symbol map and source (by reference: a new record or report is a
/// new source) and the same stamp (the model, the effort, the files sent, the focus text…). Cleared with the workspace.
/// </summary>
internal sealed class ArchTokenEstimates
{
    private readonly Dictionary<(string Kind, string Target), Entry> _entries = new();

    private sealed record Entry(object? Map, object? Source, string Stamp, int Tokens);

    /// <summary>The cached estimate of <paramref name="kind"/> for <paramref name="target"/>, or a new one from <paramref name="estimate"/>.</summary>
    /// <param name="map">The symbol map the prompt reads (compared by reference).</param>
    /// <param name="source">The record, project or report the prompt reads (by reference); null when the stamp says it all.</param>
    /// <param name="stamp">Everything else the prompt is built from, as text; null: never cached.</param>
    public int Get(string kind, string target, object? map, object? source, string? stamp, Func<int> estimate)
    {
        var key = (kind, target.ToLowerInvariant());
        if (stamp != null && _entries.TryGetValue(key, out var cached) &&
            ReferenceEquals(cached.Map, map) && ReferenceEquals(cached.Source, source) && string.Equals(cached.Stamp, stamp, StringComparison.Ordinal))
        {
            return cached.Tokens;
        }
        int tokens = estimate();
        if (stamp != null) _entries[key] = new Entry(map, source, stamp, tokens);
        return tokens;
    }

    public void Clear() => _entries.Clear();

    /// <summary>Drops the estimates built from a symbol map: a new map makes them stale, and they must not keep the old one alive.</summary>
    public void ForgetMapped()
    {
        foreach (var key in _entries.Where(e => e.Value.Map != null).Select(e => e.Key).ToList())
        {
            _entries.Remove(key);
        }
    }

    /// <summary>An estimate holds <paramref name="map"/> (test hook).</summary>
    internal bool Holds(object map) => _entries.Values.Any(e => ReferenceEquals(e.Map, map));
}
