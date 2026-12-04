using WonderBuild.Core.Orchestration.Pipelines;
using WonderBuild.Core.Orchestration.Schemas;
using Xunit;

namespace WonderBuild.Core.Orchestration.Tests.Pipelines;

public sealed class PipelinePhasesTests
{
    [Theory]
    [InlineData(nameof(FileRequisitionSchema), PipelinePhases.Discovery)]
    [InlineData(nameof(TaskOutlineSchema), PipelinePhases.Planning)]
    [InlineData(nameof(MutationCodeResult), PipelinePhases.Synthesis)]
    [InlineData(nameof(BatchMutationCodeResultSchema), PipelinePhases.Synthesis)]
    [InlineData("Consultation", null)]
    public void ForSchema_MapsEachStructuredOutputToItsPhase(string? schemaName, string? expectedPhase)
    {
        Assert.Equal(expectedPhase, PipelinePhases.ForSchema(schemaName));
    }

    [Theory]
    [InlineData("Phase 0: Workspace Discovery", PipelinePhases.DiscoveryName)]
    [InlineData("Phase 1: Architectural Planning", PipelinePhases.PlanningName)]
    [InlineData("Phase 1: Terminal Planning Pass", PipelinePhases.PlanningPass2Name)]
    [InlineData("Phase 2: Batch Synthesis (3 targets)", PipelinePhases.SynthesisName)]
    [InlineData("Phase 2: Synthesis (T2)", "Phase 2: Coding (T2)")]
    [InlineData(PipelinePhases.PlanningName, PipelinePhases.PlanningName)]
    [InlineData("Plan: Task Breakdown", "Plan: Task Breakdown")]
    public void DisplayName_RenamesPhaseNamesSavedBeforeTheRename(string saved, string expected)
    {
        Assert.Equal(expected, PipelinePhases.DisplayName(saved));
    }
}
