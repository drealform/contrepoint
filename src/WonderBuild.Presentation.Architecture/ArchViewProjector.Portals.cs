using System;
using System.Collections.Generic;
using System.Linq;
using WonderBuild.Presentation.Architecture.Graph;
using WonderBuild.Presentation.Staging.Common;
using WonderBuild.Presentation.Staging.ViewModels.Graph;

namespace WonderBuild.Presentation.Architecture;

internal sealed partial class ArchViewProjector
{
    // Two links to other projects of one step stand this far apart in their row.
    private const double PortalGap = 24;

    /// <summary>
    /// Places the links to other projects (portals) beside the steps they join, as those steps stand now (saved, dragged
    /// or just sorted), with <see cref="ArchRoomPlacement"/>, which places the room cards too: clear of every card and of
    /// the flow's edges as drawn, no link drawn through a card. A step's portals stand side by side in a row centred on
    /// it: its links out under it, its links in over it (on the outer side of a wrapped flow's top or bottom row). When
    /// one side has no room, its row goes to the other side, and when both end on the same side they are one row (links in
    /// first), so neither is stacked beyond the other with its link through it. Portals are not saved: they are placed
    /// again on every projection, before the room cards, which keep clear of them. A portal joined to no placed step
    /// keeps the calculator's slot (<paramref name="calc"/>).
    /// </summary>
    private static void PlacePortals(StagingGraph graph, IReadOnlyDictionary<IStagingVertex, VertexLayoutSlot> calc)
    {
        var portals = graph.Vertices.OfType<ArchPortalVertex>().ToList();
        if (portals.Count == 0) return;

        var steps = graph.Vertices.OfType<ArchStepVertex>().Where(s => s.SavedX.HasValue && s.SavedY.HasValue).ToList();
        var stepRects = RectsOf(steps);
        var paths = new ArchEdgePathCache();
        var placement = new ArchRoomPlacement(
            stepRects,
            Array.Empty<ArchCanvasRect>(),
            () => graph.Edges.OfType<StagingEdge>()
                .Where(e => e.Source is IArchPositionedVertex { SavedX: not null, SavedY: not null } &&
                            e.Target is IArchPositionedVertex { SavedX: not null, SavedY: not null })
                .Select(paths.Of)
                .ToList());
        double w = ArchLevel1Layout.PortalCardWidth, h = ArchLevel1Layout.PortalCardHeight;

        // Each portal belongs to the first placed step it joins; in the order the portals come.
        var order = new List<ArchStepVertex>();
        var ins = new Dictionary<ArchStepVertex, List<ArchPortalVertex>>();
        var outs = new Dictionary<ArchStepVertex, List<ArchPortalVertex>>();
        foreach (var portal in portals)
        {
            var links = graph.Edges.Where(e => ReferenceEquals(e.Source, portal) || ReferenceEquals(e.Target, portal)).ToList();
            var step = links
                .Select(e => ReferenceEquals(e.Source, portal) ? e.Target : e.Source)
                .OfType<ArchStepVertex>()
                .FirstOrDefault(s => s.SavedX.HasValue && s.SavedY.HasValue);
            if (step == null)
            {
                if (!calc.TryGetValue(portal, out var slot)) continue;
                portal.SavedX = Math.Round(slot.X, 1);
                portal.SavedY = Math.Round(slot.Y, 1);
                placement.Take(new ArchCanvasRect(portal.SavedX.Value, portal.SavedY.Value, w, h));
                continue;
            }
            if (!ins.ContainsKey(step))
            {
                order.Add(step);
                ins[step] = new List<ArchPortalVertex>();
                outs[step] = new List<ArchPortalVertex>();
            }
            // The side comes from the edge to this step only: a portal that also feeds another step must not flip sides.
            (links.Any(e => ReferenceEquals(e.Source, portal) && ReferenceEquals(e.Target, step)) ? ins[step] : outs[step]).Add(portal);
        }

        void Row(ArchCanvasRect box, IReadOnlyList<ArchPortalVertex> row, bool over)
        {
            var spots = placement.PlaceRow(box, row.Count, over, w, h, PortalGap);
            for (int i = 0; i < row.Count; i++) (row[i].SavedX, row[i].SavedY) = spots[i];
        }

        foreach (var step in order)
        {
            var box = ArchCanvasGeometry.RectOf(step);
            var (linksIn, linksOut) = (ins[step], outs[step]);
            bool inOver = ArchRoomPlacement.LinkGoesOver(box, stepRects, isDoor: false);
            bool outOver = ArchRoomPlacement.LinkGoesOver(box, stepRects, isDoor: true);
            bool Side(IReadOnlyList<ArchPortalVertex> row, bool usual) =>
                placement.IsRowFree(box, row.Count, usual, w, h, PortalGap) || !placement.IsRowFree(box, row.Count, !usual, w, h, PortalGap)
                    ? usual
                    : !usual;

            if (linksIn.Count == 0 || linksOut.Count == 0)
            {
                var row = linksIn.Count > 0 ? linksIn : linksOut;
                Row(box, row, linksIn.Count > 0 ? inOver : outOver);
                continue;
            }

            bool inSide = Side(linksIn, inOver), outSide = Side(linksOut, outOver);
            if (inSide == outSide)
            {
                Row(box, linksIn.Concat(linksOut).ToList(), inSide);
            }
            else
            {
                Row(box, linksOut, outSide);
                Row(box, linksIn, inSide);
            }
        }
    }
}
