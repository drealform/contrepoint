using System;
using System.Collections.Generic;
using System.Linq;
using WonderBuild.Presentation.Architecture;
using WonderBuild.Presentation.Architecture.Graph;
using WonderBuild.Presentation.Staging.ViewModels.Graph;
using Xunit;

namespace WonderBuild.Architecture.Tests.Presentation;

public sealed class ArchOverviewLayoutTests
{
    private static ArchPortalVertex Card(string id) => new() { NodeId = id, TargetSubsystemId = id, Label = id };

    private static StagingGraph Graph(IEnumerable<ArchPortalVertex> cards, params (ArchPortalVertex From, ArchPortalVertex To)[] links)
    {
        var graph = new StagingGraph();
        foreach (var card in cards) graph.AddVertex(card);
        foreach (var (from, to) in links) graph.AddEdge(new StagingEdge(from, to, "#888888") { Kind = StagingEdgeKind.Dependency, Weight = 1 });
        return graph;
    }

    [Fact]
    public void EveryLinkRunsLeftToRight_AndACardNothingUsesSitsNextToTheCardItUses()
    {
        var (a, b, c, d, lone) = (Card("a"), Card("b"), Card("c"), Card("d"), Card("lone"));
        // "lone" uses c and d (two links, so not a satellite).
        var graph = Graph(new[] { a, b, c, d, lone }, (a, b), (a, c), (b, c), (lone, c), (lone, d), (c, d));

        var at = ArchOverviewLayout.Calculate(graph);

        Assert.True(at[a].X < at[b].X);
        Assert.True(at[b].X < at[c].X);
        // One column before c, not far left at the start.
        Assert.Equal(at[b].X, at[lone].X);
    }

    [Fact]
    public void ACardWithOneLinkSitsRightAboveOrBelowItsCard()
    {
        var (a, b, c, satellite) = (Card("a"), Card("b"), Card("c"), Card("satellite"));
        var graph = Graph(new[] { a, b, c, satellite }, (a, b), (a, c), (b, c), (satellite, c));

        var at = ArchOverviewLayout.Calculate(graph);

        Assert.Equal(at[c].X, at[satellite].X);
        double distance = Math.Abs(at[satellite].Y - at[c].Y);
        Assert.InRange(distance, 170, 190);
    }

    [Fact]
    public void ACardNothingUsesSitsRightUnderTheEndCardItUses()
    {
        var (a, o, m, end, core, lite) = (Card("a"), Card("o"), Card("m"), Card("end"), Card("core"), Card("lite"));
        // "end" uses nothing; "lite" uses it and "core", which sits a column further.
        var graph = Graph(new[] { a, o, m, end, core, lite }, (a, o), (o, m), (m, core), (o, end), (lite, end), (lite, core));

        var at = ArchOverviewLayout.Calculate(graph);

        Assert.Equal(at[end].X, at[lite].X);
        var (_, height) = ArchCanvasGeometry.SizeOf(end);
        Assert.InRange(at[lite].Y - at[end].Y, 170, 190);
    }

    [Fact]
    public void ACardWithASatelliteStaysInTheColumnOrder_EvenWhenItUsesAnEndCard()
    {
        var (sat, h, end, m, c, o, p) = (Card("sat"), Card("h"), Card("end"), Card("m"), Card("c"), Card("o"), Card("p"));
        // Only the satellite uses h, and h's one nearest target is an end card: h must not move under it (that threw).
        var graph = Graph(new[] { sat, h, end, m, c, o, p }, (sat, h), (h, end), (h, m), (o, p), (p, m), (m, c), (o, end));

        var at = ArchOverviewLayout.Calculate(graph);

        Assert.Equal(7, at.Count);
        Assert.Equal(at[h].X, at[sat].X);
    }

    [Fact]
    public void CrossedLinksAreUncrossed()
    {
        var (a1, a2, b1, b2, c) = (Card("a1"), Card("a2"), Card("b1"), Card("b2"), Card("c"));
        // In insertion order the links cross: a1 (top) → b2 (bottom), a2 (bottom) → b1 (top). c gives each card a
        // second link, so none is a satellite.
        var graph = Graph(new[] { a1, a2, b1, b2, c }, (a1, b2), (a2, b1), (b1, c), (b2, c), (a1, c), (a2, c));

        var at = ArchOverviewLayout.Calculate(graph);

        Assert.Equal(at[a1].Y < at[a2].Y, at[b2].Y < at[b1].Y);
    }

    [Fact]
    public void ALinkThatSkipsAColumnKeepsAGapOnItsPath_AndCardsInAColumnDoNotOverlap()
    {
        var (a, b, c, d, e, f) = (Card("a"), Card("b"), Card("c"), Card("d"), Card("e"), Card("f"));
        // a → c skips the middle column, where b, d and e sit (each with two links).
        var graph = Graph(new[] { a, b, c, d, e, f }, (a, b), (b, c), (a, c), (a, d), (a, e), (d, f), (e, f), (f, c));

        var at = ArchOverviewLayout.Calculate(graph);

        var middle = new[] { b, d, e }.OrderBy(v => at[v].Y).ToList();
        Assert.All(middle, v => Assert.Equal(at[b].X, at[v].X));
        var (width, height) = ArchCanvasGeometry.SizeOf(b);
        for (int i = 1; i < middle.Count; i++) Assert.True(at[middle[i]].Y - at[middle[i - 1]].Y >= height);

        // The straight line a → c, where it crosses the middle column, misses every card there.
        double ax = at[a].X + width / 2, ay = at[a].Y + height / 2, cx = at[c].X + width / 2, cy = at[c].Y + height / 2;
        double lineY = ay + (cy - ay) * ((at[b].X + width / 2 - ax) / (cx - ax));
        Assert.All(middle, v => Assert.False(lineY > at[v].Y && lineY < at[v].Y + height));
    }

