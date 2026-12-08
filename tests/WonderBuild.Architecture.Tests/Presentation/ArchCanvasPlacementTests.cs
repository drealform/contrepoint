using WonderBuild.Architecture;
using WonderBuild.Architecture.Staleness;
using WonderBuild.Presentation.Architecture;
using WonderBuild.Presentation.Architecture.Graph;
using WonderBuild.Presentation.Staging.ViewModels.Graph;

namespace WonderBuild.Architecture.Tests.Presentation;

/// <summary>The placement maths of the Architecture tab (geometry, room cards, jumps), tested without a view model.</summary>
public sealed class ArchCanvasPlacementTests
{
    private const double CardW = ArchRoomLinkVertex.CardWidth;
    private static double CardH => ArchRoomLinkVertex.CardHeight;

    [Fact]
    public void An_edge_crosses_a_card_only_when_its_line_runs_through_the_card()
    {
        var card = new ArchCanvasRect(100, 0, 270, 66);
        Assert.True(ArchCanvasGeometry.SegmentCrosses(0, 33, 500, 33, card));     // straight through
        Assert.False(ArchCanvasGeometry.SegmentCrosses(0, 120, 500, 120, card));  // under it
        Assert.False(ArchCanvasGeometry.SegmentCrosses(0, 33, 90, 33, card));     // stops before it
        Assert.False(ArchCanvasGeometry.SegmentCrosses(0, 4, 500, 4, card));      // grazes the edge inside the margin
        Assert.True(ArchCanvasGeometry.SegmentCrosses(235, -50, 235, 120, card)); // straight down through it
    }

    [Fact]
    public void A_card_is_clear_of_an_edge_only_when_it_keeps_its_distance_from_the_drawn_path()
    {
        var edge = ArchEdgePath.Between(new ArchCanvasRect(0, 0, 270, 66), new ArchCanvasRect(700, 0, 270, 66));
        Assert.False(ArchCanvasGeometry.CardClearOfEdge(edge, new ArchCanvasRect(360, 10, 100, 40)));
        Assert.False(ArchCanvasGeometry.CardClearOfEdge(edge, new ArchCanvasRect(360, 33 + 10, 100, 40)));
        Assert.True(ArchCanvasGeometry.CardClearOfEdge(edge, new ArchCanvasRect(360, 33 + 40, 100, 40)));
    }

    [Fact]
    public void The_path_cache_samples_each_edge_once()
    {
        var a = new ArchStepVertex { NodeId = "step:a", SavedX = 0, SavedY = 0 };
        var b = new ArchStepVertex { NodeId = "step:b", SavedX = 600, SavedY = 0 };
        var edge = new StagingEdge(a, b);
        var cache = new ArchEdgePathCache();
        Assert.Same(cache.Of(edge), cache.Of(edge));
        Assert.NotSame(cache.Of(edge), cache.Of(new StagingEdge(a, b)));
    }

    [Fact]
    public void The_nearest_box_is_the_first_on_a_tie()
    {
        var boxes = new[] { new ArchCanvasRect(0, 0, 10, 10), new ArchCanvasRect(20, 0, 10, 10), new ArchCanvasRect(100, 0, 10, 10) };
        Assert.Equal(0, ArchCanvasGeometry.NearestTo(boxes, new ArchCanvasRect(10, 0, 10, 10)));
        Assert.Equal(2, ArchCanvasGeometry.NearestTo(boxes, new ArchCanvasRect(90, 0, 10, 10)));
    }

