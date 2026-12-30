using System.Collections.Generic;
using QuikGraph;
using WonderBuild.Presentation.Staging.ViewModels.Graph;

namespace WonderBuild.Presentation.Staging.Services;

/// <summary>A file's thread: the file → its changes in the graph, chained in apply order; rejected changes are left out.</summary>
public static class FileThreads
{
    /// <summary>
    /// Brings the thread of <paramref name="file"/> in line with <see cref="FileGroupVertex.Mutations"/>. Idempotent.
    /// INVARIANT: only the edges that differ are removed or added; a link that stays keeps its edge object. The graph
    /// view lays out after a delay and replays the edge changes it saw meanwhile, so removing and re-adding edges that
    /// did not change would churn it for nothing (and replaying such churn crashed GraphShape).
    /// </summary>
    public static void Relink(StagingGraph graph, FileGroupVertex file)
    {
        ArgumentNullException.ThrowIfNull(graph);
        ArgumentNullException.ThrowIfNull(file);

        var current = new List<Edge<IStagingVertex>>();
        CollectThreadEdges(graph, file, current);
        foreach (var mutation in file.Mutations) CollectThreadEdges(graph, mutation, current);

        var wanted = new List<(IStagingVertex Source, IStagingVertex Target)>();
        if (graph.ContainsVertex(file))
        {
            IStagingVertex previous = file;
            foreach (var mutation in file.Mutations)
            {
                if (mutation.IsRejected || !graph.ContainsVertex(mutation)) continue;
                wanted.Add((previous, mutation));
                previous = mutation;
            }
        }

        var missing = new List<(IStagingVertex Source, IStagingVertex Target)>(wanted);
        foreach (var edge in current)
        {
            int index = missing.FindIndex(link =>
                ReferenceEquals(link.Source, edge.Source) && ReferenceEquals(link.Target, edge.Target) &&
                edge is StagingEdge { AccentColor: var color } && string.Equals(color, file.ThreadColorHex, StringComparison.OrdinalIgnoreCase));
            if (index >= 0) missing.RemoveAt(index); // still wanted as it is: kept
            else graph.RemoveEdge(edge);
        }

        foreach (var (source, target) in missing)
        {
            graph.AddEdge(new StagingEdge(source, target, file.ThreadColorHex) { Kind = StagingEdgeKind.FileThread, IsManualThread = file.Lane.IsManual });
        }
    }

    private static void CollectThreadEdges(StagingGraph graph, IStagingVertex source, List<Edge<IStagingVertex>> into)
    {
        if (!graph.TryGetOutEdges(source, out var edges)) return;
        foreach (var edge in edges)
        {
            if (edge is StagingEdge { Kind: StagingEdgeKind.FileThread }) into.Add(edge);
        }
    }
}
