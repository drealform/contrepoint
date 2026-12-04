using WonderBuild.Core.Models;
using WonderBuild.Core.Orchestration.Pipelines.Phases.Synthesis;
using WonderBuild.Core.Orchestration.Schemas;
using Xunit;

namespace WonderBuild.Core.Orchestration.Tests.Pipelines;

public sealed class AnchorOverreachTests
{
    private const string File = "src/Core/BrainLaunchOptions.cs";

    private const string ParseBody =
        "string? automationPipe = Resolve(args, AutomationPipeArg, AutomationPipeEnv, getEnv);\n" +
        "        ValidatePipeName(automationPipe, AutomationPipeArg);";

    private static readonly string ClassWideAnchor =
        "public string HandsPipeName { get; }\n\n    private BrainLaunchOptions(string? pipe)\n    {\n    }\n\n" +
        "    public static BrainLaunchOptions Parse(string[] args)\n    {\n        " + ParseBody + "\n    }";

    [Fact]
    public void ReplaceWhoseAnchorContainsSiblingAnchor_IsReported()
    {
        var overreach = SynthesizedCodeGuard.FindAnchorOverreach(new (string, string, MutationAction, string?)[]
        {
            ("c3", File, MutationAction.ReplaceBlock, ClassWideAnchor),
            ("c4", File, MutationAction.ReplaceBlock, ParseBody)
        });

        Assert.Equal("c4", Assert.Single(overreach).Value);
        Assert.True(overreach.ContainsKey("c3"));
    }

    [Theory]
    [InlineData(MutationAction.InsertBefore, File)]
    [InlineData(MutationAction.ReplaceBlock, "src/Core/Other.cs")]
    public void InsertBeforeOrOtherFile_IsNotAnOverreach(MutationAction wideAction, string siblingFile)
    {
        var overreach = SynthesizedCodeGuard.FindAnchorOverreach(new (string, string, MutationAction, string?)[]
        {
            ("c3", File, wideAction, ClassWideAnchor),
            ("c4", siblingFile, MutationAction.ReplaceBlock, ParseBody)
        });

        Assert.Empty(overreach);
    }

    [Fact]
    public void ShortCommonSiblingLines_DoNotCountAsOverlap()
    {
        var overreach = SynthesizedCodeGuard.FindAnchorOverreach(new (string, string, MutationAction, string?)[]
        {
            ("c3", File, MutationAction.ReplaceBlock, ClassWideAnchor),
            ("c4", File, MutationAction.ReplaceBlock, "{\n        return x;")
        });

        Assert.Empty(overreach);
    }
}
