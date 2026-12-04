using System;
using System.Collections.Generic;
using System.Linq;
using WonderBuild.Core.History;
using WonderBuild.Core.Models;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.Staging.Abstractions;
using WonderBuild.Presentation.Staging.ViewModels.Graph;

namespace WonderBuild.Presentation.Staging.Services;

/// <summary>
/// Encapsulates snapshot serialization and restoration for visual mutation graphs.
/// </summary>
public static class StagingGraphSnapshotHandler
{
    public static TaskGraphSnapshot? Capture(
        ChangeSet? plan,
        StagingGraph? graph,
        IReadOnlyList<MutationVertex> orderedQueue,
        string? rawAgentResponse = null)
    {
        if (plan == null) return null;

        var hub = graph?.Vertices.OfType<AlternativesHubVertex>().FirstOrDefault();
        bool isHubExpanded = hub?.IsExpanded ?? true;

        var allAlts = hub?.AllAlternatives.Count > 0
            ? hub.AllAlternatives
            : (graph?.Vertices.OfType<AlternativeVertex>().ToList() ?? new List<AlternativeVertex>());

        string? selectedAltId = allAlts.FirstOrDefault(a => a.IsSelected)?.Id;
        var expandedAltIds = allAlts.Where(a => a.IsSubTreeExpanded).Select(a => a.Id).ToList();

        var mutationOverlays = new List<MutationOverlay>();
        var seenKeys = new HashSet<ScopedMutationId>();

        if (graph != null)
        {
            var allMutations = graph.Vertices.OfType<MutationVertex>()
                .Concat(allAlts.SelectMany(a => a.MutationVertices))
                .Concat(orderedQueue);

            foreach (var vertex in allMutations)
            {
                if (seenKeys.Add(vertex.ScopedId))
                {
                    mutationOverlays.Add(vertex.ToOverlay());
                }
            }
        }

        var activeQueue = orderedQueue
            .Select(m => m.ScopedId)
            .ToList();

        return new TaskGraphSnapshot(
            ChangeSet: plan,
            RawAgentResponse: rawAgentResponse ?? string.Empty,
            SelectedAlternativeId: selectedAltId,
            ExpandedAlternativeIds: expandedAltIds,
            IsAlternativesHubExpanded: isHubExpanded,
            Mutations: mutationOverlays,
            ActiveQueue: activeQueue);
    }

    public static void Restore(
        StagingGraph? graph,
        TaskGraphSnapshot snapshot,
        IMutationQueueStore queueStore)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (graph == null) return;

        var hub = graph.Vertices.OfType<AlternativesHubVertex>().FirstOrDefault();
        if (hub != null)
        {
            hub.IsExpanded = snapshot.IsAlternativesHubExpanded;
        }

        var allAlts = hub?.AllAlternatives.Count > 0
            ? hub.AllAlternatives
            : graph.Vertices.OfType<AlternativeVertex>().ToList();

        string? activeAltId = snapshot.SelectedAlternativeId;
        if (string.IsNullOrEmpty(activeAltId) && allAlts.Count > 0)
        {
            activeAltId = allAlts.FirstOrDefault(a => a.IsRecommended)?.Id ?? allAlts[0].Id;
        }

        foreach (var alt in allAlts)
        {
            alt.IsLoading = false;
            alt.IsSelected = string.Equals(alt.Id, activeAltId, StringComparison.OrdinalIgnoreCase);
            // Always keep all alternative subtrees expanded so proposals across all branches are simultaneously visible
            alt.IsSubTreeExpanded = true;
            foreach (var mv in alt.MutationVertices)
            {
                mv.IsSynthesizing = false;
                mv.IsBranchActive = alt.IsSelected;
            }
            foreach (var fg in alt.SubTreeVertices.OfType<FileGroupVertex>())
            {
                fg.IsBranchActive = alt.IsSelected;
            }

            StagingGraphMutationManipulator.ExpandAlternativeSubTree(graph, alt);
        }

        var overlayLookup = new Dictionary<ScopedMutationId, MutationOverlay>();
        foreach (var m in snapshot.Mutations)
        {
            overlayLookup[new ScopedMutationId(m.ScopeId, m.MutationId)] = m;
        }

        var overlayByIdFallback = BuildIdFallback(snapshot.Mutations);

        var allMutationVertices = graph.Vertices.OfType<MutationVertex>()
            .Concat(allAlts.SelectMany(a => a.MutationVertices))
            .Concat(queueStore.OrderedQueue)
            .Distinct();

        var rejected = new List<MutationVertex>();
        foreach (var vertex in allMutationVertices)
        {
            if (overlayLookup.TryGetValue(vertex.ScopedId, out var overlay) ||
                overlayByIdFallback.TryGetValue(vertex.Id, out overlay))
            {
                MutationOverlayMapper.ApplyOverlayToVertex(overlay, vertex);
                vertex.IsSynthesizing = false;
                if (overlay.IsRejected && !vertex.IsRejected) rejected.Add(vertex);
                if (vertex.State is MutationState.Applied or MutationState.Skipped || overlay.IsRejected)
                {
                    vertex.IsDetailExpanded = false;
                }
            }
        }

        // A rejected change goes back to its file's rejected list, as when it was rejected.
        foreach (var vertex in rejected) StagingGraphMutationManipulator.ToggleRejectMutation(graph, vertex, () => { });

        if (snapshot.ActiveQueue is { Count: > 0 })
        {
            var activeMutations = new List<MutationVertex>(snapshot.ActiveQueue.Count);
            foreach (var scopedId in snapshot.ActiveQueue)
            {
                if (queueStore.TryGet(scopedId, out var mut) && mut != null)
                {
                    activeMutations.Add(mut);
                }
            }

            if (activeMutations.Count > 0)
            {
                queueStore.SetActiveQueue(activeMutations);
            }
        }
        else if (allAlts.FirstOrDefault(a => a.IsSelected) is { } selectedAlt && selectedAlt.MutationVertices.Count > 0)
        {
            queueStore.SetActiveQueue(selectedAlt.MutationVertices);
        }
    }

    /// <summary>
    /// Overlays to use by id alone when an overlay's stored scope no longer matches its vertex. Only ids used by a single
    /// scope qualify: ids are unique only within one alternative, so a shared id would restore another alternative's code.
    /// Within that scope, an overlay with code wins.
    /// </summary>
    public static IReadOnlyDictionary<string, MutationOverlay> BuildIdFallback(IEnumerable<MutationOverlay> overlays)
    {
        ArgumentNullException.ThrowIfNull(overlays);

        return overlays
            .Where(m => !string.IsNullOrWhiteSpace(m.MutationId))
            .GroupBy(m => m.MutationId.Trim(), StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Select(m => ScopeKey(m.ScopeId)).Distinct(StringComparer.OrdinalIgnoreCase).Count() == 1)
            .ToDictionary(
                g => g.Key,
                g => g.FirstOrDefault(m => !string.IsNullOrEmpty(m.ReplacementCode)) ?? g.First(),
                StringComparer.OrdinalIgnoreCase);
    }

    private static string ScopeKey(string? scopeId) =>
        string.IsNullOrWhiteSpace(scopeId) ? ScopedMutationId.DirectScope : scopeId.Trim();
}