    /// <summary>The main flow of the user's CoreCombat map, as saved: three bands (top, middle, bottom) in one row band.</summary>
    private static (List<ArchCanvasRect> Steps, Dictionary<string, ArchCanvasRect> ById, List<ArchEdgePath> Edges) CombatMainFlow()
    {
        var map = ArchTabFlowLayoutTests.RealCombatRooms("sub:corecombat");
        var main = map.Steps.Where(s => s.FlowId == "flow:sub:corecombat:main_flow").ToList();
        var byId = main.ToDictionary(s => s.Id, s => new ArchCanvasRect(s.SavedX!.Value, s.SavedY!.Value, ArchLevel1Layout.StepCardWidth, ArchLevel1Layout.StepCardHeight));
        var edges = map.Edges.Where(e => byId.ContainsKey(e.SourceStepId) && byId.ContainsKey(e.TargetStepId))
            .Select(e => ArchEdgePath.Between(byId[e.SourceStepId], byId[e.TargetStepId], e.ConditionLabel))
            .ToList();
        return (main.Select(s => byId[s.Id]).ToList(), byId, edges);
    }

    [Fact]
    public void A_link_goes_on_the_outer_side_of_a_band_with_side_steps()
    {
        var (steps, byId, _) = CombatMainFlow();
        var top = byId["step:end-player-turn-and-run-enemy-patterns"];     // y 0
        var middle = byId["step:evaluate-encounter-outcome"];              // y 105
        var bottom = byId["step:start-player-turn"];                       // y 196
        Assert.True(ArchRoomPlacement.LinkGoesOver(top, steps, isDoor: true));
        Assert.False(ArchRoomPlacement.LinkGoesOver(bottom, steps, isDoor: false));
        // A step between the band's top and bottom keeps the one-row rule: doors under, back links over.
        Assert.False(ArchRoomPlacement.LinkGoesOver(middle, steps, isDoor: true));
        Assert.True(ArchRoomPlacement.LinkGoesOver(middle, steps, isDoor: false));
    }

    [Fact]
    public void A_link_of_a_wrapped_flow_never_goes_into_the_gap_between_its_rows()
    {
        var steps = new List<ArchCanvasRect>
        {
            new(0, 0, 270, 66), new(350, 0, 270, 66),
            new(0, 66 + ArchLevel1Layout.WrapRowGap, 270, 66), new(350, 66 + ArchLevel1Layout.WrapRowGap, 270, 66)
        };
        Assert.True(ArchRoomPlacement.LinkGoesOver(steps[1], steps, isDoor: true));
        Assert.False(ArchRoomPlacement.LinkGoesOver(steps[2], steps, isDoor: false));
    }

    [Fact]
    public void A_room_card_on_the_real_map_lands_free_clear_of_every_edge_and_beside_its_step()
    {
        var (steps, byId, edges) = CombatMainFlow();
        var placement = new ArchRoomPlacement(steps, Array.Empty<ArchCanvasRect>(), () => edges);
        var cards = new List<ArchCanvasRect>();
        foreach (var id in new[] { "step:evaluate-encounter-outcome", "step:execute-card-effects-and-telemetry", "step:evaluate-encounter-outcome" })
        {
            var step = byId[id];
            var (x, y, up) = placement.BestSpot(new[] { step }, step, CardW, CardH);
            var (px, py) = placement.Free(x, y, up, CardW, CardH);
            var card = new ArchCanvasRect(px, py, CardW, CardH);
            Assert.DoesNotContain(steps.Concat(cards), o => o.Overlaps(card));
            Assert.All(edges, e => Assert.True(ArchCanvasGeometry.CardClearOfEdge(e, card), $"{id}: card at {px},{py} on an edge"));
            Assert.True(Math.Sqrt(Math.Pow(card.CX - step.CX, 2) + Math.Pow(card.CY - step.CY, 2)) < 500, $"{id}: card at {px},{py}");
            cards.Add(card);
        }
    }

    [Fact]
    public void A_taken_spot_moves_a_card_past_what_is_there()
    {
        var step = new ArchCanvasRect(0, 0, 270, 66);
        var placement = new ArchRoomPlacement(new[] { step }, Array.Empty<ArchCanvasRect>(), () => Array.Empty<ArchEdgePath>());
        var (x1, y1) = placement.Free(10, 0, upward: false, CardW, CardH);
        var (x2, y2) = placement.Free(10, 0, upward: false, CardW, CardH);
        var (x3, y3) = placement.Free(10, 0, upward: true, CardW, CardH);
        Assert.Equal(10, x1);
        Assert.False(new ArchCanvasRect(x1, y1, CardW, CardH).Overlaps(step));
        Assert.True(y2 >= y1 + CardH, $"second at {y2}, first at {y1}");
        Assert.True(y3 + CardH <= 0, $"upward at {y3}");
        Assert.Equal(y2 + CardH, placement.Bottom);
    }

