using System.ComponentModel;
using Microsoft.Extensions.DependencyInjection;
using WonderBuild.Core.History;
using WonderBuild.Core.Models;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.Staging.Common;
using WonderBuild.Presentation.Staging.ViewModels.Components;

namespace WonderBuild.Presentation.Tests;

/// <summary>
/// The graph direction the coordinator remembers: the task's own pick, saved in its snapshot, and, while a plan is shown,
/// the plan's own pick instead.
/// </summary>
public sealed class StagingGraphOrientationPreferenceTests
{
    private static StagingAreaCoordinatorViewModel CreateCoordinator() =>
        PresentationHost.Create().GetRequiredService<StagingAreaCoordinatorViewModel>();

    private static ChangeSet PlanOf(params string[] targetIds) => new PlanBuilder()
        .WithDirectTargets(targetIds.Select(id => PlanBuilder.Target(id, "Worker.cs", "Run")).ToArray())
        .Build();

    private static StagingAreaCoordinatorViewModel WithPlan()
    {
        var coordinator = CreateCoordinator();
        coordinator.BuildInitialGraph(PlanOf("m1"));
        return coordinator;
    }

    private static TaskGraphSnapshot SnapshotWith(string? orientation) =>
        new SnapshotBuilder(PlanOf("m1")).Build() with { LayoutOrientation = orientation };

    private static FakePlan Plan(string? orientation = null) => new() { GraphLayoutOrientation = orientation };

    public static TheoryData<Action<StagingAreaCoordinatorViewModel>> ResettingActions => new()
    {
        c => c.BuildInitialGraph(PlanOf("n1", "n2")),
        c => c.ShowLoadingGraph(),
        c => c.Clear(),
    };

