using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using WonderBuild.Core.Models;
using WonderBuild.Presentation.Staging.ViewModels.Graph;
using WonderBuild.Presentation.Common;

namespace WonderBuild.Presentation.Staging.Services;

public static class StagingGraphEvaluator
{
    public static void RefreshPrerequisiteLocks(IReadOnlyList<MutationVertex> queue)
    {
        if (queue == null || queue.Count == 0) return;

        bool anyUnappliedCreateFile = false;
        var byId = new Dictionary<string, MutationVertex>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < queue.Count; i++)
        {
            var item = queue[i];
            byId.TryAdd(item.Id, item);
            if (item.IsCreateFile && !item.IsApplied) anyUnappliedCreateFile = true;
        }

        for (int i = 0; i < queue.Count; i++)
        {
            var vertex = queue[i];
            var blocking = anyUnappliedCreateFile && vertex.DependsOn.Count > 0
                ? PrerequisiteChain.FindBlockingFileCreation(
                    vertex,
                    v => v.Id,
                    id => byId.GetValueOrDefault(id),
                    v => v.DependsOn,
                    v => v.IsCreateFile && !v.IsApplied)
                : null;

            vertex.IsLockedByPrerequisite = blocking != null;
            vertex.PrerequisiteLockMessage = blocking != null
                ? $"{SymbolGlyphs.Locked} Locked: Awaiting '{Path.GetFileName(blocking.FilePath)}'"
                : null;
            vertex.ManualNeedHint = OpenManualNeed(vertex, byId) is { } manual
                ? $"Needs '{manual.TargetSymbol}' done by hand first"
                : null;
        }
    }

    /// <summary>
    /// The first Manual change <paramref name="vertex"/> needs that is still open. Only a hint, never a lock: applying the
    /// code first and doing the work by hand afterwards is a normal way to work.
    /// </summary>
    private static MutationVertex? OpenManualNeed(MutationVertex vertex, IReadOnlyDictionary<string, MutationVertex> byId)
    {
        if (!ApplyCursor.IsOpen(vertex)) return null;
        return vertex.DependsOn
            .Select(id => byId.GetValueOrDefault(id))
            .FirstOrDefault(need => need is { IsManual: true } && !ReferenceEquals(need, vertex) && ApplyCursor.IsOpen(need));
    }

    public static void RefreshCompletion(StagingGraph? graph, IReadOnlyList<MutationVertex> queue)
    {
        if (graph == null) return;

        foreach (var lane in graph.Vertices.OfType<FileGroupVertex>()) lane.RefreshManualSummary();

        var alternatives = graph.Vertices.OfType<AlternativesHubVertex>().FirstOrDefault()?.AllAlternatives
                           ?? graph.Vertices.OfType<AlternativeVertex>().ToList();

        foreach (var alt in alternatives) alt.NotifyDoneChanged();

        bool anyAltDone = alternatives.Count > 0 && alternatives.Any(a => a.IsDone);
        if (graph.Vertices.OfType<AlternativesHubVertex>().FirstOrDefault() is { } hub)
        {
            hub.IsDone = anyAltDone;
        }

        if (graph.Vertices.OfType<ChangeSetRootVertex>().FirstOrDefault() is { } root)
        {
            bool allQueueDone = queue.Count > 0 &&
                                queue.All(m => m.IsApplied || m.IsRejected || m.State == MutationState.Skipped);
            // The counts come from what made it done: the queue, else the first alternative whose changes all settled.
            var settled = allQueueDone ? queue
                : alternatives.FirstOrDefault(a => a.IsDone)?.MutationVertices as IReadOnlyCollection<MutationVertex> ?? Array.Empty<MutationVertex>();
            root.UpdateSettledCounts(
                settled.Count(m => m.IsApplied),
                settled.Count(m => m.IsRejected),
                settled.Count(m => !m.IsApplied && !m.IsRejected && m.State == MutationState.Skipped));
            root.IsDone = anyAltDone || allQueueDone;
            root.UpdateUnloadedMutationsState(queue.Count(m => !m.IsLoaded && !m.IsSynthesizing && m.State != MutationState.Error));
            root.FailedMutationsCount = queue.Count(WonderBuild.Presentation.Staging.Coordination.SynthesisResults.IsFailed);
        }
    }

    /// <summary>
    /// Marks the next change to apply (<see cref="MutationVertex.IsNextToApply"/>): the first open change after
    /// <paramref name="after"/> in <paramref name="queue"/>, never an armed one. The root card's Arm next follows it.
    /// <paramref name="allChanges"/> lets a change of a branch no longer active drop its mark.
    /// </summary>
    public static void RefreshNextToApply(StagingGraph? graph, IReadOnlyList<MutationVertex> queue, IEnumerable<MutationVertex> allChanges, ScopedMutationId? after)
    {
        ArgumentNullException.ThrowIfNull(queue);
        ArgumentNullException.ThrowIfNull(allChanges);

        var next = ApplyCursor.Next(queue, ApplyCursor.IndexOf(queue, after));
        if (next is { IsArmed: true }) next = null;

        foreach (var change in allChanges)
        {
            change.IsNextToApply = ReferenceEquals(change, next);
        }

        if (graph?.Vertices.OfType<ChangeSetRootVertex>().FirstOrDefault() is { } root)
        {
            root.UpdateNextToApply(next, queue.Count(ApplyCursor.IsOpen), queue.Any(m => m.IsArmed));
        }
    }

    public static List<MutationItemState> ProjectToDomain(IReadOnlyList<MutationVertex> queue)
    {
        int sequence = 1;
        return queue.Select(v => WithEngineDecisions(v.ToDomainItem(sequence++), v)).ToList();
    }

    /// <summary>
    /// INVARIANT: a sync loses nothing the engine decided. The engine's items are rebuilt from the vertices, and three
    /// facts exist nowhere else: the block by a discarded prerequisite with its reason, a conflict's reason, and that a
    /// change was applied by the user's word (Mark Done). The vertex shows each of them, so they are read back from it;
    /// dropped, the engine's next update of the change would clear them on the vertex too.
    /// </summary>
    private static MutationItemState WithEngineDecisions(MutationItemState item, MutationVertex vertex) => item with
    {
        IsBlockedByDiscardedPrerequisite = vertex.IsBlockedByDiscardedPrerequisite,
        StateReason = vertex.IsBlockedByDiscardedPrerequisite ? vertex.DiscardedPrerequisiteWarning
            : item.State == MutationLifecycleState.Conflict ? vertex.ErrorMessage
            : null,
        IsManuallyOverridden = vertex.IsMarkedDone
    };
}
