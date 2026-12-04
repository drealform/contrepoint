using System;
using System.Linq;
using QuikGraph;
using WonderBuild.Presentation.Common;
using WonderBuild.Presentation.Staging.ViewModels.Graph;

namespace WonderBuild.Presentation.Staging.Services;

public static class StagingGraphMutationManipulator
{
    public static void ToggleRejectMutation(
        StagingGraph? graph,
        MutationVertex vertex,
        Action onGraphModified)
    {
        if (graph == null || vertex == null) return;

        var altHub = graph.Vertices.OfType<AlternativesHubVertex>().FirstOrDefault();
        var parentAlt = altHub?.AllAlternatives.FirstOrDefault(a => string.Equals(a.Id, vertex.ScopeId, StringComparison.OrdinalIgnoreCase));
        FileGroupVertex? parentHub = graph.Vertices.OfType<FileGroupVertex>().FirstOrDefault(f => f.Mutations.Contains(vertex))
            ?? parentAlt?.SubTreeVertices.OfType<FileGroupVertex>().FirstOrDefault(f => f.Mutations.Contains(vertex));
        if (parentHub == null && parentAlt != null)
        {
            parentHub = parentAlt.SubTreeVertices.OfType<FileGroupVertex>()
                .FirstOrDefault(f => string.Equals(f.FilePath, vertex.FilePath, StringComparison.OrdinalIgnoreCase));
        }
        if (parentHub == null)
        {
            parentHub = graph.Vertices
                .OfType<FileGroupVertex>()
                .FirstOrDefault(f => string.Equals(f.FilePath, vertex.FilePath, StringComparison.OrdinalIgnoreCase))
                ?? altHub?.AllAlternatives.SelectMany(a => a.SubTreeVertices.OfType<FileGroupVertex>())
                    .FirstOrDefault(f => string.Equals(f.FilePath, vertex.FilePath, StringComparison.OrdinalIgnoreCase));
        }

        if (vertex.IsRejected)
        {
            Unreject(graph, vertex, parentHub);
            onGraphModified();
            return;
        }

        vertex.IsRejected = true;

        if (parentHub == null)
        {
            if (graph.ContainsVertex(vertex))
            {
                graph.RemoveVertex(vertex);
            }
            onGraphModified();
            return;
        }

        if (graph.ContainsVertex(vertex)) graph.RemoveVertex(vertex);

        if (!parentHub.RejectedMutations.Contains(vertex))
        {
            parentHub.RejectedMutations.Add(vertex);
        }

        FileThreads.Relink(graph, parentHub);

        parentHub.IsRejectedExpanded = false;
        parentHub.ToggleRejectedCommand = new RelayCommand(() =>
        {
            parentHub.IsRejectedExpanded = !parentHub.IsRejectedExpanded;
            foreach (var rej in parentHub.RejectedMutations)
            {
                rej.IsRejected = true;
                if (parentHub.IsRejectedExpanded)
                {
                    ShowRejected(graph, parentHub, rej);
                }
                else if (graph.ContainsVertex(rej))
                {
                    graph.RemoveVertex(rej);
                }
            }
            parentHub.NotifyRejectedChanged();
            onGraphModified();
        });

        parentHub.NotifyRejectedChanged();
        onGraphModified();
    }

    /// <summary>A shown rejected change hangs off its file (Structure), outside the file's thread.</summary>
    private static void ShowRejected(StagingGraph graph, FileGroupVertex file, MutationVertex rejected)
    {
        if (!graph.ContainsVertex(file)) return;
        if (!graph.ContainsVertex(rejected)) graph.AddVertex(rejected);
        if (FindEdge(graph, file, rejected, StagingEdgeKind.Structure) == null)
        {
            graph.AddEdge(new StagingEdge(file, rejected));
        }
    }

