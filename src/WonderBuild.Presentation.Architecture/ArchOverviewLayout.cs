using System;
using System.Collections.Generic;
using System.Linq;
using WonderBuild.Presentation.Architecture.Graph;
using WonderBuild.Presentation.Staging.Common;
using WonderBuild.Presentation.Staging.ViewModels.Graph;

namespace WonderBuild.Presentation.Architecture;

/// <summary>
/// Where Level 0 and an opened group put cards that have no saved position (a new map, or after Sort): a layered
/// layout, left to right, that keeps lines off the cards. The staging graph's layout hangs each card under one parent
/// and orders a column by card type, so every other line cut across the columns. Here every link counts:
/// <list type="number">
/// <item>Columns: the longest chain of uses before a card; a card nothing uses moves next to the first card it uses.</item>
/// <item>A link that skips columns gets a thin placeholder in each column it passes, so the column keeps a gap for it.</item>
/// <item>Order in a column: sweeps that move each card toward the average of the cards it links to, keeping the order
/// with the fewest crossings.</item>
/// <item>Height: each card as near its linked cards as the cards above and below it allow; a long line's placeholders
/// sit where the straight line really runs, and the cards make way for them.</item>
/// <item>A card with one link, to a card with more (a satellite), sits right above or below that card in its column
/// (at most one above and one below, so lines never run through inner cards). When a hub has 3 or more satellites, a
/// hub at an open end fans the rest in a curved arc on its open side; an interior hub returns the extras to the normal
/// columns.</item>
/// <item>A card nothing uses whose nearest target is an end card (one that uses nothing, such as an outside group the
/// group uses) sits right under that end card: that line runs straight down and every other line is a column
/// shorter.</item>
/// </list>
/// A busy card's hidden links count half: they shape the layout less than the lines on screen, but still land well
/// when a hover shows them. Divergences do not count (they show only for a selected card).
/// </summary>
internal static class ArchOverviewLayout
{
    public const double ColumnGap = 150.0;
    public const double RowGap = 40.0;

    // A placeholder's height and the gap kept around it: enough for a line and its label pill to pass between two cards.
    private const double PassHeight = 22.0;
    private const double PassGap = 34.0;
    // The gap between a card and the card it sits next to (a satellite): room for the line between them and its label.
    private const double StackGap = 70.0;
    // At most one satellite above and one below in the anchor's column; more than two fan out on the open side
    // (or rejoin the normal columns) so stacked lines never pass through inner cards.
    private const int MaxStackedSatellites = 2;
    private const double FanRowGap = 28.0;
    private const double FanBulge = 80.0;
    private const double FanSpokeClearance = 32.0;
    // An outside card on this map: its title takes two lines and a Go to row, much taller than a flow's portal chip
    // (ArchLevel1Layout.PortalCardHeight), which left no gap under it.
    private const double OutsideCardHeight = 110.0;
    // How much harder a placeholder holds its place on the line than a card holds its wanted height.
    private const double PassHold = 4.0;
    private const double HiddenLinkWeight = 0.5;
    // A long line's placeholders pull on each other harder than on cards, so the line runs straight.
    private const double PassToPassWeight = 4.0;
    private const int OrderSweeps = 12;
    private const int HeightSweeps = 16;

    private sealed class Node(IArchPositionedVertex? card, double width, double height, int index)
    {
        public IArchPositionedVertex? Card { get; } = card;
        public double Width { get; } = width;
        public double Height { get; } = height;
        // Vertical room reserved in the column: equals Height except for a fanned hub, which reserves its whole fan span.
        public double SlotHeight { get; set; } = height;
        public int Index { get; } = index;
        public bool IsPass => Card == null;
        public int Layer { get; set; }
        public double X { get; set; }
        public double Y { get; set; }
        // A placeholder's line: the cards at its ends.
        public Node? From { get; init; }
        public Node? To { get; init; }
        // A satellite's card: it is pulled to it and sits next to it, above (-1) or below (+1).
        public Node? Anchor { get; set; }
        public int Side { get; set; }
        public List<(Node Other, double Weight)> Left { get; } = new();
        public List<(Node Other, double Weight)> Right { get; } = new();
    }

