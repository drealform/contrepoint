using System.Collections.Generic;
using System.Linq;
using WonderBuild.Core.Models;
using WonderBuild.Presentation.Staging.ViewModels.Graph;

namespace WonderBuild.Presentation.Staging.Services;

/// <summary>Shows a stored bookmark on the change cards: the staging area keeps it, the cards only display it.</summary>
internal static class ChangeBookmarks
{
    /// <summary>Every change of <paramref name="graph"/>, including those of alternatives whose sub-tree is not shown.</summary>
    public static IEnumerable<MutationVertex> ChangesOf(StagingGraph graph)
    {
        var hub = graph.Vertices.OfType<AlternativesHubVertex>().FirstOrDefault();
        IEnumerable<AlternativeVertex> alternatives = hub?.AllAlternatives.Count > 0
            ? hub.AllAlternatives
            : graph.Vertices.OfType<AlternativeVertex>();
        return graph.Vertices.OfType<MutationVertex>()
            .Concat(alternatives.SelectMany(a => a.MutationVertices))
            .Distinct();
    }

    /// <summary>Marks the change <paramref name="bookmark"/> names and unmarks every other one (all of them when null).</summary>
    public static void Mark(IEnumerable<MutationVertex> changes, ScopedMutationId? bookmark)
    {
        foreach (var change in changes) change.IsBookmarked = bookmark is { } marked && change.ScopedId == marked;
    }
}
