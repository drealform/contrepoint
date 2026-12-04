using System.ComponentModel;
using WonderBuild.Presentation.Staging.Common;
using WonderBuild.Presentation.Staging.ViewModels.Graph;
using static WonderBuild.Presentation.Tests.LayoutGraphBuilder;

namespace WonderBuild.Presentation.Tests;

/// <summary>A plan task is placed under its nearest need (the one in the deepest layer), so a chain runs straight.</summary>
public sealed class StagingDagLayoutPlanNeedTests
{
    private const double CardWidth = 200;
    private const double CardHeight = 100;

    private static (double Width, double Height) Fixed(IStagingVertex _) => (CardWidth, CardHeight);

    private sealed class Plan
    {
        public StagingGraph Graph { get; } = new();
        public PlanGoalVertex Goal { get; } = new(new FakePlan());
        public PlanTaskVertex T1 { get; } = Task(1);
        public PlanTaskVertex T2 { get; } = Task(2);
        public PlanTaskVertex T3 { get; } = Task(3);
        public PlanTaskVertex T4 { get; } = Task(4);
    }

    /// <summary>t1 to t2 to t3 is a chain; t4 needs t1 and t3. The two need edges of t4 are added in the order given.</summary>
    private static Plan ChainWithTaskNeedingFirstAndLast(bool firstNeedAddedFirst)
    {
        var plan = new Plan();
        var graph = plan.Graph;
        foreach (IStagingVertex vertex in new IStagingVertex[] { plan.Goal, plan.T1, plan.T2, plan.T3, plan.T4 }) graph.AddVertex(vertex);

        graph.AddEdge(new StagingEdge(plan.Goal, plan.T1));
        graph.AddEdge(Need(plan.T1, plan.T2));
        graph.AddEdge(Need(plan.T2, plan.T3));
        if (firstNeedAddedFirst)
        {
            graph.AddEdge(Need(plan.T1, plan.T4));
            graph.AddEdge(Need(plan.T3, plan.T4));
        }
        else
        {
            graph.AddEdge(Need(plan.T3, plan.T4));
            graph.AddEdge(Need(plan.T1, plan.T4));
        }

        return plan;
    }

    private static StagingEdge Need(IStagingVertex source, IStagingVertex target) =>
        new(source, target) { Kind = StagingEdgeKind.PlanNeed };

    private static PlanTaskVertex Task(int number) => new(new FakeTask(number));

    [Theory]
    [InlineData(StagingLayoutOrientation.LeftToRight, true)]
    [InlineData(StagingLayoutOrientation.LeftToRight, false)]
    [InlineData(StagingLayoutOrientation.TopDown, true)]
    [InlineData(StagingLayoutOrientation.TopDown, false)]
    public void A_task_needing_the_first_and_the_last_of_a_chain_sits_after_the_last_in_its_thread(StagingLayoutOrientation orientation, bool firstNeedAddedFirst)
    {
        var plan = ChainWithTaskNeedingFirstAndLast(firstNeedAddedFirst);

        var layout = StagingDagLayoutCalculator.CalculateLayout(plan.Graph, Fixed, orientation);

        var t3 = layout.Slots[plan.T3];
        var t4 = layout.Slots[plan.T4];
        Assert.Equal(t3.Layer + 1, t4.Layer);
        Assert.Equal(CentreAcross(t3, orientation), CentreAcross(t4, orientation), Tolerance);
        Assert.Equal(AcrossStart(t3, orientation), AcrossStart(t4, orientation), Tolerance);
        Assert.True(AlongStart(t4, orientation) > AlongStart(t3, orientation));
        Assert.Equal(CentreAcross(layout.Slots[plan.T1], orientation), CentreAcross(t4, orientation), Tolerance); // the whole chain is one thread
    }