    /// <summary>Each card's top-left; empty when the graph has none.</summary>
    public static Dictionary<IArchPositionedVertex, (double X, double Y)> Calculate(StagingGraph graph) =>
        Calculate(graph, graph.Vertices.OfType<IArchPositionedVertex>());

    /// <summary>Each card's top-left for the given subset of cards (ignoring any other vertices in <paramref name="graph"/>).</summary>
    public static Dictionary<IArchPositionedVertex, (double X, double Y)> Calculate(
        StagingGraph graph,
        IEnumerable<IArchPositionedVertex> cards)
    {
        var result = new Dictionary<IArchPositionedVertex, (double X, double Y)>(ReferenceEqualityComparer.Instance);
        var nodes = new List<Node>();
        var nodeOf = new Dictionary<IStagingVertex, Node>(ReferenceEqualityComparer.Instance);
        foreach (var card in cards)
        {
            var (w, h) = CardSize(card);
            var node = new Node(card, w, h, nodes.Count);
            nodes.Add(node);
            nodeOf[card] = node;
        }
        if (nodes.Count == 0) return result;

        var links = Links(graph, nodeOf);
        var allSatellites = FindSatellites(nodes, links);
        var core = nodes.Where(n => n.Anchor == null).ToList();
        var coreLinks = links.Where(l => l.From.Anchor == null && l.To.Anchor == null).ToList();
        AssignLayers(core, coreLinks);

        // Cap vertical stacking at 2 per anchor (1 above, 1 below) so lines never run through inner satellites.
        // A hub at an open end of the graph fans its satellites in an arc on that open side; an interior hub returns
        // satellites beyond the first 2 to the normal columns.
        var (stackedSatellites, fannedHubs, returnedToCore) = PartitionSatellites(core, allSatellites);
        if (returnedToCore)
        {
            core = nodes.Where(n => n.Anchor == null).ToList();
            coreLinks = links.Where(l => l.From.Anchor == null && l.To.Anchor == null).ToList();
            AssignLayers(core, coreLinks);
        }

        foreach (var (anchor, (_, group)) in fannedHubs)
        {
            anchor.SlotHeight = Math.Max(anchor.Height, MeasureFanSpan(anchor, group));
        }

        var huggers = FindEndHuggers(core, coreLinks, stackedSatellites, fannedHubs.Keys);
        var layers = BuildLayers(core.Where(n => n.Anchor == null).ToList(), coreLinks);
        AddSatellites(layers, stackedSatellites.Concat(huggers));
        OrderLayers(layers);

        // Columns as wide as their widest card.
        double x = 0;
        var columnX = new double[layers.Count];
        var columnCentre = new double[layers.Count];
        for (int l = 0; l < layers.Count; l++)
        {
            columnX[l] = x;
            double width = layers[l].Where(n => !n.IsPass).Select(n => n.Width).DefaultIfEmpty(0).Max();
            columnCentre[l] = x + width / 2;
            x += width + ColumnGap;
        }

        PlaceHeights(layers, columnCentre);

        foreach (var layer in layers)
        {
            foreach (var n in layer)
            {
                if (!n.IsPass) n.X = columnX[n.Layer];
            }
        }
        foreach (var (anchor, (dir, group)) in fannedHubs)
        {
            PlaceHubFan(anchor, dir, group);
        }

        // Everything moved so the top-left card sits at 0, 0.
        double minX = double.MaxValue, minY = double.MaxValue;
        foreach (var node in nodes)
        {
            minX = Math.Min(minX, node.X);
            minY = Math.Min(minY, node.Y - node.Height / 2);
        }
        foreach (var node in nodes)
        {
            result[node.Card!] = (Math.Round(node.X - minX, 1), Math.Round(node.Y - node.Height / 2 - minY, 1));
        }
        return result;
    }