    [Fact]
    public void A_room_card_stands_beyond_its_ghosts_unless_that_covers_an_edge()
    {
        var step = new ArchCanvasRect(0, 0, 270, 66);
        var ghost = new ArchCanvasRect(400, 5, ArchRoomLinkVertex.GhostWidth, ArchRoomLinkVertex.GhostHeight);
        var clear = new ArchRoomPlacement(new[] { step }, new[] { ghost }, () => Array.Empty<ArchEdgePath>());
        var (x, y, up) = clear.BeyondGhosts(new[] { ghost }, new[] { step }, new[] { ghost }, step, CardW, CardH);
        Assert.Equal(ghost.X + ghost.W + 40, x);
        Assert.Equal(ghost.CY - CardH / 2, y);
        Assert.False(up);

        var edge = new ArchEdgePath(new[] { (x - 20, ghost.CY), (x + CardW + 20, ghost.CY) }, null);
        var covered = new ArchRoomPlacement(new[] { step }, new[] { ghost }, () => new[] { edge });
        var (cx, cy, _) = covered.BeyondGhosts(new[] { ghost }, new[] { step }, new[] { ghost }, step, CardW, CardH);
        Assert.NotEqual((x, y), (cx, cy));
        Assert.True(ArchCanvasGeometry.CardClearOfEdge(edge, new ArchCanvasRect(cx, cy, CardW, CardH)), $"card at {cx},{cy}");
    }

    [Fact]
    public void Ghosts_above_and_below_a_step_hang_the_card_beside_one_of_them_with_links_that_cross_nothing()
    {
        // A row of three steps; two ghosts of one room, one over the middle step and one under it.
        var left = new ArchCanvasRect(0, 0, 270, 66);
        var middle = new ArchCanvasRect(350, 0, 270, 66);
        var right = new ArchCanvasRect(700, 0, 270, 66);
        double gw = ArchRoomLinkVertex.GhostWidth, gh = ArchRoomLinkVertex.GhostHeight;
        var over = new ArchCanvasRect(middle.X + (middle.W - gw) / 2, middle.Y - gh - 72, gw, gh);
        var under = new ArchCanvasRect(middle.X + (middle.W - gw) / 2, middle.Y + middle.H + 72, gw, gh);
        var steps = new[] { left, middle, right };
        var placement = new ArchRoomPlacement(steps, new[] { over, under }, () => new[]
        {
            ArchEdgePath.Between(left, middle), ArchEdgePath.Between(middle, right),
            ArchEdgePath.Between(over, middle), ArchEdgePath.Between(under, middle)
        });

        var (x, y, _) = placement.BeyondGhosts(new[] { over, under }, new[] { middle }, new[] { over, under }, middle, CardW, CardH);

        var card = new ArchCanvasRect(x, y, CardW, CardH);
        var all = steps.Concat(new[] { over, under }).ToList();
        Assert.DoesNotContain(all, b => b.Overlaps(card));
        foreach (var ghost in new[] { over, under })
        {
            Assert.DoesNotContain(all.Where(b => b != ghost), b => ArchCanvasGeometry.LinkCrosses(ghost, card, b));
        }
    }

