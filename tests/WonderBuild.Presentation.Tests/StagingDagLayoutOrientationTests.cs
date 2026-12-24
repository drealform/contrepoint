using WonderBuild.Presentation.Staging.Common;
using WonderBuild.Presentation.Staging.ViewModels.Graph;
using static WonderBuild.Presentation.Tests.LayoutGraphBuilder;

namespace WonderBuild.Presentation.Tests;

/// <summary>Layout orientation: left-to-right is the top-down placement with the axes swapped.</summary>
public sealed class StagingDagLayoutOrientationTests
{
    private static StagingDagLayoutResult LeftToRight(StagingGraph graph, Func<IStagingVertex, (double Width, double Height)>? estimator = null) =>
        StagingDagLayoutCalculator.CalculateLayout(graph, estimator, StagingLayoutOrientation.LeftToRight);

    [Theory]
    [InlineData(StagingLayoutOrientation.TopDown, StagingDagLayoutCalculator.DefaultVerticalLayerGap)]
    [InlineData(StagingLayoutOrientation.LeftToRight, StagingDagLayoutCalculator.LeftToRightLayerGap)]
    public void A_files_changes_form_a_straight_column_with_a_layer_gap_between_layers(StagingLayoutOrientation orientation, double layerGap)
    {
        var (graph, root) = RootOnly();
        var changes = new[] { Change("a1"), Change("a2"), Change("a3") };
        var file = ThreadedFile(graph, root, "A.cs", changes);

        var layout = StagingDagLayoutCalculator.CalculateLayout(graph, null, orientation);

        Assert.True(layout.Slots[root].Layer < layout.Slots[file].Layer);
        AssertStraightColumn(layout, orientation, file, changes);

        foreach (int layer in layout.Slots.Values.Select(s => s.Layer).Distinct().Where(l => l > 0))
        {
            double previousEnd = layout.Slots.Values.Where(s => s.Layer == layer - 1).Max(s => AlongEnd(s, orientation));
            foreach (var slot in layout.Slots.Values.Where(s => s.Layer == layer))
            {
                Assert.True(
                    AlongStart(slot, orientation) >= previousEnd + layerGap - Tolerance,
                    $"Layer {layer} starts too close to the previous layer.");
            }
        }
    }

    [Theory]
    [InlineData(StagingLayoutOrientation.TopDown, 0.0)]
    [InlineData(StagingLayoutOrientation.LeftToRight, StagingDagLayoutCalculator.LeftToRightSiblingGap)]
    public void Two_files_do_not_overlap_and_the_root_is_centred_over_them(StagingLayoutOrientation orientation, double siblingGap)
    {
        var (graph, root) = RootOnly();
        var aChanges = new[] { Change("a1"), Change("a2") };
        var bChanges = new[] { Change("b1"), Change("b2") };
        var fileA = ThreadedFile(graph, root, "A.cs", aChanges);
        var fileB = ThreadedFile(graph, root, "B.cs", bChanges);

        var layout = StagingDagLayoutCalculator.CalculateLayout(graph, null, orientation);

        AssertStraightColumn(layout, orientation, fileA, aChanges);
        AssertStraightColumn(layout, orientation, fileB, bChanges);

        var threadA = new IStagingVertex[] { fileA }.Concat(aChanges).Select(v => layout.Slots[v]).ToList();
        var threadB = new IStagingVertex[] { fileB }.Concat(bChanges).Select(v => layout.Slots[v]).ToList();
        double aStart = threadA.Min(s => AcrossStart(s, orientation)), aEnd = threadA.Max(s => AcrossEnd(s, orientation));
        double bStart = threadB.Min(s => AcrossStart(s, orientation)), bEnd = threadB.Max(s => AcrossEnd(s, orientation));

        bool aFirst = aEnd <= bStart;
        Assert.True(aFirst || bEnd <= aStart, "The two files' threads overlap.");
        double gap = aFirst ? bStart - aEnd : aStart - bEnd;
        Assert.True(gap >= siblingGap - Tolerance, $"Threads are only {gap} apart.");

        double midpoint = (CentreAcross(layout.Slots[fileA], orientation) + CentreAcross(layout.Slots[fileB], orientation)) / 2.0;
        Assert.Equal(midpoint, CentreAcross(layout.Slots[root], orientation), Tolerance);
    }

