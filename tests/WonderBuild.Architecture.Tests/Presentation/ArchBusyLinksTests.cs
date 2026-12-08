using WonderBuild.Presentation.Architecture;
using WonderBuild.Presentation.Architecture.Graph;
using WonderBuild.Presentation.Staging.ViewModels.Graph;

namespace WonderBuild.Architecture.Tests.Presentation;

public sealed class ArchBusyLinksTests
{
    private static ArchSubsystemVertex Card(StagingGraph graph, string id)
    {
        var card = new ArchSubsystemVertex { NodeId = $"sub:{id}", Title = id };
        graph.AddVertex(card);
        return card;
    }

    private static StagingEdge Link(StagingGraph graph, IStagingVertex from, IStagingVertex to, int refs)
    {
        var edge = new StagingEdge(from, to, "#888888") { Kind = StagingEdgeKind.Dependency, Weight = refs };
        graph.AddEdge(edge);
        return edge;
    }

    // A group like Core Engine & AI: no card has more than 5 links, so no card is busy.
    [Fact]
    public void Thin_links_hide_when_both_cards_keep_another_line_and_a_card_never_loses_its_last_one()
    {
        var graph = new StagingGraph();
        var ui = Card(graph, "Ui");
        var bench = Card(graph, "Benchmarking");
        var llm = Card(graph, "Llm");
        var orch = Card(graph, "Orchestration");
        var core = Card(graph, "Core");
        var audio = Card(graph, "Audio");
        var persist = Card(graph, "LiteDb");
        var mapping = Card(graph, "Mapping");
        Link(graph, ui, bench, 13);
        Link(graph, ui, llm, 16);
        Link(graph, ui, orch, 37);
        Link(graph, bench, llm, 6);
        Link(graph, orch, llm, 93);
        Link(graph, orch, core, 113);
        Link(graph, llm, core, 427);
        Link(graph, mapping, core, 20);
        Link(graph, persist, core, 12);
        var orchToMapping = Link(graph, orch, mapping, 4);
        var persistToMapping = Link(graph, persist, mapping, 3);
        var audioToCore = Link(graph, audio, core, 1);

        ArchBusyLinks.Apply(graph, enabled: true);

        var hidden = graph.Edges.OfType<StagingEdge>().Where(e => e.IsHidden).ToList();
        Assert.Equal(new[] { persistToMapping, orchToMapping }.OrderBy(e => e.Weight), hidden.OrderBy(e => e.Weight));
        Assert.All(hidden, e => Assert.True(e.IsCollapsible));
        // Audio's one reference is its only line: it stays.
        Assert.False(audioToCore.IsHidden);
        Assert.Equal("←2", mapping.HiddenLinksText);
        Assert.Equal("→1", persist.HiddenLinksText);
    }

    // A project's files: a link counts types, so no link is thin next to the strongest.
    [Fact]
    public void A_map_of_small_weights_hides_no_thin_links()
    {
        var graph = new StagingGraph();
        var a = Card(graph, "A");
        var b = Card(graph, "B");
        var c = Card(graph, "C");
        Link(graph, a, b, 1);
        Link(graph, b, c, 1);
        Link(graph, a, c, 3);

        ArchBusyLinks.Apply(graph, enabled: true);

        Assert.DoesNotContain(graph.Edges.OfType<StagingEdge>(), e => e.IsHidden);
    }

    [Fact]
    public void Links_all_shows_the_thin_links_too()
    {
        var graph = new StagingGraph();
        var a = Card(graph, "A");
        var b = Card(graph, "B");
        var c = Card(graph, "C");
        Link(graph, a, b, 200);
        Link(graph, b, c, 150);
        Link(graph, a, c, 2);

        ArchBusyLinks.Apply(graph, enabled: true);
        Assert.Single(graph.Edges.OfType<StagingEdge>(), e => e.IsHidden);

        ArchBusyLinks.Apply(graph, enabled: false);
        Assert.DoesNotContain(graph.Edges.OfType<StagingEdge>(), e => e.IsHidden);
        Assert.Null(a.HiddenLinksText);
    }
}
