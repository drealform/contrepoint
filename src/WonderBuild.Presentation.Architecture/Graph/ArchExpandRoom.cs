using System;
using System.Collections.Generic;
using System.Linq;

namespace WonderBuild.Presentation.Architecture.Graph;

/// <summary>A card on the canvas: its top-left and drawn size.</summary>
public readonly record struct ArchCardBox(string NodeId, double X, double Y, double Width, double Height);

/// <summary>
/// Makes room for an expanded card: the cards below it whose columns overlap it move down by how much taller it got,
/// so its details do not run under them. Only those cards move; the rest of the user's layout stays as it is.
/// </summary>
public static class ArchExpandRoom
{
    // Cards closer than this to the expanded card's sides do not count as in its column.
    private const double ColumnOverlapSlack = 8;

    /// <summary>
    /// The new top of each card that has to move when <paramref name="expandedId"/> grows by <paramref name="extra"/>:
    /// cards whose horizontal span overlaps the expanded card's and whose top is below its top. Empty when none.
    /// </summary>
    public static IReadOnlyDictionary<string, double> PushDown(IReadOnlyList<ArchCardBox> cards, string expandedId, double extra)
    {
        var moves = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        if (extra <= 0) return moves;
        var grown = cards.FirstOrDefault(c => string.Equals(c.NodeId, expandedId, StringComparison.OrdinalIgnoreCase));
        if (grown.NodeId == null) return moves;

        double left = grown.X + ColumnOverlapSlack, right = grown.X + grown.Width - ColumnOverlapSlack;
        foreach (var card in cards)
        {
            if (ReferenceEquals(card.NodeId, grown.NodeId) || string.Equals(card.NodeId, grown.NodeId, StringComparison.OrdinalIgnoreCase)) continue;
            bool sameColumn = card.X < right && card.X + card.Width > left;
            if (sameColumn && card.Y > grown.Y) moves[card.NodeId] = Math.Round(card.Y + extra, 1);
        }

        return moves;
    }
}
