using System;
using System.Collections.Generic;
using System.Linq;
using WonderBuild.Presentation.Staging.ViewModels.Graph;

namespace WonderBuild.Presentation.Architecture;

/// <summary>
/// Two cards that use each other (A → B and B → A) on Level 0 or in an opened group: both shells draw a dependency
/// straight from card to card, so the two edges lay exactly on top of each other, one label hid the other and the loop
/// did not show. They become one edge with an arrowhead at each end (<see cref="StagingEdge.IsTwoWay"/>), labelled
/// "70 ⇄ 66 refs" (its source's references to its target first), its tooltip listing both directions. The stronger
/// direction is kept as the edge: selecting the line selects that one.
/// </summary>
internal static class ArchTwoWayLinks
{
    public static void Merge(StagingGraph graph)
    {
        MergeSameDirection(graph);

        var dependencies = graph.Edges.OfType<StagingEdge>()
            .Where(e => e.Kind == StagingEdgeKind.Dependency && !e.IsTwoWay && !ReferenceEquals(e.Source, e.Target))
            .ToList();
        var byEnds = new Dictionary<(IStagingVertex, IStagingVertex), StagingEdge>();
        foreach (var edge in dependencies) byEnds.TryAdd((edge.Source, edge.Target), edge);

        var done = new HashSet<StagingEdge>(ReferenceEqualityComparer.Instance);
        foreach (var edge in dependencies)
        {
            if (done.Contains(edge) || !byEnds.TryGetValue((edge.Target, edge.Source), out var reverse) || done.Contains(reverse)) continue;
            done.Add(edge);
            done.Add(reverse);

            var (forward, back) = edge.Weight >= reverse.Weight ? (edge, reverse) : (reverse, edge);
            graph.RemoveEdge(forward);
            graph.RemoveEdge(back);
            graph.AddEdge(new StagingEdge(forward.Source, forward.Target, forward.AccentColor)
            {
                Kind = StagingEdgeKind.Dependency,
                IsTwoWay = true,
                Weight = forward.Weight + back.Weight,
                ArchEdgeId = forward.ArchEdgeId,
                ConditionLabel = string.IsNullOrEmpty(forward.ConditionLabel) && string.IsNullOrEmpty(back.ConditionLabel)
                    ? string.Empty
                    : $"{forward.Weight} ⇄ {back.Weight} refs",
                Reason = $"{Title(forward.Source)} → {Title(forward.Target)}: {forward.Reason}\n" +
                         $"{Title(back.Source)} → {Title(back.Target)}: {back.Reason}\n" +
                         "They use each other (a loop)."
            });
        }
    }

    /// <summary>
    /// Several dependencies from one card to another (an opened group draws each project of an outside group as that
    /// group's one card, so two of its projects using the same project give two lines): one line, its references added
    /// up ("123 refs"), its tooltip listing each. They lay exactly on top of each other, so a hover showed one count and
    /// uncovered the other. Level 0 adds these up already (ArchSubsystemGrouping.AggregateEdges).
    /// </summary>
    private static void MergeSameDirection(StagingGraph graph)
    {
        var groups = graph.Edges.OfType<StagingEdge>()
            .Where(e => e.Kind == StagingEdgeKind.Dependency && !e.IsTwoWay && !ReferenceEquals(e.Source, e.Target))
            .GroupBy(e => (e.Source, e.Target))
            .Where(g => g.Count() > 1)
            .Select(g => g.OrderByDescending(e => e.Weight).ToList())
            .ToList();
        foreach (var edges in groups)
        {
            var first = edges[0];
            foreach (var edge in edges) graph.RemoveEdge(edge);
            int weight = edges.Sum(e => e.Weight);
            graph.AddEdge(new StagingEdge(first.Source, first.Target, first.AccentColor)
            {
                Kind = StagingEdgeKind.Dependency,
                Weight = weight,
                ArchEdgeId = first.ArchEdgeId,
                ConditionLabel = weight > 0 ? $"{weight} refs" : string.Empty,
                Reason = string.Join('\n', MergedRows(edges))
            });
        }
    }

    // A merged line's hover keeps each row about as long as one line's own: the row names the project that differs
    // (shortened), then its count and at most this many reference names.
    private const int MergedRowNames = 3;

    /// <summary>
    /// One row per merged edge: "Brain.Wpf → 90 refs: CelestialGraphTheme, ChallengeSeverity, ChangeSet +2". The
    /// project named is the end that differs between the rows (the outside group's project); the same end is left out.
    /// </summary>
    private static IEnumerable<string> MergedRows(IReadOnlyList<StagingEdge> edges)
    {
        bool sameSource = edges.Select(e => e.MemberSourceTitle).Distinct(StringComparer.OrdinalIgnoreCase).Count() == 1;
        bool sameTarget = edges.Select(e => e.MemberTargetTitle).Distinct(StringComparer.OrdinalIgnoreCase).Count() == 1;
        foreach (var edge in edges)
        {
            string from = ShortProjectName(edge.MemberSourceTitle), to = ShortProjectName(edge.MemberTargetTitle);
            string who = sameTarget && from.Length > 0 ? $"{from} →"
                : sameSource && to.Length > 0 ? $"→ {to}"
                : from.Length > 0 && to.Length > 0 ? $"{from} → {to}"
                : string.Empty;
            var names = edge.ReferenceNames;
            string list = names.Count == 0 ? string.Empty
                : ": " + string.Join(", ", names.Take(MergedRowNames)) + (names.Count > MergedRowNames ? $" +{names.Count - MergedRowNames}" : string.Empty);
            string row = $"{edge.Weight} refs{list}";
            yield return who.Length > 0 ? $"{who} {row}" : row;
        }
    }

    /// <summary>
    /// A project name without the shared first part of a dotted name: "WonderBuild.Brain.Wpf" reads "Brain.Wpf". A
    /// name with no dot stays whole.
    /// </summary>
    internal static string ShortProjectName(string? title)
    {
        if (string.IsNullOrWhiteSpace(title)) return string.Empty;
        int dot = title.IndexOf('.');
        return dot > 0 && dot < title.Length - 1 ? title[(dot + 1)..] : title;
    }

    private static string Title(IStagingVertex vertex) => vertex.DisplayTitle;
}