    [Fact]
    public void SetPreferredGraphOrientation_SetsPropertyAndRaisesNotifications()
    {
        var coordinator = CreateCoordinator();
        int propertyChanges = 0;
        int queueChanges = 0;
        coordinator.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(StagingAreaCoordinatorViewModel.PreferredGraphOrientation)) propertyChanges++;
        };
        coordinator.OnMutationQueueStateChanged += () => queueChanges++;

        coordinator.SetPreferredGraphOrientation(StagingLayoutOrientation.TopDown);

        Assert.Equal(StagingLayoutOrientation.TopDown, coordinator.PreferredGraphOrientation);
        Assert.Equal(1, propertyChanges);
        Assert.True(queueChanges >= 1);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SetPreferredGraphOrientation_SameValueAgain_RaisesNothing(bool withAPlanShown)
    {
        var coordinator = CreateCoordinator();
        var plan = Plan("TopDown");
        if (withAPlanShown) coordinator.ShowPlan(plan);
        else coordinator.SetPreferredGraphOrientation(StagingLayoutOrientation.TopDown);
        int propertyChanges = 0;
        int queueChanges = 0;
        coordinator.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(StagingAreaCoordinatorViewModel.PreferredGraphOrientation)) propertyChanges++;
        };
        coordinator.OnMutationQueueStateChanged += () => queueChanges++;

        coordinator.SetPreferredGraphOrientation(StagingLayoutOrientation.TopDown);

        Assert.Equal(0, propertyChanges);
        Assert.Equal(0, queueChanges);
        Assert.Empty(plan.Stored);
    }

    [Theory]
    [InlineData(StagingLayoutOrientation.TopDown, "TopDown")]
    [InlineData(null, null)]
    public void CaptureGraphSnapshot_WritesThePreferenceNameOrNull(StagingLayoutOrientation? preference, string? expected)
    {
        var coordinator = WithPlan();
        coordinator.SetPreferredGraphOrientation(preference);

        var snapshot = coordinator.CaptureGraphSnapshot();

        Assert.Equal(preference, coordinator.PreferredGraphOrientation);
        Assert.NotNull(snapshot);
        Assert.Equal(expected, snapshot.LayoutOrientation);
    }

    [Theory]
    [InlineData("TopDown", StagingLayoutOrientation.TopDown)]
    [InlineData("topdown", StagingLayoutOrientation.TopDown)]
    [InlineData("LEFTTORIGHT", StagingLayoutOrientation.LeftToRight)]
    [InlineData("LeftToRight", StagingLayoutOrientation.LeftToRight)]
    [InlineData(null, null)]
    [InlineData("", null)]
    [InlineData("Sideways", null)]
    [InlineData("7", null)]
    public void SavedDirection_IsParsed_FromASnapshotAndFromAShownPlan(string? saved, StagingLayoutOrientation? expected)
    {
        var restored = CreateCoordinator();
        restored.RestoreGraphSnapshot(SnapshotWith(saved));
        Assert.Equal(expected, restored.PreferredGraphOrientation);

        var shown = CreateCoordinator();
        shown.ShowPlan(Plan(saved));
        Assert.Equal(expected, shown.PreferredGraphOrientation);
    }

    [Fact]
    public void RestoreGraphSnapshot_WithoutOrientationAfterOneWith_DoesNotCarryOver()
    {
        var coordinator = CreateCoordinator();
        coordinator.RestoreGraphSnapshot(SnapshotWith("TopDown"));
        Assert.Equal(StagingLayoutOrientation.TopDown, coordinator.PreferredGraphOrientation);

        coordinator.RestoreGraphSnapshot(SnapshotWith(null));

        Assert.Null(coordinator.PreferredGraphOrientation);
    }

    [Theory]
    [MemberData(nameof(ResettingActions))]
    public void BuildingShowingLoadingOrClearing_ResetsPreference(Action<StagingAreaCoordinatorViewModel> reset)
    {
        var coordinator = WithPlan();
        coordinator.SetPreferredGraphOrientation(StagingLayoutOrientation.TopDown);

        reset(coordinator);

        Assert.Null(coordinator.PreferredGraphOrientation);
    }

    [Fact]
    public void WhileAPlanIsShown_TheGetterFollowsThePlan_AndReturnsToTheTasksOwnValueAfterwards()
    {
        var coordinator = CreateCoordinator();
        coordinator.SetPreferredGraphOrientation(StagingLayoutOrientation.LeftToRight);

        coordinator.ShowPlan(Plan("TopDown"));
        Assert.Equal(StagingLayoutOrientation.TopDown, coordinator.PreferredGraphOrientation);

        coordinator.ShowPlan(Plan()); // a plan with no pick: the view chooses, the task's pick does not leak in
        Assert.Null(coordinator.PreferredGraphOrientation);

        coordinator.ShowPlan(null);
        Assert.Equal(StagingLayoutOrientation.LeftToRight, coordinator.PreferredGraphOrientation);
    }

    [Fact]
    public void SetPreferredGraphOrientation_WithAPlanShown_StoresItOnThePlanAndRaisesOnlyThePropertyChange()
    {
        var coordinator = CreateCoordinator();
        var plan = Plan();
        coordinator.ShowPlan(plan);
        var changed = new List<string?>();
        int queueChanges = 0;
        coordinator.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        coordinator.OnMutationQueueStateChanged += () => queueChanges++;

        coordinator.SetPreferredGraphOrientation(StagingLayoutOrientation.TopDown);

        Assert.Equal("TopDown", plan.GraphLayoutOrientation);
        Assert.Equal(new[] { "TopDown" }, plan.Stored);
        Assert.Equal(StagingLayoutOrientation.TopDown, coordinator.PreferredGraphOrientation);
        Assert.Single(changed, n => n == nameof(StagingAreaCoordinatorViewModel.PreferredGraphOrientation));
        Assert.Equal(0, queueChanges);
    }

    [Fact]
    public void SetPreferredGraphOrientation_WithAPlanShown_LeavesTheTasksOwnValueAlone()
    {
        var coordinator = CreateCoordinator();
        coordinator.SetPreferredGraphOrientation(StagingLayoutOrientation.LeftToRight);
        coordinator.ShowPlan(Plan());

        coordinator.SetPreferredGraphOrientation(StagingLayoutOrientation.TopDown);
        coordinator.SetPreferredGraphOrientation(null);
        coordinator.SetPreferredGraphOrientation(StagingLayoutOrientation.TopDown);
        coordinator.ShowPlan(null);

        Assert.Equal(StagingLayoutOrientation.LeftToRight, coordinator.PreferredGraphOrientation);
    }

    [Fact]
    public void SetPreferredGraphOrientation_WithAPlanShown_CanClearThePlansPick()
    {
        var coordinator = CreateCoordinator();
        var plan = Plan("TopDown");
        coordinator.ShowPlan(plan);

        coordinator.SetPreferredGraphOrientation(null);

        Assert.Null(plan.GraphLayoutOrientation);
        Assert.Null(coordinator.PreferredGraphOrientation);
    }

    [Fact]
    public void CaptureGraphSnapshot_WithAPlanShown_StillWritesTheTasksOwnValue()
    {
        var coordinator = CreateCoordinator();
        coordinator.BuildInitialGraph(PlanOf("m1"));
        coordinator.SetPreferredGraphOrientation(StagingLayoutOrientation.LeftToRight);
        coordinator.ShowPlan(Plan("TopDown"));

        var snapshot = coordinator.CaptureGraphSnapshot();

        Assert.NotNull(snapshot);
        Assert.Equal("LeftToRight", snapshot.LayoutOrientation);
    }

    private sealed class FakePlan : IPlanGraphSource
    {
        public Guid? PlanId { get; } = Guid.NewGuid();
        public IReadOnlyList<IPlanTaskNode> TaskNodes => Array.Empty<IPlanTaskNode>();
        public IReadOnlyList<PlanChallenge> RootChallenges => Array.Empty<PlanChallenge>();

        public string? GraphLayoutOrientation { get; set; }

        /// <summary>Every value the coordinator stored through <see cref="SetGraphLayoutOrientation"/>.</summary>
        public List<string?> Stored { get; } = new();

        public event Action? StructureChanged { add { } remove { } }
        public event PropertyChangedEventHandler? PropertyChanged { add { } remove { } }

        public void OnChallengeChosen(PlanChallenge challenge)
        {
        }

        void IPlanGraphSource.SetGraphLayoutOrientation(string? orientation)
        {
            Stored.Add(orientation);
            GraphLayoutOrientation = orientation;
        }
    }
}
