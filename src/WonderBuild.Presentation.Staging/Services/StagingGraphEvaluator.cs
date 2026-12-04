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
        }
    }

    public static void RefreshCompletion(StagingGraph? graph, IReadOnlyList<MutationVertex> queue)
    {
        if (graph == null) return;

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
            root.IsDone = anyAltDone || allQueueDone;
            root.UpdateUnloadedMutationsState(queue.Count(m => !m.IsLoaded && !m.IsSynthesizing && m.State != MutationState.Error));
        }
    }

    public static List<MutationItemState> ProjectToDomain(IReadOnlyList<MutationVertex> queue)
    {
        int sequence = 1;
        return queue.Select(v => v.ToDomainItem(sequence++)).ToList();
    }
}