    [Fact]
    public void A_crowded_step_gets_a_spot_further_out_instead_of_one_pushed_past_its_neighbours()
    {
        // Every near spot of the middle step is taken (its neighbours left and right, cards over and under it).
        var left = new ArchCanvasRect(0, 0, 270, 66);
        var middle = new ArchCanvasRect(350, 0, 270, 66);
        var right = new ArchCanvasRect(700, 0, 270, 66);
        var over = new ArchCanvasRect(360, -170, 250, 100);
        var under = new ArchCanvasRect(360, 130, 250, 100);
        var placement = new ArchRoomPlacement(new[] { left, middle, right }, new[] { over, under }, () => Array.Empty<ArchEdgePath>());

        var (x, y, _) = placement.BestSpot(new[] { middle }, middle, CardW, CardH);

        var card = new ArchCanvasRect(x, y, CardW, CardH);
        Assert.DoesNotContain(new[] { left, middle, right, over, under }, b => b.Overlaps(card));
        Assert.True(!new[] { left, right, over, under }.Any(b => ArchCanvasGeometry.LinkCrosses(middle, card, b)), $"card at {x},{y}");
    }

    private static List<ArchStepVertex> Row(int count) => Enumerable.Range(0, count)
        .Select(i => new ArchStepVertex { NodeId = $"step:{i}", SubsystemId = "sub:core", SavedX = i * 350, SavedY = 0 })
        .ToList();

    private static List<StagingEdge> Chain(IReadOnlyList<ArchStepVertex> steps) =>
        steps.Zip(steps.Skip(1), (a, b) => new StagingEdge(a, b)).ToList();

    [Fact]
    public void A_loop_back_across_the_row_becomes_one_jump_beside_the_step_it_leaves()
    {
        var steps = Row(4);
        var back = new StagingEdge(steps[3], steps[0]);
        var card = Assert.Single(ArchJumpPlanner.Plan(steps, Chain(steps).Append(back).ToList()));

        Assert.Same(steps[0], card.Far);
        Assert.Same(steps[3], Assert.Single(card.Anchors));
        Assert.Equal("↩", card.Glyph);
        Assert.True(card.AnchorIsSource);
        Assert.Same(back, Assert.Single(card.Edges).Edge);
        var box = new ArchCanvasRect(card.X, card.Y, ArchRoomLinkVertex.JumpWidth, ArchRoomLinkVertex.JumpHeight);
        Assert.DoesNotContain(steps, s => ArchCanvasGeometry.RectOf(s).Overlaps(box));
        Assert.Equal(ArchCanvasGeometry.RectOf(steps[3]).CX, box.CX, 1);
    }

    [Fact]
    public void The_main_path_and_short_edges_never_become_jumps()
    {
        var steps = Row(4);
        Assert.Empty(ArchJumpPlanner.Plan(steps, Chain(steps)));
    }

    [Fact]
    public void A_clear_edge_along_its_row_stays_an_edge_until_it_is_much_longer()
    {
        // Two columns apart with an empty column between: longer than MaxEdgeLength, but nothing is in the way.
        var a = new ArchStepVertex { NodeId = "step:a", SubsystemId = "sub:core", SavedX = 0, SavedY = 0 };
        var b = new ArchStepVertex { NodeId = "step:b", SubsystemId = "sub:core", SavedX = 0, SavedY = 300 };
        // The main path is a → b → c, below; the side edge from a is the one judged.
        var c = new ArchStepVertex { NodeId = "step:c", SubsystemId = "sub:core", SavedX = 350, SavedY = 300 };
        List<StagingEdge> With(ArchStepVertex side) => new() { new(a, b), new(b, c), new(a, side) };
        var far = new ArchStepVertex { NodeId = "step:far", SubsystemId = "sub:core", SavedX = 920, SavedY = 0 };
        Assert.True(Math.Abs(ArchCanvasGeometry.RectOf(far).CX - ArchCanvasGeometry.RectOf(a).CX) > ArchJumpPlanner.MaxEdgeLength);
        Assert.Empty(ArchJumpPlanner.Plan(new[] { a, b, c, far }, With(far)));

        // As long, but down a row and still clear: an edge too, up to MaxClearEdgeLength.
        var low = new ArchStepVertex { NodeId = "step:low", SubsystemId = "sub:core", SavedX = 920, SavedY = 300 };
        Assert.Empty(ArchJumpPlanner.Plan(new[] { a, b, c, low }, With(low)));

        // Past MaxClearEdgeLength down a row: a jump.
        var lower = new ArchStepVertex { NodeId = "step:lower", SubsystemId = "sub:core", SavedX = 1250, SavedY = 300 };
        Assert.True(Math.Abs(ArchCanvasGeometry.RectOf(lower).CX - ArchCanvasGeometry.RectOf(a).CX) > ArchJumpPlanner.MaxClearEdgeLength);
        Assert.Same(lower, Assert.Single(ArchJumpPlanner.Plan(new[] { a, b, c, lower }, With(lower))).Far);

        // Past MaxClearRowEdgeLength along the row: a jump too.
        var farther = new ArchStepVertex { NodeId = "step:farther", SubsystemId = "sub:core", SavedX = 1800, SavedY = 0 };
        Assert.Same(farther, Assert.Single(ArchJumpPlanner.Plan(new[] { a, b, c, farther }, With(farther))).Far);
    }