    [Theory]
    [InlineData(StagingLayoutOrientation.TopDown)]
    [InlineData(StagingLayoutOrientation.LeftToRight)]
    public void A_cross_file_dependency_moves_the_dependent_along_but_keeps_it_in_its_files_thread(StagingLayoutOrientation orientation)
    {
        var (graph, root) = RootOnly();
        var a1 = Change("a1");
        var a2 = Change("a2");
        var b1 = Change("b1");
        var fileA = ThreadedFile(graph, root, "A.cs", a1, a2);
        var fileB = ThreadedFile(graph, root, "B.cs", b1);

        var before = StagingDagLayoutCalculator.CalculateLayout(graph, null, orientation);
        graph.AddEdge(new StagingEdge(a2, b1, "#E5C07B") { Kind = StagingEdgeKind.Dependency, Reason = "depends on a2" });
        var after = StagingDagLayoutCalculator.CalculateLayout(graph, null, orientation);

        Assert.True(after.Slots[b1].Layer > after.Slots[a2].Layer);
        Assert.True(after.Slots[b1].Layer > before.Slots[b1].Layer);
        Assert.True(AlongStart(after.Slots[b1], orientation) > AlongStart(before.Slots[b1], orientation));
        Assert.True(AlongStart(after.Slots[b1], orientation) > AlongStart(after.Slots[a2], orientation));
        Assert.Equal(CentreAcross(after.Slots[fileB], orientation), CentreAcross(after.Slots[b1], orientation), Tolerance);
        Assert.Equal(AcrossStart(before.Slots[b1], orientation), AcrossStart(after.Slots[b1], orientation), Tolerance);
        AssertStraightColumn(after, orientation, fileA, a1, a2);
    }

    [Fact]
    public void LeftToRight_slots_keep_the_real_width_and_height_and_layers_grow_with_x()
    {
        var (graph, root) = RootOnly();
        var changes = new[] { Change("a1"), Change("a2") };
        var file = ThreadedFile(graph, root, "A.cs", changes);

        var layout = LeftToRight(graph, v => v is MutationVertex ? (500.0, 50.0) : (200.0, 120.0));

        foreach (var change in changes)
        {
            Assert.Equal((500.0, 50.0), (layout.Slots[change].EstimatedWidth, layout.Slots[change].EstimatedHeight));
        }
        Assert.Equal((200.0, 120.0), (layout.Slots[root].EstimatedWidth, layout.Slots[root].EstimatedHeight));
        Assert.Equal((200.0, 120.0), (layout.Slots[file].EstimatedWidth, layout.Slots[file].EstimatedHeight));

        var ordered = layout.Slots.Values.OrderBy(s => s.Layer).ToList();
        for (int i = 1; i < ordered.Count; i++)
        {
            Assert.True(ordered[i].Layer > ordered[i - 1].Layer);
            Assert.True(ordered[i].X > ordered[i - 1].X);
        }
    }

