using WonderBuild.Core.Llm;
using WonderBuild.Core.Orchestration.Pipelines.Phases;
using WonderBuild.Core.Orchestration.Schemas;

namespace WonderBuild.Core.Orchestration.Tests.Pipelines;

public sealed class DiscoveryRequisitionScoreTests
{
    private static bool Parse(string content, out FileRequisitionSchema? parsed) =>
        JsonExtraction.TryDeserializeBalancedJson(content, OrchestrationJsonContext.Default.FileRequisitionSchema,
            WorkspaceDiscoveryPhase.ScoreRequisition, out parsed, out _);

    [Fact]
    public void AnExplicitEmptyFileList_IsAValidRequisition()
    {
        Assert.True(Parse("{\"intent\":\"only new files\",\"required_files\":[]}", out var parsed));
        Assert.Empty(parsed!.RequiredFiles);
    }

    [Fact]
    public void AFragmentWithoutAFileList_IsStillRejected()
    {
        Assert.False(Parse("The plan is {\"intent\":\"x\"} and nothing else.", out _));
    }
}