    [Fact]
    public void At_most_three_jump_cards_are_shown_and_they_never_overlap()
    {
        var steps = Row(9);
        var extra = new[] { (8, 0), (7, 2), (6, 1), (8, 4), (5, 0) }.Select(p => new StagingEdge(steps[p.Item1], steps[p.Item2]));
        var cards = ArchJumpPlanner.Plan(steps, Chain(steps).Concat(extra).ToList());

        Assert.Equal(ArchJumpPlanner.MaxJumpCards, cards.Count);
        var boxes = cards.Select(c => new ArchCanvasRect(c.X, c.Y, ArchRoomLinkVertex.JumpWidth, ArchRoomLinkVertex.JumpHeight)).ToList();
        for (int i = 0; i < boxes.Count; i++)
        {
            Assert.DoesNotContain(steps, s => ArchCanvasGeometry.RectOf(s).Overlaps(boxes[i]));
            Assert.DoesNotContain(boxes.Skip(i + 1), b => b.Overlaps(boxes[i]));
        }
    }

    /// <summary>
    /// A card is crossed only as the edge is drawn: the straight line between centres clipping a card's corner, where the
    /// curve passes by, leaves a short edge an edge.
    /// </summary>
    [Fact]
    public void A_short_edge_whose_straight_line_only_clips_a_card_the_curve_misses_stays_an_edge()
    {
        var a = new ArchStepVertex { NodeId = "step:a", SubsystemId = "sub:core", SavedX = 0, SavedY = 0 };
        var b = new ArchStepVertex { NodeId = "step:b", SubsystemId = "sub:core", SavedX = 350, SavedY = 0 };
        var far = new ArchStepVertex { NodeId = "step:far", SubsystemId = "sub:core", SavedX = 300, SavedY = -650 };
        var near = new ArchStepVertex { NodeId = "step:near", SubsystemId = "sub:core", SavedX = 350, SavedY = -500 };
        var (ra, rf, rn) = (ArchCanvasGeometry.RectOf(a), ArchCanvasGeometry.RectOf(far), ArchCanvasGeometry.RectOf(near));
        Assert.True(ArchCanvasGeometry.SegmentCrosses(ra.CX, ra.CY, rf.CX, rf.CY, rn));
        Assert.False(ArchCanvasGeometry.PathCrosses(ArchEdgePath.Between(ra, rf), rn));

        Assert.Empty(ArchJumpPlanner.Plan(new[] { a, b, far, near }, new List<StagingEdge> { new(a, b), new(a, far) }));
    }

    /// <summary>A jump card keeps off the edges still drawn: with one running through each side of its step, it moves a row out.</summary>
    [Fact]
    public void A_jump_card_is_not_put_on_an_edge()
    {
        var steps = Row(4);
        var under = (From: Step("step:p", 600, 140), To: Step("step:q", 1500, 140));
        var over = (From: Step("step:p2", 600, -150), To: Step("step:q2", 1500, -150));
        var all = steps.Concat(new[] { under.From, under.To, over.From, over.To }).ToList();
        var lines = new[] { new StagingEdge(under.From, under.To), new StagingEdge(over.From, over.To) };
        var back = new StagingEdge(steps[3], steps[0]);

        var card = Assert.Single(ArchJumpPlanner.Plan(all, Chain(steps).Concat(lines).Append(back).ToList()));

        var box = new ArchCanvasRect(card.X, card.Y, ArchRoomLinkVertex.JumpWidth, ArchRoomLinkVertex.JumpHeight);
        Assert.All(lines, line => Assert.True(ArchCanvasGeometry.CardClearOfEdge(line, box)));
        Assert.DoesNotContain(all, s => ArchCanvasGeometry.RectOf(s).Overlaps(box));

        static ArchStepVertex Step(string id, double x, double y) => new() { NodeId = id, SubsystemId = "sub:core", SavedX = x, SavedY = y };
    }