    /// <summary>A card's size on this map: an outside card is taller than a flow's portal chip.</summary>
    internal static (double W, double H) CardSize(IArchPositionedVertex card)
    {
        var (w, h) = ArchCanvasGeometry.SizeOf(card);
        return card is ArchPortalVertex ? (w, Math.Max(h, OutsideCardHeight)) : (w, h);
    }

    /// <summary>A placed card's box on this map (<see cref="CardSize"/>).</summary>
    internal static ArchCanvasRect CardRect(IArchPositionedVertex card)
    {
        var (w, h) = CardSize(card);
        return new ArchCanvasRect(card.SavedX!.Value, card.SavedY!.Value, w, h);
    }

    /// <summary>The links between cards: one per pair and direction, the weights of parallel edges added up.</summary>
    private static List<(Node From, Node To, double Weight)> Links(StagingGraph graph, Dictionary<IStagingVertex, Node> nodeOf)
    {
        var byPair = new Dictionary<(Node, Node), double>();
        var order = new List<(Node, Node)>();
        foreach (var edge in graph.Edges)
        {
            if (edge is StagingEdge { Kind: StagingEdgeKind.Divergence }) continue;
            if (!nodeOf.TryGetValue(edge.Source, out var from) || !nodeOf.TryGetValue(edge.Target, out var to) || from == to) continue;
            double weight = edge is StagingEdge { IsCollapsible: true } ? HiddenLinkWeight : 1.0;
            if (byPair.TryGetValue((from, to), out var had)) byPair[(from, to)] = had + weight;
            else
            {
                byPair[(from, to)] = weight;
                order.Add((from, to));
            }
        }
        return order.Select(p => (p.Item1, p.Item2, byPair[p])).ToList();
    }

    /// <summary>
    /// The cards with one link (either way, to one other card) whose other card has more: they leave the column order
    /// and sit next to that card. A pair linked only to each other stays as it is.
    /// </summary>
    private static List<Node> FindSatellites(List<Node> nodes, List<(Node From, Node To, double Weight)> links)
    {
        var neighbours = nodes.ToDictionary(n => n, _ => new HashSet<Node>());
        foreach (var (from, to, _) in links)
        {
            neighbours[from].Add(to);
            neighbours[to].Add(from);
        }
        var satellites = new List<Node>();
        foreach (var n in nodes)
        {
            if (neighbours[n].Count != 1) continue;
            var anchor = neighbours[n].First();
            if (neighbours[anchor].Count < 2) continue;
            n.Anchor = anchor;
            satellites.Add(n);
        }
        return satellites;
    }

    private static (List<Node> Stacked, Dictionary<Node, (int Dir, List<Node> Group)> Fanned, bool ReturnedToCore)
        PartitionSatellites(List<Node> core, List<Node> allSatellites)
    {
        var stacked = new List<Node>();
        var fanned = new Dictionary<Node, (int Dir, List<Node> Group)>();
        bool returned = false;
        int lastLayer = core.Max(n => n.Layer);

        foreach (var group in allSatellites.GroupBy(s => s.Anchor!))
        {
            var anchor = group.Key;
            var list = group.ToList();
            if (list.Count <= MaxStackedSatellites)
            {
                stacked.AddRange(list);
                continue;
            }

            // Open right at the rightmost column, or open left at column 0 when columns exist to the right.
            int dir = anchor.Layer == lastLayer ? 1 : anchor.Layer == 0 ? -1 : 0;
            if (dir != 0)
            {
                fanned[anchor] = (dir, list);
                continue;
            }

            stacked.AddRange(list.Take(MaxStackedSatellites));
            foreach (var extra in list.Skip(MaxStackedSatellites))
            {
                extra.Anchor = null;
                returned = true;
            }
        }
        return (stacked, fanned, returned);
    }

