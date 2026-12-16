using System;
using System.Collections.Generic;
using WonderBuild.Presentation.Staging.ViewModels.Graph;

namespace WonderBuild.Presentation.Architecture.Graph;

/// <summary>
/// An Architecture card's identity across redraws. Every redraw of the map (a model, effort or scope change among others)
/// builds new vertices for the same cards, so the views tell the cards apart by kind and node id, not by reference: a
/// card that was on screen stays put instead of appearing anew.
/// </summary>
public static class ArchCardKey
{
    /// <summary>The card's kind and node id; null for a vertex that is not an Architecture card.</summary>
    public static string? For(IStagingVertex vertex) =>
        vertex is IArchPositionedVertex arch ? vertex.GetType().Name + "/" + arch.NodeId : null;

    /// <summary>
    /// Whether two graphs show the same cards: the same Architecture cards (kinds and node ids) and as many other
    /// vertices of each kind (lane titles and the like). False when neither has an Architecture card.
    /// </summary>
    public static bool SameCards(IEnumerable<IStagingVertex> shown, IEnumerable<IStagingVertex> next)
    {
        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        bool anyCard = false;
        foreach (var vertex in shown)
        {
            string key = For(vertex) ?? "~" + vertex.GetType().Name;
            anyCard |= key[0] != '~';
            counts[key] = counts.GetValueOrDefault(key) + 1;
        }
        if (!anyCard) return false;

        foreach (var vertex in next)
        {
            string key = For(vertex) ?? "~" + vertex.GetType().Name;
            if (!counts.TryGetValue(key, out int left) || left == 0) return false;
            counts[key] = left - 1;
        }
        foreach (int left in counts.Values)
        {
            if (left != 0) return false;
        }
        return true;
    }
}