    [Fact]
    public void Neighbours_jumping_to_the_same_step_share_one_card()
    {
        var steps = Row(6);
        var edges = Chain(steps).Concat(new[] { new StagingEdge(steps[5], steps[0]), new StagingEdge(steps[4], steps[0]) }).ToList();
        var card = Assert.Single(ArchJumpPlanner.Plan(steps, edges));
        Assert.Equal(2, card.Anchors.Count);
        Assert.Equal(2, card.Edges.Count);
    }

    [Fact]
    public void A_card_keeps_clear_of_a_card_it_would_only_nearly_touch()
    {
        // The step's right-hand spot ends 2 units over a ghost: it overlaps nothing, but would read as one card with it.
        var step = new ArchCanvasRect(0, 0, 270, 66);
        var ghost = new ArchCanvasRect(360, 67, ArchRoomLinkVertex.GhostWidth, ArchRoomLinkVertex.GhostHeight);
        var placement = new ArchRoomPlacement(new[] { step }, new[] { ghost }, () => Array.Empty<ArchEdgePath>());

        var (x, y, _) = placement.BestSpot(new[] { ghost }, step, CardW, CardH);

        var card = new ArchCanvasRect(x, y, CardW, CardH);
        double gapX = Math.Max(ghost.X - (card.X + card.W), card.X - (ghost.X + ghost.W));
        double gapY = Math.Max(ghost.Y - (card.Y + card.H), card.Y - (ghost.Y + ghost.H));
        Assert.True(Math.Max(gapX, gapY) >= ArchRoomPlacement.StackGap, $"card at ({x}, {y}) is {Math.Max(gapX, gapY)} from the ghost");
    }

    [Fact]
    public void Room_cards_ghosts_and_jumps_reserve_a_second_title_line_that_grows_with_the_font()
    {
        // A second title line at offset 0 (12.5 pt, 1.33 spacing), plus the one-line card's growth (title and meta lines)
        // per point of font size: the heights measured on the WPF cards.
        Assert.Equal(17, ArchCardHeights.TextAllowanceAt(0));
        Assert.Equal(33, ArchCardHeights.TextAllowanceAt(4));
        Assert.Equal(1, ArchCardHeights.TextAllowanceAt(-4));
        Assert.Equal(59 + ArchCardHeights.TextAllowance, ArchRoomLinkVertex.GhostHeight);
        Assert.Equal(64 + ArchCardHeights.TextAllowance, ArchRoomLinkVertex.CardHeight);
        Assert.Equal(59 + ArchCardHeights.TextAllowance, ArchRoomLinkVertex.JumpHeight);
        // The title's limit grows with the font: two lines fit at every size, a third never does.
        Assert.Equal(36, ArchCardHeights.TitleMaxHeightAt(0));
        Assert.Equal(24.48, ArchCardHeights.TitleMaxHeightAt(-4), 2);
        Assert.Equal(47.52, ArchCardHeights.TitleMaxHeightAt(4), 2);
    }

