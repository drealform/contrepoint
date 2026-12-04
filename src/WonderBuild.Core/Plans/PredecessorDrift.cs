using System;
using System.Collections.Generic;
using System.Linq;
using WonderBuild.Core.History;
using WonderBuild.Core.Models;

namespace WonderBuild.Core.Plans;

/// <summary>
/// The predecessor drift check (decisions 43, 44; docs/plan-feature.md, step 2.7): what a task received of a task it
/// needs, compared change by change with that task's final changes. One comparator gives both the stale causes and the
/// warnings. Part of chaining: deleted with it.
/// </summary>
public static class PredecessorDrift
{
    /// <summary>
    /// The differences between what a task received of task <paramref name="neededTaskId"/> (number
    /// <paramref name="neededNumber"/> in the plan) and that task's final change set <paramref name="final"/>. Empty: the
    /// task built on exactly what the needed task delivers.
    /// </summary>
    public static IReadOnlyList<PredecessorDriftCause> Compare(PredecessorFingerprint received, Guid neededTaskId, int neededNumber, TaskGraphSnapshot final)
    {
        ArgumentNullException.ThrowIfNull(received);
        ArgumentNullException.ThrowIfNull(final);

        var finalById = PredecessorDeltaPrompt.QueueChanges(final)
            .GroupBy(c => new ScopedMutationId(c.Change.ScopeId, c.Change.MutationId))
            .ToDictionary(g => g.Key, g => g.First());
        var receivedById = received.Changes
            .Where(r => r.NeededTaskId == neededTaskId)
            .GroupBy(r => new ScopedMutationId(r.ScopeId, r.MutationId))
            .ToDictionary(g => g.Key, g => g.First());

        var causes = new List<PredecessorDriftCause>();
        foreach (var (id, sent) in receivedById)
        {
            if (!finalById.TryGetValue(id, out var now) || PredecessorDeltaPrompt.IsDiscarded(now.Change))
            {
                causes.Add(new(PredecessorDriftKind.Discarded, $"Task {neededNumber}'s change {Name(sent)} was discarded after this task used it."));
            }
            else if (PredecessorDeltaPrompt.ContentHash(now) != sent.ContentHash)
            {
                causes.Add(new(PredecessorDriftKind.Changed, $"Task {neededNumber}'s change {Name(sent)} changed after this task used it."));
            }
            else if (sent.State != nameof(MutationState.Applied) && now.Change.State == MutationState.Applied && now.Change.IsMarkedDone)
            {
                causes.Add(new(PredecessorDriftKind.MarkedDone,
                    $"Task {neededNumber}'s change {Name(sent)} was marked done without being applied: check the file has it."));
            }
        }

        foreach (var (id, now) in finalById)
        {
            if (receivedById.ContainsKey(id) || PredecessorDeltaPrompt.IsDiscarded(now.Change)) continue;
            causes.Add(new(PredecessorDriftKind.Unseen, $"Task {neededNumber}'s change {Name(now.Target?.TargetSymbol, now.Target?.FilePath)} was added after this task started; it never saw it."));
        }

        return causes;
    }

    /// <summary>
    /// For a failed apply in <paramref name="task"/>'s session: per file that also received changes of the tasks it
    /// needs, a hint naming them (decision 44's conflict hint). Empty when the task received none.
    /// </summary>
    public static IReadOnlyDictionary<string, string> ConflictHints(PlanRecord plan, PlannedTask task)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(task);

        var hints = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (task.ReceivedPredecessors is not { } received) return hints;

        var numbers = plan.Tasks.OrderBy(t => t.Order).Select((t, i) => (t.Id, Number: i + 1)).ToDictionary(x => x.Id, x => x.Number);
        foreach (var file in received.Changes.Where(c => !string.IsNullOrWhiteSpace(c.FilePath)).GroupBy(c => NormalizePath(c.FilePath!), StringComparer.OrdinalIgnoreCase))
        {
            var names = file.Select(c => $"task {numbers.GetValueOrDefault(c.NeededTaskId)}'s change {c.Symbol ?? c.FilePath}").Distinct().ToList();
            hints[file.Key] = $"This file also has {string.Join(", ", names)}: check {(names.Count == 1 ? "it was" : "they were")} applied as generated.";
        }

        return hints;
    }

    /// <summary>The key <see cref="ConflictHints"/> uses for a file: forward slashes, no leading "/".</summary>
    public static string NormalizePath(string path) => path.Replace('\\', '/').TrimStart('/');

    private static string Name(ReceivedPredecessorChange change) => Name(change.Symbol, change.FilePath);

    private static string Name(string? symbol, string? file)
    {
        string? path = file?.Replace('\\', '/');
        return (string.IsNullOrWhiteSpace(symbol), string.IsNullOrWhiteSpace(path)) switch
        {
            (false, false) => $"{symbol!.Trim()} in {path}",
            (false, true) => symbol!.Trim(),
            (true, false) => path!,
            _ => "(unnamed)"
        };
    }
}