    private static void Unreject(StagingGraph graph, MutationVertex vertex, FileGroupVertex? parentHub)
    {
        vertex.IsRejected = false;
        if (parentHub == null) return;

        parentHub.RejectedMutations.Remove(vertex);
        if (parentHub.RejectedMutations.Count == 0)
        {
            parentHub.IsRejectedExpanded = false;
        }
        parentHub.NotifyRejectedChanged();

        if (!graph.ContainsVertex(parentHub)) return;

        if (!graph.ContainsVertex(vertex)) graph.AddVertex(vertex);
        else if (FindEdge(graph, parentHub, vertex, StagingEdgeKind.Structure) is { } shownEdge) graph.RemoveEdge(shownEdge);

        FileThreads.Relink(graph, parentHub);
        RestoreDependencyEdges(graph, vertex);
    }

    private static void RestoreDependencyEdges(StagingGraph graph, MutationVertex vertex)
    {
        foreach (var edge in vertex.DependencyEdges)
        {
            if (graph.ContainsVertex(edge.Source) && graph.ContainsVertex(edge.Target) && !graph.ContainsEdge(edge))
            {
                graph.AddEdge(edge);
            }
        }
    }

    private static StagingEdge? FindEdge(StagingGraph graph, IStagingVertex source, IStagingVertex target, StagingEdgeKind kind)
    {
        if (!graph.TryGetOutEdges(source, out var edges)) return null;
        foreach (var edge in edges)
        {
            if (edge is StagingEdge staging && staging.Kind == kind && ReferenceEquals(edge.Target, target)) return staging;
        }
        return null;
    }

    public static void ExpandAlternativeSubTree(StagingGraph? graph, AlternativeVertex altVertex)
    {
        if (graph == null || altVertex == null) return;

        if (!graph.ContainsVertex(altVertex))
        {
            graph.AddVertex(altVertex);
            if (graph.Vertices.OfType<AlternativesHubVertex>().FirstOrDefault() is { } hub)
            {
                graph.AddEdge(new StagingEdge(hub, altVertex));
            }
        }

        AddAlternativeSubTree(graph, altVertex);
    }

    /// <summary>
    /// Puts an alternative's files and changes (rejected ones only while their file shows them) and its stored
    /// Structure and Dependency edges back in the graph, then rebuilds each file's thread. Idempotent.
    /// </summary>
    public static void AddAlternativeSubTree(StagingGraph graph, AlternativeVertex altVertex)
    {
        ArgumentNullException.ThrowIfNull(graph);
        ArgumentNullException.ThrowIfNull(altVertex);

        var files = altVertex.SubTreeVertices.OfType<FileGroupVertex>().ToList();
        foreach (var vertex in altVertex.SubTreeVertices)
        {
            if (graph.ContainsVertex(vertex)) continue;
            if (vertex is MutationVertex { IsRejected: true } rejected && !IsShownRejected(files, rejected)) continue;
            graph.AddVertex(vertex);
        }

        foreach (var edge in altVertex.SubTreeEdges)
        {
            if (graph.ContainsVertex(edge.Source) && graph.ContainsVertex(edge.Target) && !graph.ContainsEdge(edge))
            {
                graph.AddEdge(edge);
            }
        }

        foreach (var file in files)
        {
            foreach (var rejected in file.RejectedMutations)
            {
                if (file.IsRejectedExpanded && graph.ContainsVertex(rejected)) ShowRejected(graph, file, rejected);
            }
            FileThreads.Relink(graph, file);
        }
    }

    private static bool IsShownRejected(List<FileGroupVertex> files, MutationVertex rejected)
    {
        foreach (var file in files)
        {
            if (file.IsRejectedExpanded && file.Mutations.Contains(rejected)) return true;
        }
        return false;
    }


    public static void CollapseAlternativeSubTree(StagingGraph? graph, AlternativeVertex altVertex)
    {
        if (graph == null || altVertex == null) return;

        foreach (var v in altVertex.SubTreeVertices)
        {
            if (graph.ContainsVertex(v))
            {
                graph.RemoveVertex(v);
            }
        }
    }
}