    [Fact]
    public void TopDown_is_the_default_and_consecutive_layers_are_a_layer_gap_apart()
    {
        var (graph, root) = RootOnly();
        var changes = new[] { Change("a1"), Change("a2") };
        var file = ThreadedFile(graph, root, "A.cs", changes);
        Func<IStagingVertex, (double Width, double Height)> uniform = _ => (200.0, 100.0);

        var implicitLayout = StagingDagLayoutCalculator.CalculateLayout(graph, uniform);
        var explicitLayout = StagingDagLayoutCalculator.CalculateLayout(graph, uniform, StagingLayoutOrientation.TopDown);

        Assert.Equal(explicitLayout.TotalWidth, implicitLayout.TotalWidth);
        Assert.Equal(explicitLayout.TotalHeight, implicitLayout.TotalHeight);
        Assert.Equal(explicitLayout.Slots.Count, implicitLayout.Slots.Count);
        foreach (var (vertex, slot) in explicitLayout.Slots) Assert.Equal(slot, implicitLayout.Slots[vertex]);

        var chain = new IStagingVertex[] { root, file, changes[0], changes[1] };
        for (int i = 1; i < chain.Length; i++)
        {
            double expected = implicitLayout.Slots[chain[i - 1]].Y + 100.0 + StagingDagLayoutCalculator.DefaultVerticalLayerGap;
            Assert.Equal(expected, implicitLayout.Slots[chain[i]].Y, Tolerance);
        }
    }

    [Theory]
    [InlineData(StagingLayoutOrientation.TopDown)]
    [InlineData(StagingLayoutOrientation.LeftToRight)]
    public void A_small_graph_gets_at_least_the_minimum_canvas(StagingLayoutOrientation orientation)
    {
        var (graph, root) = RootOnly();
        ThreadedFile(graph, root, "A.cs", Change("a1"));

        var layout = StagingDagLayoutCalculator.CalculateLayout(graph, null, orientation);

        Assert.True(layout.TotalWidth >= 1400.0, $"TotalWidth {layout.TotalWidth}");
        Assert.True(layout.TotalHeight >= 900.0, $"TotalHeight {layout.TotalHeight}");
    }

    [Fact]
    public void LeftToRight_total_width_grows_with_the_depth_of_the_graph()
    {
        var (graph, root) = RootOnly();
        var changes = Enumerable.Range(1, 8).Select(i => Change($"a{i}")).ToArray();
        ThreadedFile(graph, root, "A.cs", changes);

        var layout = LeftToRight(graph);

        Assert.True(layout.TotalWidth > 1400.0, $"TotalWidth {layout.TotalWidth}");
        double rightmost = layout.Slots.Values.Max(s => s.X + s.EstimatedWidth);
        Assert.True(layout.TotalWidth >= rightmost);
    }

    [Theory]
    [InlineData(StagingLayoutOrientation.TopDown)]
    [InlineData(StagingLayoutOrientation.LeftToRight)]
    public void An_empty_graph_gets_the_default_canvas_in_both_orientations(StagingLayoutOrientation orientation)
    {
        var layout = StagingDagLayoutCalculator.CalculateLayout(new StagingGraph(), null, orientation);

        Assert.Empty(layout.Slots);
        Assert.Equal(1200.0, layout.TotalWidth);
        Assert.Equal(800.0, layout.TotalHeight);
    }

    [Fact]
    public void A_single_consultation_is_laid_out_the_same_in_both_orientations()
    {
        var graph = new StagingGraph();
        var ask = new AskResponseVertex("question", Array.Empty<IResponseSegment>(), new DummyClipboardService());
        graph.AddVertex(ask);

        var topDown = StagingDagLayoutCalculator.CalculateLayout(graph, null, StagingLayoutOrientation.TopDown);
        var leftToRight = StagingDagLayoutCalculator.CalculateLayout(graph, null, StagingLayoutOrientation.LeftToRight);

        Assert.Equal(topDown.Slots[ask], leftToRight.Slots[ask]);
        Assert.Equal(topDown.TotalWidth, leftToRight.TotalWidth);
        Assert.Equal(topDown.TotalHeight, leftToRight.TotalHeight);
    }

    private static readonly Func<IStagingVertex, (double Width, double Height)> Uniform = _ => (200.0, 100.0);

