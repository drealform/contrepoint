using System;
using System.Collections.Generic;
using System.Linq;
using WonderBuild.Presentation.Architecture.Graph;
using WonderBuild.Presentation.Staging.ViewModels.Graph;

namespace WonderBuild.Presentation.Architecture;

/// <summary>
/// Hides the minor links of busy cards on Level 0 and in an opened group. A card linked to more than
/// <see cref="BusyAbove"/> other cards is busy and shows only its <see cref="KeepTop"/> strongest links (by reference
/// count), whether or not the card at the other end is busy: a hub's lines are what crowd the canvas. A link between two
/// busy cards stays when it is one of either card's strongest. Every card also shows its own strongest link, even
/// into a busy card (a small project's main dependency), so no card is left floating. Thin links (a handful of
/// references on a map of hundreds) hide too, when both their cards keep another line. The hidden links are marked <see cref="StagingEdge.IsCollapsible"/>: hidden until a card
/// they touch is hovered or selected (<see cref="ArchNavigation"/> flips <see cref="StagingEdge.IsHidden"/>), and
/// counted on the cards' badges. Only code dependencies are ever hidden: divergences, forbidden dependencies and links
/// touching staged changes always show.
/// </summary>
internal static class ArchBusyLinks
{
    public const int BusyAbove = 5;
    public const int KeepTop = 3;

    /// <summary>A thin link (<see cref="HideThinLinks"/>): this many references or fewer...</summary>
    public const int ThinAtMost = 4;

    /// <summary>...and at most 1/20 of the map's strongest link.</summary>
    public const int ThinShareOf = 20;

    private sealed class Link
    {
        public required IStagingVertex A { get; init; }
        public required IStagingVertex B { get; init; }
        public List<StagingEdge> Edges { get; } = new();
        public int Weight => Edges.Sum(e => e.Weight);
        public bool Protected { get; set; }
        public bool Hidden { get; set; }
        public IStagingVertex Other(IStagingVertex v) => ReferenceEquals(v, A) ? B : A;
    }

    /// <summary>
    /// Marks the graph's collapsible links and sets the cards' badges; <paramref name="enabled"/> false clears both.
    /// When <paramref name="hideAll"/> is true (a large file folder grid), every non-protected link waits for hover or select.
    /// </summary>
    public static void Apply(StagingGraph graph, bool enabled, bool hideAll = false)
    {
        var dependencies = graph.Edges.OfType<StagingEdge>().Where(e => e.Kind == StagingEdgeKind.Dependency).ToList();
        foreach (var edge in dependencies)
        {
            edge.IsCollapsible = false;
            edge.IsHidden = false;
        }
        foreach (var card in graph.Vertices.OfType<IArchLinkBadgeVertex>())
        {
            card.HiddenLinksText = null;
            card.HiddenLinksToolTip = null;
        }
        if (!enabled || dependencies.Count == 0) return;

        // One link per pair of cards, whichever way its edges run.
        var links = new Dictionary<(IStagingVertex, IStagingVertex), Link>();
        var linksOf = new Dictionary<IStagingVertex, List<Link>>();
        foreach (var edge in dependencies)
        {
            if (ReferenceEquals(edge.Source, edge.Target)) continue;
            var key = Key(edge.Source, edge.Target);
            if (!links.TryGetValue(key, out var link))
            {
                link = new Link { A = key.Item1, B = key.Item2 };
                links[key] = link;
                Add(linksOf, link.A, link);
                Add(linksOf, link.B, link);
            }
            link.Edges.Add(edge);
            if (IsStaged(edge.Source) || IsStaged(edge.Target)) link.Protected = true;
        }

        if (hideAll)
        {
            foreach (var link in links.Values) link.Hidden = !link.Protected;
        }
        else
        {
            // Each busy card's strongest links; a link touching a busy card is hidden unless a busy end keeps it.
            IEnumerable<Link> Strongest(IStagingVertex card, IEnumerable<Link> own) =>
                own.OrderByDescending(l => l.Weight).ThenBy(l => NodeId(l.Other(card)), StringComparer.OrdinalIgnoreCase);
            var busy = new HashSet<IStagingVertex>(linksOf.Where(p => p.Value.Count > BusyAbove).Select(p => p.Key));
            var kept = new HashSet<Link>();
            foreach (var card in busy)
            {
                foreach (var link in Strongest(card, linksOf[card]).Take(KeepTop)) kept.Add(link);
            }
            foreach (var link in links.Values)
            {
                bool touchesBusy = busy.Contains(link.A) || busy.Contains(link.B);
                link.Hidden = touchesBusy && !link.Protected && !kept.Contains(link);
            }

            // Every card shows its own strongest link, even into a busy card: a small project's main dependency (LiteDb's
            // 12 refs into Core) is the line that says what it is, and it also means no card is left without a line.
            foreach (var (card, own) in linksOf)
            {
                Strongest(card, own).First().Hidden = false;
            }

            HideThinLinks(links.Values, linksOf);
        }

        foreach (var link in links.Values.Where(l => l.Hidden))
        {
            foreach (var edge in link.Edges)
            {
                edge.IsCollapsible = true;
                edge.IsHidden = true;
            }
        }

        foreach (var (card, own) in linksOf)
        {
            if (card is not IArchLinkBadgeVertex badged) continue;
            var hidden = own.Where(l => l.Hidden).ToList();
            if (hidden.Count == 0) continue;
            // A two-way line runs both ways: it counts as used and as using on both its cards.
            int uses = hidden.Count(l => l.Edges.Any(e => ReferenceEquals(e.Source, card) || (e.IsTwoWay && ReferenceEquals(e.Target, card))));
            int usedBy = hidden.Count(l => l.Edges.Any(e => ReferenceEquals(e.Target, card) || (e.IsTwoWay && ReferenceEquals(e.Source, card))));
            badged.HiddenLinksText = FormatBadge(hidden.Count, uses, usedBy);
            badged.HiddenLinksToolTip = FormatToolTip(hidden.Count, uses, usedBy, hideAll);
        }
    }

