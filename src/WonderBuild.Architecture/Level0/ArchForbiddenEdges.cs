using System;
using System.Collections.Generic;
using System.Linq;

namespace WonderBuild.Architecture.Level0;

/// <summary>
/// Level 0 dependencies to avoid ("Core should not depend on Presentation"), shown as "Avoid" rules and stored as edge
/// keys (<c>sourceId-&gt;targetId</c>) in <see cref="WorkspaceArchitectureRecord.ForbiddenLevel0Edges"/> (the stored
/// name predates the softer wording).
/// <para>
/// A Level 0 pair is either allowed (the default: <see cref="WorkspaceArchitectureRecord.SubsystemEdges"/> are what the
/// code references now) or to avoid (a muted rose hint when code references it). A rule is a hint, never a block:
/// marking a pair removes it from the drawn edges, and plans and code generation are told to prefer not adding it.
/// Only Level 0 subsystems take part; package, naming and cycle rules belong in the repository's own architecture
/// tests.
/// </para>
/// </summary>
public static class ArchForbiddenEdges
{
    public static string Key(string sourceId, string targetId) => $"{sourceId}->{targetId}";

    public static HashSet<string> KeysOf(WorkspaceArchitectureRecord? record) =>
        new(record?.ForbiddenLevel0Edges ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase);

    public static bool IsForbidden(WorkspaceArchitectureRecord? record, string sourceId, string targetId) =>
        record?.ForbiddenLevel0Edges is { Count: > 0 } keys &&
        keys.Contains(Key(sourceId, targetId), StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Forbids <paramref name="sourceId"/> → <paramref name="targetId"/>: adds the key and drops the pair from the drawn
    /// edges, so existing references show as avoid hints. Returns the same instance
    /// when nothing changes (unknown or identical ids, or already forbidden).
    /// </summary>
    public static WorkspaceArchitectureRecord Forbid(WorkspaceArchitectureRecord record, string sourceId, string targetId)
    {
        ArgumentNullException.ThrowIfNull(record);
        if (string.IsNullOrWhiteSpace(sourceId) || string.IsNullOrWhiteSpace(targetId) ||
            string.Equals(sourceId, targetId, StringComparison.OrdinalIgnoreCase))
        {
            return record;
        }

        var source = record.Subsystems.FirstOrDefault(s => string.Equals(s.Id, sourceId, StringComparison.OrdinalIgnoreCase));
        var target = record.Subsystems.FirstOrDefault(s => string.Equals(s.Id, targetId, StringComparison.OrdinalIgnoreCase));
        if (source == null || target == null) return record;

        string key = Key(source.Id, target.Id);
        var keys = (record.ForbiddenLevel0Edges ?? Array.Empty<string>()).ToList();
        if (keys.Contains(key, StringComparer.OrdinalIgnoreCase)) return record;
        keys.Add(key);

        return record with
        {
            ForbiddenLevel0Edges = keys,
            SubsystemEdges = record.SubsystemEdges
                .Where(e => !string.Equals(Key(e.SourceId, e.TargetId), key, StringComparison.OrdinalIgnoreCase))
                .ToList(),
            UpdatedAtUtc = DateTime.UtcNow
        };
    }

    /// <summary>Removes the rule; the pair is allowed again (drawn from the next refresh). Same instance when absent.</summary>
    public static WorkspaceArchitectureRecord Unforbid(WorkspaceArchitectureRecord record, string edgeKey)
    {
        ArgumentNullException.ThrowIfNull(record);
        var keys = record.ForbiddenLevel0Edges ?? Array.Empty<string>();
        if (!keys.Contains(edgeKey, StringComparer.OrdinalIgnoreCase)) return record;
        return record with
        {
            ForbiddenLevel0Edges = keys.Where(k => !string.Equals(k, edgeKey, StringComparison.OrdinalIgnoreCase)).ToList(),
            UpdatedAtUtc = DateTime.UtcNow
        };
    }

    /// <summary>"Core must not depend on Presentation" for every rule whose subsystems still exist, in stored order.</summary>
    public static IReadOnlyList<(string Key, string SourceId, string TargetId, string Text)> Describe(WorkspaceArchitectureRecord? record)
    {
        var result = new List<(string, string, string, string)>();
        if (record?.ForbiddenLevel0Edges is not { Count: > 0 } keys) return result;

        var titleById = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var sub in record.Subsystems) titleById.TryAdd(sub.Id, sub.Title);

        foreach (var key in keys)
        {
            int arrow = key.IndexOf("->", StringComparison.Ordinal);
            if (arrow <= 0) continue;
            string src = key[..arrow];
            string tgt = key[(arrow + 2)..];
            if (!titleById.TryGetValue(src, out var srcTitle) || !titleById.TryGetValue(tgt, out var tgtTitle)) continue;
            result.Add((key, src, tgt, $"{srcTitle} should not depend on {tgtTitle}"));
        }
        return result;
    }
}