    private static double MeasureFanSpan(Node anchor, List<Node> group)
    {
        var (topOffset, bottomOffset, halfSpan, maxSideH) = ComputeFanGeometry(anchor, group);
        double topExtent = Math.Max(halfSpan + maxSideH / 2.0, topOffset + group[0].Height / 2.0);
        double bottomExtent = Math.Max(halfSpan + maxSideH / 2.0, bottomOffset + group[1].Height / 2.0);
        return topExtent + bottomExtent;
    }

    /// <summary>
    /// Places a hub's satellites without stacking lines through cards: one directly above, one directly below (clear of
    /// every side spoke), and the rest in a gentle curved arc on the hub's open side (<paramref name="dir"/>).
    /// </summary>
    private static void PlaceHubFan(Node anchor, int dir, List<Node> group)
    {
        var topCap = group[0];
        var bottomCap = group[1];
        int sideCount = group.Count - 2;
        var (topOffset, bottomOffset, halfSpan, maxSideH) = ComputeFanGeometry(anchor, group);
        double rowStep = maxSideH + FanRowGap;

        topCap.X = anchor.X;
        topCap.Y = anchor.Y - topOffset;
        bottomCap.X = anchor.X;
        bottomCap.Y = anchor.Y + bottomOffset;

        for (int i = 0; i < sideCount; i++)
        {
            var sat = group[2 + i];
            double dy = (i - (sideCount - 1) / 2.0) * rowStep;
            double norm = halfSpan > 0 ? dy / halfSpan : 0.0;
            double bulge = sideCount >= 3 ? (1.0 - norm * norm) * FanBulge : 0.0;
            sat.X = dir > 0
                ? anchor.X + anchor.Width + ColumnGap + bulge
                : anchor.X - ColumnGap - bulge - sat.Width;
            sat.Y = anchor.Y + dy;
        }
    }

    private static (double TopOffset, double BottomOffset, double HalfSpan, double MaxSideH) ComputeFanGeometry(Node anchor, List<Node> group)
    {
        var topCap = group[0];
        var bottomCap = group[1];
        int sideCount = group.Count - 2;
        double maxSideH = 0, maxSideW = 0;
        for (int i = 2; i < group.Count; i++)
        {
            maxSideH = Math.Max(maxSideH, group[i].Height);
            maxSideW = Math.Max(maxSideW, group[i].Width);
        }
        double rowStep = maxSideH + FanRowGap;
        double halfSpan = (sideCount - 1) * rowStep / 2.0;
        double dx = anchor.Width / 2.0 + ColumnGap + maxSideW / 2.0;
        double spokeOffset = dx > 0 ? halfSpan * (anchor.Width / 2.0) / dx : 0.0;
        double topOffset = Math.Max(anchor.Height / 2.0 + StackGap + topCap.Height / 2.0, spokeOffset + topCap.Height / 2.0 + FanSpokeClearance);
        double bottomOffset = Math.Max(anchor.Height / 2.0 + StackGap + bottomCap.Height / 2.0, spokeOffset + bottomCap.Height / 2.0 + FanSpokeClearance);
        return (topOffset, bottomOffset, halfSpan, maxSideH);
    }

    /// <summary>
    /// The cards nothing uses whose one nearest target uses nothing itself: each moves into that target's column, to
    /// sit right under it (its other links then start a column later than before, so each is a column shorter).
    /// </summary>
    private static List<Node> FindEndHuggers(
        List<Node> core,
        List<(Node From, Node To, double Weight)> links,
        List<Node> stackedSatellites,
        IEnumerable<Node> fannedAnchors)
    {
        // A card with a satellite stays in the column order, and an end card that already holds a satellite or hugger
        // never stacks a second card under it.
        var hasSatellite = new HashSet<Node>(stackedSatellites.Select(s => s.Anchor!).Concat(fannedAnchors));
        var huggerTargetTaken = new HashSet<Node>(hasSatellite);
        var outgoing = core.ToDictionary(n => n, _ => new List<Node>());
        var usedBy = core.ToDictionary(n => n, _ => 0);
        foreach (var (from, to, _) in links)
        {
            outgoing[from].Add(to);
            usedBy[to]++;
        }

        var huggers = new List<Node>();
        foreach (var n in core)
        {
            if (usedBy[n] > 0 || outgoing[n].Count < 2 || hasSatellite.Contains(n)) continue;
            var nearest = outgoing[n].MinBy(t => t.Layer)!;
            if (outgoing[n].Count(t => t.Layer == nearest.Layer) > 1 || outgoing[nearest].Count > 0 ||
                nearest.Anchor != null || !huggerTargetTaken.Add(nearest)) continue;
            n.Layer = nearest.Layer;
            n.Anchor = nearest;
            n.Side = 1;
            huggers.Add(n);
        }
        return huggers;
    }