    [Theory]
    [InlineData(StagingLayoutOrientation.LeftToRight)]
    [InlineData(StagingLayoutOrientation.TopDown)]
    public void The_slots_do_not_depend_on_the_order_the_need_edges_were_added(StagingLayoutOrientation orientation)
    {
        var a = ChainWithTaskNeedingFirstAndLast(firstNeedAddedFirst: true);
        var b = ChainWithTaskNeedingFirstAndLast(firstNeedAddedFirst: false);

        var layoutA = StagingDagLayoutCalculator.CalculateLayout(a.Graph, Fixed, orientation);
        var layoutB = StagingDagLayoutCalculator.CalculateLayout(b.Graph, Fixed, orientation);

        var pairs = new (IStagingVertex First, IStagingVertex Second)[]
        {
            (a.Goal, b.Goal), (a.T1, b.T1), (a.T2, b.T2), (a.T3, b.T3), (a.T4, b.T4)
        };
        foreach (var (first, second) in pairs)
        {
            var slotA = layoutA.Slots[first];
            var slotB = layoutB.Slots[second];
            Assert.Equal((slotA.Layer, slotA.X, slotA.Y), (slotB.Layer, slotB.X, slotB.Y));
        }
    }

    [Theory]
    [InlineData(StagingLayoutOrientation.LeftToRight)]
    [InlineData(StagingLayoutOrientation.TopDown)]
    public void A_task_with_a_single_need_is_aligned_with_it_when_it_is_its_only_child(StagingLayoutOrientation orientation)
    {
        var graph = new StagingGraph();
        var goal = new PlanGoalVertex(new FakePlan());
        var first = Task(1);
        var second = Task(2);
        foreach (IStagingVertex vertex in new IStagingVertex[] { goal, first, second }) graph.AddVertex(vertex);
        graph.AddEdge(new StagingEdge(goal, first));
        graph.AddEdge(Need(first, second));

        var layout = StagingDagLayoutCalculator.CalculateLayout(graph, Fixed, orientation);

        Assert.Equal(layout.Slots[first].Layer + 1, layout.Slots[second].Layer);
        Assert.Equal(CentreAcross(layout.Slots[first], orientation), CentreAcross(layout.Slots[second], orientation), Tolerance);
    }

    /// <summary>Twelve tasks with no needs share a layer; "10." must not come before "2." (task numbers sort as numbers, not text).</summary>
    [Theory]
    [InlineData(StagingLayoutOrientation.LeftToRight)]
    [InlineData(StagingLayoutOrientation.TopDown)]
    public void Tasks_in_one_layer_follow_their_numbers(StagingLayoutOrientation orientation)
    {
        var graph = new StagingGraph();
        var goal = new PlanGoalVertex(new FakePlan());
        graph.AddVertex(goal);
        var tasks = Enumerable.Range(1, 12).Select(Task).ToList();
        foreach (var task in tasks)
        {
            graph.AddVertex(task);
            graph.AddEdge(new StagingEdge(goal, task));
        }

        var layout = StagingDagLayoutCalculator.CalculateLayout(graph, Fixed, orientation);

        Assert.Single(tasks.Select(t => layout.Slots[t].Layer).Distinct());
        var placed = tasks.OrderBy(t => AcrossStart(layout.Slots[t], orientation)).Select(t => t.Task.Number);
        Assert.Equal(Enumerable.Range(1, 12), placed);
    }

    private sealed class FakePlan : IPlanGraphSource
    {
        public Guid? PlanId { get; } = Guid.NewGuid();
        public IReadOnlyList<IPlanTaskNode> TaskNodes => Array.Empty<IPlanTaskNode>();
        public IReadOnlyList<PlanChallenge> RootChallenges => Array.Empty<PlanChallenge>();
        public event Action? StructureChanged { add { } remove { } }
        public event PropertyChangedEventHandler? PropertyChanged { add { } remove { } }

        public void OnChallengeChosen(PlanChallenge challenge)
        {
        }
    }

    private sealed class FakeTask(int number) : IPlanTaskNode
    {
        public Guid Id { get; } = Guid.NewGuid();
        public int Number { get; } = number;
        public string Title => $"Task {Number}";
        public IReadOnlyList<Guid> NeedIds => Array.Empty<Guid>();
        public Guid? TaskRecordId => null;
        public bool IsActive => false;
        public bool HasSettledRun => false;
        public event PropertyChangedEventHandler? PropertyChanged { add { } remove { } }
    }
}