    private static StagingGraph ManySingleChangeFiles(int files)
    {
        var (graph, root) = RootOnly();
        for (int i = 0; i < files; i++) ThreadedFile(graph, root, $"F{i}.cs", Change($"c{i}"));
        return graph;
    }

    private static StagingGraph OneFileChain(int changes)
    {
        var (graph, root) = RootOnly();
        ThreadedFile(graph, root, "A.cs", Enumerable.Range(1, changes).Select(i => Change($"a{i}")).ToArray());
        return graph;
    }

    private static double Fit(StagingDagLayoutResult layout, double width, double height)
    {
        var bounds = StagingDagLayoutCalculator.GetContentBounds(layout);
        return Math.Min(1.0, Math.Min(width / bounds.Width, height / bounds.Height));
    }

    private static void AssertSameSlots(StagingDagLayoutResult expected, StagingDagLayoutResult actual)
    {
        Assert.Equal(expected.Slots.Count, actual.Slots.Count);
        foreach (var (vertex, slot) in expected.Slots) Assert.Equal(slot, actual.Slots[vertex]);
    }

    [Fact]
    public void Adaptive_many_single_change_files_in_a_wide_viewport_switch_from_left_to_right_to_top_down()
    {
        var graph = ManySingleChangeFiles(10);

        var (layout, orientation) = StagingDagLayoutCalculator.CalculateAdaptiveLayout(
            graph, Uniform, 1900.0, 700.0, StagingLayoutOrientation.LeftToRight);

        Assert.Equal(StagingLayoutOrientation.TopDown, orientation);
        AssertSameSlots(StagingDagLayoutCalculator.CalculateLayout(graph, Uniform, StagingLayoutOrientation.TopDown), layout);
    }

    [Fact]
    public void Adaptive_one_long_chain_in_a_wide_viewport_switches_from_top_down_to_left_to_right()
    {
        var graph = OneFileChain(8);

        var (layout, orientation) = StagingDagLayoutCalculator.CalculateAdaptiveLayout(
            graph, Uniform, 1900.0, 700.0, StagingLayoutOrientation.TopDown);

        Assert.Equal(StagingLayoutOrientation.LeftToRight, orientation);
        AssertSameSlots(StagingDagLayoutCalculator.CalculateLayout(graph, Uniform, StagingLayoutOrientation.LeftToRight), layout);
    }

    [Theory]
    [InlineData(StagingLayoutOrientation.TopDown)]
    [InlineData(StagingLayoutOrientation.LeftToRight)]
    public void Adaptive_keeps_the_current_orientation_when_the_other_is_better_by_less_than_the_advantage(StagingLayoutOrientation current)
    {
        var graph = OneFileChain(1);
        const double width = 380.0, height = 200.0;
        double topDownFit = Fit(StagingDagLayoutCalculator.CalculateLayout(graph, Uniform, StagingLayoutOrientation.TopDown), width, height);
        double leftToRightFit = Fit(StagingDagLayoutCalculator.CalculateLayout(graph, Uniform, StagingLayoutOrientation.LeftToRight), width, height);
        Assert.True(topDownFit < 1.0 && leftToRightFit < 1.0);
        double ratio = Math.Max(topDownFit, leftToRightFit) / Math.Min(topDownFit, leftToRightFit);
        Assert.InRange(ratio, 1.0, StagingDagLayoutCalculator.OrientationSwitchAdvantage);

        var (layout, orientation) = StagingDagLayoutCalculator.CalculateAdaptiveLayout(graph, Uniform, width, height, current);

        Assert.Equal(current, orientation);
        AssertSameSlots(StagingDagLayoutCalculator.CalculateLayout(graph, Uniform, current), layout);
    }