    /// <summary>
    /// Each satellite into its card's column, right next to it (the order sweeps keep it there): a satellite above,
    /// a second one of the same card below; a card under an end card below it.
    /// </summary>
    private static void AddSatellites(List<List<Node>> layers, IEnumerable<Node> satellites)
    {
        var placed = new Dictionary<Node, int>();
        foreach (var satellite in satellites)
        {
            var anchor = satellite.Anchor!;
            satellite.Layer = anchor.Layer;
            var layer = layers[anchor.Layer];
            if (satellite.Side == 0)
            {
                placed.TryGetValue(anchor, out int count);
                placed[anchor] = count + 1;
                satellite.Side = count % 2 == 0 ? -1 : 1;
            }
            int at = layer.IndexOf(anchor);
            layer.Insert(satellite.Side < 0 ? at : at + 1, satellite);
        }
    }

    /// <summary>
    /// Columns by the longest chain of uses, loops broken where a depth-first walk meets a card it is still inside.
    /// A card nothing uses then moves right, next to the nearest card it uses, so its lines stay short.
    /// </summary>
    private static void AssignLayers(List<Node> nodes, List<(Node From, Node To, double Weight)> links)
    {
        var outgoing = nodes.ToDictionary(n => n, _ => new List<Node>());
        foreach (var (from, to, _) in links) outgoing[from].Add(to);

        // Back edges (a loop) are left out of the column order.
        var state = new Dictionary<Node, int>();
        var back = new HashSet<(Node, Node)>();
        void Visit(Node n)
        {
            state[n] = 1;
            foreach (var next in outgoing[n])
            {
                state.TryGetValue(next, out int s);
                if (s == 1) back.Add((n, next));
                else if (s == 0) Visit(next);
            }
            state[n] = 2;
        }
        foreach (var n in nodes)
        {
            if (!state.ContainsKey(n)) Visit(n);
        }

        var forward = links.Where(l => !back.Contains((l.From, l.To))).ToList();
        var incoming = nodes.ToDictionary(n => n, _ => new List<Node>());
        foreach (var (from, to, _) in forward) incoming[to].Add(from);

        var layerDone = new HashSet<Node>();
        int LayerOf(Node n)
        {
            if (layerDone.Contains(n)) return n.Layer;
            n.Layer = incoming[n].Count == 0 ? 0 : incoming[n].Max(LayerOf) + 1;
            layerDone.Add(n);
            return n.Layer;
        }
        foreach (var n in nodes) LayerOf(n);

        foreach (var n in nodes.Where(n => incoming[n].Count == 0))
        {
            var targets = forward.Where(l => l.From == n).Select(l => l.To.Layer).ToList();
            if (targets.Count > 0) n.Layer = Math.Max(0, targets.Min() - 1);
        }

        // A link that came out of a loop runs from the later column back: flip it so it still points right.
        for (int i = 0; i < links.Count; i++)
        {
            var (from, to, weight) = links[i];
            if (from.Layer > to.Layer) links[i] = (to, from, weight);
        }
    }