    [Fact]
    public void ALoopStillLaysOut()
    {
        var (a, b) = (Card("a"), Card("b"));
        var graph = Graph(new[] { a, b }, (a, b), (b, a));

        var at = ArchOverviewLayout.Calculate(graph);

        Assert.Equal(2, at.Count);
        Assert.NotEqual(at[a].X, at[b].X);
    }

    [Fact]
    public void ManySatellitesOnAHubFanOutWithoutOverlapsOrLinesThroughCards()
    {
        // Mirrors WonderBuild.Benchmarking: a chain on the left feeding a sink hub with 8 single-link satellites.
        var (runner, suite, liteDb, schema, repo, models) =
            (Card("runner"), Card("suite"), Card("liteDb"), Card("schema"), Card("repo"), Card("models"));
        var sats = Enumerable.Range(1, 8).Select(i => Card($"sat{i}")).ToList();
        var links = new List<(ArchPortalVertex, ArchPortalVertex)>
        {
            (runner, schema), (runner, models), (suite, repo), (suite, models), (liteDb, repo), (schema, models), (repo, models)
        };
        links.AddRange(sats.Select(s => (s, models)));
        var all = new[] { runner, suite, liteDb, schema, repo, models }.Concat(sats).ToList();
        var graph = Graph(all, links.ToArray());

        var at = ArchOverviewLayout.Calculate(graph);

        // At most 2 satellites share the hub's column (1 above, 1 below); the rest fan to its open right.
        Assert.Equal(2, sats.Count(s => Math.Abs(at[s].X - at[models].X) < 1));
        Assert.Equal(6, sats.Count(s => at[s].X > at[models].X));

        // No two cards overlap.
        var rects = all.ToDictionary(c => c, c =>
        {
            var (w, h) = ArchOverviewLayout.CardSize(c);
            return new ArchCanvasRect(at[c].X, at[c].Y, w, h);
        });
        for (int i = 0; i < all.Count; i++)
        {
            for (int j = i + 1; j < all.Count; j++)
            {
                Assert.False(rects[all[i]].Overlaps(rects[all[j]]), $"{all[i].NodeId} overlaps {all[j].NodeId}");
            }
        }

        // No satellite-to-hub spoke runs through any other card.
        var (mw, mh) = ArchOverviewLayout.CardSize(models);
        double mx = at[models].X + mw / 2, my = at[models].Y + mh / 2;
        foreach (var sat in sats)
        {
            var (sw, sh) = ArchOverviewLayout.CardSize(sat);
            double sx = at[sat].X + sw / 2, sy = at[sat].Y + sh / 2;
            foreach (var other in all.Where(o => !ReferenceEquals(o, sat) && !ReferenceEquals(o, models)))
            {
                Assert.False(ArchCanvasGeometry.SegmentCrosses(sx, sy, mx, my, rects[other]),
                    $"Spoke {sat.NodeId} → models crosses {other.NodeId}");
            }
        }
    }

    [Fact]
    public void InteriorHubCapsStackedSatellitesAtTwoAndReturnsExtrasToColumns()
    {
        var (a, b, mid, d, e) = (Card("a"), Card("b"), Card("mid"), Card("d"), Card("e"));
        var sats = Enumerable.Range(1, 5).Select(i => Card($"sat{i}")).ToList();
        var links = new List<(ArchPortalVertex, ArchPortalVertex)>
        {
            (a, mid), (b, mid), (a, b), (mid, d), (mid, e), (d, e)
        };
        links.AddRange(sats.Select(s => (s, mid)));
        var all = new[] { a, b, mid, d, e }.Concat(sats).ToList();
        var graph = Graph(all, links.ToArray());

        var at = ArchOverviewLayout.Calculate(graph);

        Assert.Equal(2, sats.Count(s => Math.Abs(at[s].X - at[mid].X) < 1));
        Assert.Equal(3, sats.Count(s => at[s].X < at[mid].X));
    }

    [Fact]
    public void TwoFannedHubsInTheSameColumnDoNotOverlap()
    {
        var (src, hub1, hub2) = (Card("src"), Card("hub1"), Card("hub2"));
        var sats1 = Enumerable.Range(1, 5).Select(i => Card($"a{i}")).ToList();
        var sats2 = Enumerable.Range(1, 5).Select(i => Card($"b{i}")).ToList();
        var links = new List<(ArchPortalVertex, ArchPortalVertex)> { (src, hub1), (src, hub2) };
        links.AddRange(sats1.Select(s => (s, hub1)));
        links.AddRange(sats2.Select(s => (s, hub2)));
        var all = new[] { src, hub1, hub2 }.Concat(sats1).Concat(sats2).ToList();
        var graph = Graph(all, links.ToArray());

        var at = ArchOverviewLayout.Calculate(graph);

        var rects = all.Select(c =>
        {
            var (w, h) = ArchOverviewLayout.CardSize(c);
            return (c.NodeId, Rect: new ArchCanvasRect(at[c].X, at[c].Y, w, h));
        }).ToList();
        for (int i = 0; i < rects.Count; i++)
        {
            for (int j = i + 1; j < rects.Count; j++)
            {
                Assert.False(rects[i].Rect.Overlaps(rects[j].Rect), $"{rects[i].NodeId} overlaps {rects[j].NodeId}");
            }
        }
    }
}