    [Fact]
    public void Expanding_moves_only_cards_below_in_same_column_and_details_height_grows_with_wrapped_lines()
    {
        var cards = new[]
        {
            new ArchCardBox("grown", 100, 100, 270, 66),
            new ArchCardBox("below", 110, 200, 270, 66),
            new ArchCardBox("above", 100, 0, 270, 66),
            new ArchCardBox("beside", 500, 220, 270, 66),
            new ArchCardBox("touching", 362, 300, 270, 66)
        };

        var moves = ArchExpandRoom.PushDown(cards, "grown", 60);
        Assert.Equal(new[] { "below" }, moves.Keys);
        Assert.Equal(260, moves["below"]);
        Assert.Empty(ArchExpandRoom.PushDown(cards, "grown", 0));
        Assert.Empty(ArchExpandRoom.PushDown(cards, "missing", 60));

        Assert.Equal(0, ArchCardDetails.EstimateExtraHeight(Array.Empty<ArchCardDetailLine>()));
        Assert.Equal(8 + 15, ArchCardDetails.EstimateExtraHeight(new[] { new ArchCardDetailLine(null, "Short.") }));
        Assert.Equal(8 + 3 * 15, ArchCardDetails.EstimateExtraHeight(new[] { new ArchCardDetailLine(null, new string('x', 120)) }));
    }

    [Fact]
    public void FlowsOverview_AggregatesHandOversByMajorityDirection_AndBreaksTiesFromEarlierRoom()
    {
        var noReport = new ArchEvaluationReport(true, new Dictionary<string, ArchSubsystemStalenessResult>(), Array.Empty<ArchDivergenceEdge>());
        (string From, string To, string Label) OverviewArrow(params (string From, string To)[] handOvers)
        {
            var steps = new List<ArchStepNode>();
            var edges = new List<ArchStepEdge>();
            foreach (var flow in new[] { "a", "b" })
            {
                steps.Add(new ArchStepNode($"step:{flow}0", "sub:x", $"{flow} 0", "s", FlowId: $"flow:{flow}"));
                steps.Add(new ArchStepNode($"step:{flow}1", "sub:x", $"{flow} 1", "s", FlowId: $"flow:{flow}"));
                edges.Add(new ArchStepEdge($"e:{flow}", $"step:{flow}0", $"step:{flow}1", "ok"));
            }
            int i = 0;
            foreach (var (from, to) in handOvers) edges.Add(new ArchStepEdge($"h:{i++}", from, to, "hand over"));
            var graph = new ArchLevel1Graph("sub:x", steps, edges,
                Flows: new[] { new ArchLevel1Flow("flow:a", "A", IsMain: true), new ArchLevel1Flow("flow:b", "B") });
            var sub = new ArchSubsystemNode("sub:x", "X", "", Array.Empty<string>(), "src/X", Level1Graph: graph);
            var projected = ArchGraphProjector.ProjectFlowsOverview(sub, noReport, _ => { });
            var edge = Assert.Single(projected.Edges.OfType<StagingEdge>());
            return (((ArchFlowCardVertex)edge.Source).Title, ((ArchFlowCardVertex)edge.Target).Title, edge.ConditionLabel);
        }

        Assert.Equal(("B", "A", "3 hand-overs · 2 back"),
            OverviewArrow(("step:a1", "step:b0"), ("step:a0", "step:b1"), ("step:b1", "step:a0"), ("step:b0", "step:a1"), ("step:b1", "step:a1")));
        Assert.Equal(("A", "B", "1 hand-over · 1 back"), OverviewArrow(("step:b1", "step:a0"), ("step:a1", "step:b0")));
        Assert.Equal(("B", "A", "2 hand-overs"), OverviewArrow(("step:b1", "step:a0"), ("step:b0", "step:a0")));
    }

    private static ArchStepVertex PlacedStep(string id, double x, double y) =>
        new() { NodeId = $"step:{id}", SubsystemId = "sub:core", SavedX = x, SavedY = y };

    [Fact]
    public void NudgeTargets_LongJump_KeepsFarStepAtOriginalPosition()
    {
        var a = PlacedStep("a", 0, 0);
        var b = PlacedStep("b", 0, 300);
        var c = PlacedStep("c", 350, 300);
        var far = PlacedStep("far", 1250, 300);
        var placed = new IArchPositionedVertex[] { a, b, c, far };
        var edges = new List<StagingEdge> { new(a, b), new(b, c), new(a, far) };

        var plan = ArchJumpPlanner.Plan(placed, edges);
        Assert.Single(plan);

        var moved = ArchJumpPlanner.NudgeTargets(placed, edges, plan);

        Assert.Empty(moved);
        Assert.Equal((1250.0, 300.0), (far.SavedX!.Value, far.SavedY!.Value));
    }