    /// <summary>The columns, with a placeholder wherever a link passes a column; each node knows its neighbours.</summary>
    private static List<List<Node>> BuildLayers(List<Node> nodes, List<(Node From, Node To, double Weight)> links)
    {
        int count = nodes.Max(n => n.Layer) + 1;
        var layers = Enumerable.Range(0, count).Select(_ => new List<Node>()).ToList();
        foreach (var n in nodes) layers[n.Layer].Add(n);

        int index = nodes.Count;
        foreach (var (from, to, weight) in links)
        {
            if (from.Layer == to.Layer)
            {
                // Two cards in one column (a loop): no placeholder, no pull; the line runs between them.
                continue;
            }
            var previous = from;
            for (int l = from.Layer + 1; l < to.Layer; l++)
            {
                var pass = new Node(null, 0, PassHeight, index++) { Layer = l, From = from, To = to };
                layers[l].Add(pass);
                Connect(previous, pass, weight);
                previous = pass;
            }
            Connect(previous, to, weight);
        }
        return layers;
    }

    private static void Connect(Node left, Node right, double weight)
    {
        double pull = left.IsPass && right.IsPass ? weight * PassToPassWeight : weight;
        left.Right.Add((right, pull));
        right.Left.Add((left, pull));
    }

    /// <summary>Barycentre sweeps right and left; the order with the fewest (weighted) crossings is kept.</summary>
    private static void OrderLayers(List<List<Node>> layers)
    {
        var best = Snapshot(layers);
        double bestCrossings = Crossings(layers);
        for (int sweep = 0; sweep < OrderSweeps && bestCrossings > 0; sweep++)
        {
            bool rightward = sweep % 2 == 0;
            if (rightward)
            {
                for (int l = 1; l < layers.Count; l++) SortByBarycentre(layers[l], n => n.Left, layers[l - 1]);
            }
            else
            {
                for (int l = layers.Count - 2; l >= 0; l--) SortByBarycentre(layers[l], n => n.Right, layers[l + 1]);
            }

            double crossings = Crossings(layers);
            if (crossings < bestCrossings)
            {
                bestCrossings = crossings;
                best = Snapshot(layers);
            }
        }
        for (int l = 0; l < layers.Count; l++)
        {
            layers[l].Clear();
            layers[l].AddRange(best[l]);
        }
    }

    private static List<List<Node>> Snapshot(List<List<Node>> layers) => layers.Select(l => l.ToList()).ToList();

    private static void SortByBarycentre(List<Node> layer, Func<Node, List<(Node Other, double Weight)>> neighbours, List<Node> fixedLayer)
    {
        var position = new Dictionary<Node, int>();
        for (int i = 0; i < fixedLayer.Count; i++) position[fixedLayer[i]] = i;

        var key = new Dictionary<Node, double>();
        for (int i = 0; i < layer.Count; i++)
        {
            if (layer[i].Anchor != null) continue;
            var linked = neighbours(layer[i]);
            double weight = linked.Sum(p => p.Weight);
            // A node with no link that way keeps its place.
            key[layer[i]] = weight > 0 ? linked.Sum(p => position[p.Other] * p.Weight) / weight : i;
        }
        // A satellite stays right next to its card, on its side.
        foreach (var n in layer.Where(n => n.Anchor != null).OrderBy(n => n.Anchor!.Anchor != null ? 1 : 0))
        {
            key[n] = key[n.Anchor!] + n.Side * 1e-3;
        }
        var sorted = layer
            .Select((n, i) => (Node: n, Index: i))
            .OrderBy(p => key[p.Node])
            .ThenBy(p => p.Index)
            .Select(p => p.Node)
            .ToList();
        layer.Clear();
        layer.AddRange(sorted);
    }

    private static double Crossings(List<List<Node>> layers)
    {
        double total = 0;
        for (int l = 0; l + 1 < layers.Count; l++)
        {
            var leftPos = new Dictionary<Node, int>();
            for (int i = 0; i < layers[l].Count; i++) leftPos[layers[l][i]] = i;
            var rightPos = new Dictionary<Node, int>();
            for (int i = 0; i < layers[l + 1].Count; i++) rightPos[layers[l + 1][i]] = i;

            var segments = layers[l]
                .SelectMany(n => n.Right.Select(r => (A: leftPos[n], B: rightPos[r.Other], r.Weight)))
                .ToList();
            for (int i = 0; i < segments.Count; i++)
            {
                for (int j = i + 1; j < segments.Count; j++)
                {
                    var (a1, b1, w1) = segments[i];
                    var (a2, b2, w2) = segments[j];
                    if ((a1 - a2) * (b1 - b2) < 0) total += w1 * w2;
                }
            }
        }
        return total;
    }

