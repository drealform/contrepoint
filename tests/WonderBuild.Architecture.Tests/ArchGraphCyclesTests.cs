using System.Linq;
using WonderBuild.Architecture;
using Xunit;

namespace WonderBuild.Architecture.Tests;

public sealed class ArchGraphCyclesTests
{
    [Fact]
    public void A_dag_has_no_cycles()
    {
        var cycles = ArchGraphCycles.Find(
            new[] { "a", "b", "c", "d" },
            new[] { ("a", "b"), ("a", "c"), ("b", "d"), ("c", "d") });

        Assert.Empty(cycles);
    }

    [Fact]
    public void A_loop_is_found_once_with_a_path_back_to_its_start()
    {
        // a → b → c → a, plus a tail c → d that is not part of the loop.
        var cycles = ArchGraphCycles.Find(
            new[] { "a", "b", "c", "d" },
            new[] { ("a", "b"), ("b", "c"), ("c", "a"), ("c", "d") });

        var cycle = Assert.Single(cycles);
        Assert.Equal(new[] { "a", "b", "c" }, cycle.NodeIds);
        Assert.Equal(new[] { "a", "b", "c", "a" }, cycle.Path);
    }

    [Fact]
    public void Separate_loops_and_a_self_loop_are_each_counted()
    {
        var cycles = ArchGraphCycles.Find(
            new[] { "a", "b", "retry", "x", "y" },
            new[] { ("a", "b"), ("b", "a"), ("retry", "retry"), ("x", "y") });

        Assert.Equal(2, cycles.Count);
        Assert.Contains(cycles, c => c.Path.SequenceEqual(new[] { "a", "b", "a" }));
        Assert.Contains(cycles, c => c.Path.SequenceEqual(new[] { "retry", "retry" }));
    }

    [Fact]
    public void Edges_to_nodes_outside_the_graph_are_ignored()
    {
        var cycles = ArchGraphCycles.Find(new[] { "a" }, new[] { ("a", "portal"), ("portal", "a") });

        Assert.Empty(cycles);
    }

    [Fact]
    public void A_long_chain_does_not_overflow_the_stack()
    {
        var ids = Enumerable.Range(0, 20000).Select(i => $"n{i}").ToArray();
        var edges = ids.Zip(ids.Skip(1), (s, t) => (s, t)).Append((ids[^1], ids[0]));

        var cycle = Assert.Single(ArchGraphCycles.Find(ids, edges));
        Assert.Equal(20000, cycle.NodeIds.Count);
    }
}

public sealed class ArchGraphKindBadgeTests
{
    [Fact]
    public void A_flow_with_a_retry_loop_is_flagged_and_its_tooltip_names_the_steps()
    {
        var titles = new System.Collections.Generic.Dictionary<string, string> { ["s1"] = "Fetch", ["s2"] = "Retry" };
        var loops = ArchGraphCycles.Find(new[] { "s1", "s2" }, new[] { ("s1", "s2"), ("s2", "s1") });

        var badge = WonderBuild.Presentation.Architecture.ArchShellStateBuilder.Badge("Call flow", "loop", loops, titles, "Call flow.");

        Assert.Equal("Call flow · 1 loop", badge.Text);
        Assert.True(badge.HasLoops);
        Assert.Contains("• Fetch → Retry → Fetch", badge.ToolTip);
    }

    [Fact]
    public void A_flow_without_loops_has_no_badge()
    {
        var badge = WonderBuild.Presentation.Architecture.ArchShellStateBuilder.Badge(
            "Call flow", "loop", System.Array.Empty<ArchGraphCycles.Cycle>(),
            new System.Collections.Generic.Dictionary<string, string>(), "Call flow.");

        Assert.Same(WonderBuild.Presentation.Architecture.ArchGraphKindBadge.None, badge);
    }

    [Fact]
    public void A_dependency_map_without_cycles_says_DAG()
    {
        var badge = WonderBuild.Presentation.Architecture.ArchShellStateBuilder.Badge(
            "Dependencies", "cycle", System.Array.Empty<ArchGraphCycles.Cycle>(),
            new System.Collections.Generic.Dictionary<string, string>(), "Dependencies.", acyclicSuffix: "DAG");

        Assert.Equal("Dependencies · DAG", badge.Text);
        Assert.False(badge.HasLoops);
    }

    [Fact]
    public void An_open_group_counts_only_the_cycles_among_its_projects()
    {
        // a <-> b loop outside the group; the group (c, d) has only c -> d and a link out to a.
        static ArchSubsystemNode P(string id) => new(id, id.ToUpperInvariant(), "", System.Array.Empty<string>(), id);
        var arch = new WorkspaceArchitectureRecord(
            "ws", null, new[] { P("a"), P("b"), P("c"), P("d") },
            new[]
            {
                new ArchSubsystemEdge("1", "a", "b", ReferenceCount: 1),
                new ArchSubsystemEdge("2", "b", "a", ReferenceCount: 1),
                new ArchSubsystemEdge("3", "c", "d", ReferenceCount: 1),
                new ArchSubsystemEdge("4", "d", "a", ReferenceCount: 1)
            });

        var top = WonderBuild.Presentation.Architecture.ArchShellStateBuilder.DependencyBadge(arch, null);
        var group = WonderBuild.Presentation.Architecture.ArchShellStateBuilder.DependencyBadge(arch, new[] { "c", "d" });

        Assert.Equal("Dependencies · 1 cycle", top.Text);
        Assert.Equal("Dependencies · DAG", group.Text);
        Assert.Contains("The whole workspace has 1 cycle", group.ToolTip);
        Assert.Equal(new[] { "a", "b" }, top.SafeLoopNodeIds.Order(System.StringComparer.Ordinal));
    }

    [Fact]
    public void A_flows_badge_counts_only_the_loops_among_the_steps_drawn_and_names_their_steps_for_the_hover()
    {
        // a <-> b drawn here; c <-> d in a room not drawn.
        static WonderBuild.Architecture.ArchStepNode S(string id) => new(id, "sub", id.ToUpperInvariant(), id);
        var flow = new WonderBuild.Architecture.ArchLevel1Graph("sub", new[] { S("a"), S("b"), S("c"), S("d") }, new[]
        {
            new WonderBuild.Architecture.ArchStepEdge("1", "a", "b"),
            new WonderBuild.Architecture.ArchStepEdge("2", "b", "a"),
            new WonderBuild.Architecture.ArchStepEdge("3", "c", "d"),
            new WonderBuild.Architecture.ArchStepEdge("4", "d", "c")
        });

        var room = WonderBuild.Presentation.Architecture.ArchShellStateBuilder.FlowBadge(flow, new[] { "a", "b" });
        var overview = WonderBuild.Presentation.Architecture.ArchShellStateBuilder.FlowBadge(flow, System.Array.Empty<string>());
        var none = WonderBuild.Presentation.Architecture.ArchShellStateBuilder.FlowBadge(flow, new[] { "a", "c" });

        Assert.Equal("Call flow · 1 loop", room.Text);
        Assert.Contains("The whole project has 2 loops", room.ToolTip);
        Assert.Equal(new[] { "a", "b" }, room.SafeLoopNodeIds.Order(System.StringComparer.Ordinal));
        Assert.Equal("Call flow · 2 loops", overview.Text);
        // No loop wholly drawn: no badge, as for a flow without loops.
        Assert.Equal(string.Empty, none.Text);
    }
}