    [Fact]
    public void NudgeTargets_BlockedOnAllSides_RestoresOriginalPosition()
    {
        var start = PlacedStep("start", 300, 1234);
        var dispatch = PlacedStep("dispatch", 1110, 1234);
        var mid = PlacedStep("mid", 1900, 1234);
        var mid2 = PlacedStep("mid2", 2600, 1234);
        var end = PlacedStep("end", 3300, 1234);
        var probe = PlacedStep("probe", 1570, 960);
        var ingest = PlacedStep("ingest", 1720, 690);
        // Box ingest in on all 4 sides (with after right beside it) so every offset within NudgeReach overlaps a card.
        var after = PlacedStep("after", 2015, 690);
        var blockers = new[]
        {
            PlacedStep("block-l", 1425, 690),
            PlacedStep("block-u", 1720, 599),
            PlacedStep("block-d", 1720, 781)
        };
        var placed = new IArchPositionedVertex[] { start, dispatch, mid, mid2, end, probe, ingest, after }
            .Concat(blockers).ToList();
        var edges = new List<StagingEdge>
        {
            new(start, dispatch), new(dispatch, mid), new(mid, mid2), new(mid2, end),
            new(dispatch, probe), new(dispatch, ingest), new(ingest, after)
        };

        var plan = ArchJumpPlanner.Plan(placed, edges);
        Assert.Contains(plan, c => ReferenceEquals(c.Far, ingest));

        var moved = ArchJumpPlanner.NudgeTargets(placed, edges, plan);

        Assert.Empty(moved);
        Assert.Equal((1720.0, 690.0), (ingest.SavedX!.Value, ingest.SavedY!.Value));
    }

    [Fact]
    public void NudgeTargets_WhenJumpCandidatesExceedMaxJumpCards_StillNudgesCrossingTarget()
    {
        var start = PlacedStep("start", 300, 1234);
        var dispatch = PlacedStep("dispatch", 1110, 1234);
        var mid = PlacedStep("mid", 1900, 1234);
        var mid2 = PlacedStep("mid2", 2600, 1234);
        var end = PlacedStep("end", 3300, 1234);
        var probe = PlacedStep("probe", 1570, 960);
        var ingest = PlacedStep("ingest", 1720, 690);
        var after = PlacedStep("after", 2100, 690);
        // Two extra clear long edges (> MaxClearEdgeLength) saturate MaxJumpCards = 2 even after dispatch → ingest is cleared.
        var far1 = PlacedStep("far1", 300, 2600);
        var far2 = PlacedStep("far2", 1900, 2600);

        var placed = new IArchPositionedVertex[] { start, dispatch, mid, mid2, end, probe, ingest, after, far1, far2 };
        var edges = new List<StagingEdge>
        {
            new(start, dispatch), new(dispatch, mid), new(mid, mid2), new(mid2, end),
            new(dispatch, probe), new(dispatch, ingest), new(ingest, after),
            new(start, far1), new(mid, far2)
        };

        var plan = ArchJumpPlanner.Plan(placed, edges);
        Assert.Equal(ArchJumpPlanner.MaxJumpCards, plan.Count);
        Assert.Contains(plan, c => ReferenceEquals(c.Far, ingest));

        var moved = ArchJumpPlanner.NudgeTargets(placed, edges, plan);

        Assert.True(moved.ContainsKey(ingest.NodeId));
        Assert.Equal((ingest.SavedX!.Value, ingest.SavedY!.Value), moved[ingest.NodeId]);
        var afterPlan = ArchJumpPlanner.Plan(placed, edges);
        Assert.DoesNotContain(afterPlan, c => ReferenceEquals(c.Far, ingest));
    }
}