    /// <summary>
    /// Heights: every column stacked and centred, then sweeps that move each node to the weighted average height of
    /// the nodes it links to, as near as the order and the gaps allow.
    /// </summary>
    private static void PlaceHeights(List<List<Node>> layers, double[] columnCentre)
    {
        foreach (var layer in layers)
        {
            double y = 0;
            for (int i = 0; i < layer.Count; i++)
            {
                if (i > 0) y += Gap(layer[i - 1], layer[i]);
                layer[i].Y = y;
            }
            double middle = y / 2;
            foreach (var n in layer) n.Y -= middle;
        }

        for (int sweep = 0; sweep < HeightSweeps; sweep++)
        {
            bool rightward = sweep % 2 == 0;
            for (int k = 0; k < layers.Count; k++)
            {
                var layer = layers[rightward ? k : layers.Count - 1 - k];
                var wanted = layer.Select(n =>
                {
                    // A placeholder: where the straight line between its ends crosses this column.
                    if (n is { From: { } from, To: { } to })
                    {
                        double a = columnCentre[from.Layer], b = columnCentre[to.Layer];
                        double t = b > a ? (columnCentre[n.Layer] - a) / (b - a) : 0.5;
                        return from.Y + (to.Y - from.Y) * t;
                    }
                    // A satellite: at its card.
                    if (n.Anchor is { } anchor) return anchor.Y;
                    double weight = 0, sum = 0;
                    foreach (var (other, w) in n.Left.Concat(n.Right))
                    {
                        weight += w;
                        sum += other.Y * w;
                    }
                    return weight > 0 ? sum / weight : n.Y;
                }).ToList();
                Fit(layer, wanted);
            }
        }
    }

    // The distance between the centres of two neighbours in a column.
    private static double Gap(Node above, Node below) =>
        above.SlotHeight / 2
        + (above.IsPass || below.IsPass ? PassGap : above.Anchor == below || below.Anchor == above ? StackGap : RowGap)
        + below.SlotHeight / 2;

    /// <summary>
    /// Puts the column's nodes, in order, as near their wanted heights as the gaps allow (least squares): the gaps are
    /// taken out, the rest must not decrease, and pooling adjacent violators gives the closest such heights.
    /// </summary>
    private static void Fit(List<Node> layer, List<double> wanted)
    {
        int count = layer.Count;
        if (count == 0) return;
        var offset = new double[count];
        for (int i = 1; i < count; i++) offset[i] = offset[i - 1] + Gap(layer[i - 1], layer[i]);

        // Weighted: a placeholder holds its place on the line harder, so the cards make way for the line.
        var blocks = new List<(double Sum, double Weight, int Count)>();
        for (int i = 0; i < count; i++)
        {
            double w = layer[i].IsPass ? PassHold : 1.0;
            blocks.Add(((wanted[i] - offset[i]) * w, w, 1));
            while (blocks.Count > 1 && blocks[^2].Sum / blocks[^2].Weight > blocks[^1].Sum / blocks[^1].Weight)
            {
                var last = blocks[^1];
                var before = blocks[^2];
                blocks.RemoveAt(blocks.Count - 1);
                blocks[^1] = (before.Sum + last.Sum, before.Weight + last.Weight, before.Count + last.Count);
            }
        }

        int at = 0;
        foreach (var (sum, weight, n) in blocks)
        {
            double level = sum / weight;
            for (int j = 0; j < n; j++, at++) layer[at].Y = level + offset[at];
        }
    }
}