    /// <summary>
    /// Hides the map's thin links: at most <see cref="ThinAtMost"/> references and at most 1/<see cref="ThinShareOf"/> of
    /// the map's strongest link (Orchestration's 4 refs into a group beside Core's 427), between two cards that both keep
    /// another line. Weakest first, so a card never loses its last line. A map of small weights (a project's files, where
    /// a link counts types) has no link that thin next to its strongest, so nothing changes there.
    /// </summary>
    private static void HideThinLinks(IEnumerable<Link> links, Dictionary<IStagingVertex, List<Link>> linksOf)
    {
        var all = links.ToList();
        int strongest = all.Count == 0 ? 0 : all.Max(l => l.Weight);
        var thin = all
            .Where(l => !l.Hidden && !l.Protected && l.Weight <= ThinAtMost && l.Weight * ThinShareOf <= strongest)
            .OrderBy(l => l.Weight)
            .ThenBy(l => NodeId(l.A), StringComparer.OrdinalIgnoreCase)
            .ThenBy(l => NodeId(l.B), StringComparer.OrdinalIgnoreCase);
        bool KeepsAnother(IStagingVertex card, Link link) => linksOf[card].Any(l => !l.Hidden && !ReferenceEquals(l, link));
        foreach (var link in thin)
        {
            if (KeepsAnother(link.A, link) && KeepsAnother(link.B, link)) link.Hidden = true;
        }
    }

    /// <summary>
    /// "←2 →1": hidden links from cards that use this one (←), then to cards it uses (→); a zero side is left out. Each
    /// front end draws a circled plus before it (a shape, not the ⊕ character, which most UI fonts draw too small), so
    /// the badge reads as links beyond the ones drawn, not as arrows of the map.
    /// </summary>
    internal static string FormatBadge(int hidden, int uses, int usedBy)
    {
        var parts = new List<string>();
        if (usedBy > 0) parts.Add($"←{usedBy}");
        if (uses > 0) parts.Add($"→{uses}");
        return string.Join(" ", parts);
    }

    internal static string FormatToolTip(int hidden, int uses, int usedBy, bool hideAll = false)
    {
        var split = new List<string>();
        if (uses > 0) split.Add($"it uses {uses}");
        if (usedBy > 0) split.Add($"{usedBy} use{(usedBy == 1 ? "s" : "")} it");
        string kind = hideAll ? "link" : "minor link";
        return $"{hidden} {kind}{(hidden == 1 ? "" : "s")} hidden to keep the map readable ({string.Join(", ", split)}).\n" +
               "Hover or select the card to show them; Links › All shows every link.";
    }

    private static (IStagingVertex, IStagingVertex) Key(IStagingVertex a, IStagingVertex b) =>
        string.Compare(NodeId(a), NodeId(b), StringComparison.OrdinalIgnoreCase) <= 0 ? (a, b) : (b, a);

    private static string NodeId(IStagingVertex v) => (v as IArchPositionedVertex)?.NodeId ?? string.Empty;

    private static bool IsStaged(IStagingVertex v) => v is IArchPositionedVertex { StatusBadgeKind: ArchStatusBadgeKind.Staged };

    private static void Add(Dictionary<IStagingVertex, List<Link>> map, IStagingVertex key, Link link)
    {
        if (!map.TryGetValue(key, out var list)) map[key] = list = new List<Link>();
        list.Add(link);
    }
}
