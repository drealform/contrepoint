using System;
using System.Linq;
using Microsoft.Extensions.DependencyInjection;
using WonderBuild.Core.History;
using WonderBuild.Core.Models;
using WonderBuild.Presentation;
using WonderBuild.Presentation.Staging.Services;
using WonderBuild.Presentation.Staging.ViewModels.Components;
using WonderBuild.Presentation.Staging.ViewModels.Graph;
using Xunit;

namespace WonderBuild.Presentation.Tests;

public sealed class ModelOutputMarkerTests
{
    private static StagingAreaCoordinatorViewModel CreateCoordinator() =>
        PresentationHost.Create().GetRequiredService<StagingAreaCoordinatorViewModel>();

    private static MutationVertex Vertex(StagingAreaCoordinatorViewModel coordinator, string id) =>
        coordinator.StagingGraph!.Vertices.OfType<MutationVertex>().Single(v => v.Id == id);

    private static StagingAreaCoordinatorViewModel WithPlan()
    {
        var coordinator = CreateCoordinator();
        coordinator.BuildInitialGraph(new PlanBuilder()
            .WithDirectTargets(PlanBuilder.Target("m1", "src/A.cs", "Run"), PlanBuilder.Target("m2", "src/A.cs", "Stop"))
            .Build());
        return coordinator;
    }

    [Fact]
    public void AMeaningChange_MarksOnlyItsNode_WithTheReason()
    {
        var coordinator = WithPlan();

        coordinator.RecordModelOutput(ModelOutputEvent.Change(new ToolAdjustment("Phase 2 code", ToolAdjustmentKind.Meaning, "regenerated", "m1")));

        Assert.True(Vertex(coordinator, "m1").HasAdjustment);
        Assert.Contains("regenerated", Vertex(coordinator, "m1").AdjustmentNote);
        Assert.False(Vertex(coordinator, "m2").HasAdjustment);
    }

    [Fact]
    public void AFormatChange_IsKeptButNotMarked()
    {
        var coordinator = WithPlan();

        coordinator.RecordModelOutput(ModelOutputEvent.Change(new ToolAdjustment("Phase 2 code", ToolAdjustmentKind.Format, "JSON repaired", "m1")));

        Assert.False(Vertex(coordinator, "m1").HasAdjustment);
        Assert.Single(coordinator.CurrentModelOutput.Adjustments);
    }

    [Fact]
    public void ChangesRecordedBeforeTheGraphIsBuilt_AreMarkedOnceItIs()
    {
        var coordinator = CreateCoordinator();
        coordinator.RecordModelOutput(ModelOutputEvent.Change(new ToolAdjustment("Phase 1 plan", ToolAdjustmentKind.Meaning, "turned into ReplaceFile", "m1", ScopedMutationId.DirectScope)));

        coordinator.BuildInitialGraph(new PlanBuilder().WithDirectTargets(PlanBuilder.Target("m1", "src/A.cs", "Run")).Build());

        Assert.True(Vertex(coordinator, "m1").HasAdjustment);
    }

    [Fact]
    public void RawOutputAndChanges_TravelWithTheSnapshot_AndClearStartsEmpty()
    {
        var coordinator = WithPlan();
        coordinator.RecordModelOutput(ModelOutputEvent.Raw("Phase 2 code", "{\"code\":\"x\"}", "thought", new[] { "m1" }));
        coordinator.RecordModelOutput(ModelOutputEvent.Change(new ToolAdjustment("Phase 2 code", ToolAdjustmentKind.Meaning, "regenerated", "m1")));

        var snapshot = coordinator.CaptureGraphSnapshot("plan");
        Assert.NotNull(snapshot?.ModelOutput);
        var restoredJson = TaskSnapshotSerializer.Deserialize(TaskSnapshotSerializer.Serialize(snapshot!));

        coordinator.Clear();
        Assert.True(coordinator.CurrentModelOutput.IsEmpty);

        coordinator.RestoreGraphSnapshot(restoredJson!);
        Assert.Equal("thought", Assert.Single(coordinator.CurrentModelOutput.Outputs).Thinking);
        Assert.True(Vertex(coordinator, "m1").HasAdjustment);
    }

    [Fact]
    public void TheRawReport_ListsTheChangesThenTheNodesOutputThenThePlan()
    {
        var output = new TaskModelOutput(
            new[]
            {
                new ModelOutputEntry("Phase 1 plan", "PLAN-JSON"),
                new ModelOutputEntry("Phase 2 code", "CODE-M1", "why", new[] { "m1" }),
                new ModelOutputEntry("Phase 2 code", "CODE-M2", null, new[] { "m2" })
            },
            new[] { new ToolAdjustment("Phase 2 code", ToolAdjustmentKind.Meaning, "regenerated", "m1") });

        string report = RawOutputReport.Build(output, ScopedMutationId.Direct("m1"), isActive: true);

        Assert.True(report.IndexOf("regenerated", StringComparison.Ordinal) < report.IndexOf("CODE-M1", StringComparison.Ordinal));
        Assert.True(report.IndexOf("CODE-M1", StringComparison.Ordinal) < report.IndexOf("PLAN-JSON", StringComparison.Ordinal));
        Assert.Contains("why", report);
        Assert.DoesNotContain("CODE-M2", report);
    }
}
