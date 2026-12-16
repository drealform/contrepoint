using WonderBuild.Core.Orchestration.Pipelines;
using Xunit;

namespace WonderBuild.Core.Orchestration.Tests.Pipelines;

public sealed class PipelinePhasesTests
{
    [Theory]
    [InlineData("Phase 0: Workspace Discovery", PipelinePhases.DiscoveryName)]
    [InlineData("Phase 1: Architectural Planning", PipelinePhases.DesignName)]
    [InlineData("Phase 1: Terminal Planning Pass", PipelinePhases.DesignPass2Name)]
    [InlineData("Phase 2: Batch Synthesis (3 targets)", PipelinePhases.SynthesisName)]
    [InlineData("Phase 2: Synthesis (T2)", "Phase 2: Coding (T2)")]
    [InlineData(PipelinePhases.DesignName, PipelinePhases.DesignName)]
    [InlineData("Plan: Task Breakdown", "Plan: Task Breakdown")]
    public void DisplayName_RenamesPhaseNamesSavedBeforeTheRename(string saved, string expected)
    {
        Assert.Equal(expected, PipelinePhases.DisplayName(saved));
    }
}