    [Theory]
    [InlineData(StagingLayoutOrientation.TopDown)]
    [InlineData(StagingLayoutOrientation.LeftToRight)]
    public void Adaptive_keeps_an_orientation_that_fits_at_full_size(StagingLayoutOrientation current)
    {
        var graph = ManySingleChangeFiles(3);

        var (layout, orientation) = StagingDagLayoutCalculator.CalculateAdaptiveLayout(graph, Uniform, 100000.0, 100000.0, current);

        Assert.Equal(current, orientation);
        AssertSameSlots(StagingDagLayoutCalculator.CalculateLayout(graph, Uniform, current), layout);
    }

    [Theory]
    [InlineData(0.0, 700.0, StagingLayoutOrientation.TopDown)]
    [InlineData(0.0, 700.0, StagingLayoutOrientation.LeftToRight)]
    [InlineData(1900.0, -1.0, StagingLayoutOrientation.TopDown)]
    [InlineData(1900.0, -1.0, StagingLayoutOrientation.LeftToRight)]
    [InlineData(0.0, 0.0, StagingLayoutOrientation.TopDown)]
    [InlineData(0.0, 0.0, StagingLayoutOrientation.LeftToRight)]
    public void Adaptive_with_a_non_positive_viewport_returns_the_current_orientation(double width, double height, StagingLayoutOrientation current)
    {
        var graph = ManySingleChangeFiles(10);

        var (layout, orientation) = StagingDagLayoutCalculator.CalculateAdaptiveLayout(graph, Uniform, width, height, current);

        Assert.Equal(current, orientation);
        AssertSameSlots(StagingDagLayoutCalculator.CalculateLayout(graph, Uniform, current), layout);
    }

    [Theory]
    [InlineData(false, StagingLayoutOrientation.TopDown)]
    [InlineData(false, StagingLayoutOrientation.LeftToRight)]
    [InlineData(true, StagingLayoutOrientation.TopDown)]
    [InlineData(true, StagingLayoutOrientation.LeftToRight)]
    public void Adaptive_with_fewer_than_two_vertices_returns_the_current_orientation(bool singleVertex, StagingLayoutOrientation current)
    {
        var graph = new StagingGraph();
        if (singleVertex) graph.AddVertex(new ChangeSetRootVertex());

        var (layout, orientation) = StagingDagLayoutCalculator.CalculateAdaptiveLayout(graph, Uniform, 10.0, 10.0, current);

        Assert.Equal(current, orientation);
        AssertSameSlots(StagingDagLayoutCalculator.CalculateLayout(graph, Uniform, current), layout);
    }

    [Fact]
    public void ContentBounds_are_the_min_and_max_of_the_slot_rectangles_without_canvas_padding()
    {
        var (graph, root) = RootOnly();
        var changes = new[] { Change("a1"), Change("a2") };
        ThreadedFile(graph, root, "A.cs", changes);
        var layout = LeftToRight(graph, Uniform);

        var bounds = StagingDagLayoutCalculator.GetContentBounds(layout);

        double left = layout.Slots.Values.Min(s => s.X), top = layout.Slots.Values.Min(s => s.Y);
        double right = layout.Slots.Values.Max(s => s.X + s.EstimatedWidth), bottom = layout.Slots.Values.Max(s => s.Y + s.EstimatedHeight);
        Assert.Equal((left, top, right - left, bottom - top), bounds);
        Assert.Equal(layout.Slots[root].X, bounds.Left, Tolerance);
        Assert.True(bounds.Left >= StagingDagLayoutCalculator.CanvasPaddingX - Tolerance);
        Assert.True(bounds.Left > 0.0 && bounds.Top > 0.0);
        Assert.True(bounds.Width < layout.TotalWidth && bounds.Height < layout.TotalHeight);
    }

    [Fact]
    public void ContentBounds_of_an_empty_layout_are_zero()
    {
        var layout = StagingDagLayoutCalculator.CalculateLayout(new StagingGraph(), null, StagingLayoutOrientation.TopDown);

        Assert.Equal((0.0, 0.0, 0.0, 0.0), StagingDagLayoutCalculator.GetContentBounds(layout));
    }
}
