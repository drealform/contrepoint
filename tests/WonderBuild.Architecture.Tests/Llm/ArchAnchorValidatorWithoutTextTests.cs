using WonderBuild.Architecture;
using WonderBuild.Core.Ipc;
using WonderBuild.Architecture.Llm;

using WonderBuild.Architecture.Anchors;
using WonderBuild.Architecture.Staleness;
namespace WonderBuild.Architecture.Tests.Llm;

/// <summary>
/// The validator stamps the current hash version only when it hashed real file text; an anchor stamped without text
/// stays legacy so a later readable pass re-baselines it instead of flagging a false Drift.
/// </summary>
public sealed class ArchAnchorValidatorWithoutTextTests
{
    private const string FilePath = "src/Core/Worker.cs";

    private const string Text =
        "class Worker\n" +
        "{\n" +
        "    public void Run(int count)\n" +
        "    {\n" +
        "        Loop(count);\n" +
        "    }\n" +
        "}\n";

    private static WorkspaceSymbolMapPayload Map() =>
        new(new[] { new FileSymbolOutline(FilePath, new[] { new OutlineSymbol("Worker", "class", 1, 7, new[] { new OutlineSymbol("Run(int)", "method", 3, 6) }) }) });

    private static ArchAnchor Validate(Func<string, string?> provider)
    {
        var draft = new ArchLevel1Draft(
            new[] { new ArchStepDraft("step:0", "Step", "Does work", "Step", new[] { new ArchAnchorDraft(FilePath, "Worker.Run(int)") }) },
            Array.Empty<ArchStepEdgeDraft>());
        var result = ArchAnchorValidator.ValidateAndBuild("sub:core", draft, Map(), new[] { FilePath }, "abc1234", "main", provider);
        return Assert.Single(Assert.Single(result.Graph.Steps).SafeAnchors);
    }

    [Fact]
    public void WithText_StampsCurrentHashVersion()
    {
        var anchor = Validate(_ => Text);
        Assert.Equal(ArchSymbolUtilities.CurrentHashVersion, anchor.HashVersion);
        Assert.NotNull(anchor.BodyHash);
    }

    [Fact]
    public async Task WithoutText_StaysLegacy_AndLaterReadablePassRebaselinesInsteadOfDrifting()
    {
        var anchor = Validate(_ => null);
        Assert.Equal(0, anchor.HashVersion);

        var step = new ArchStepNode("step:0", "sub:core", "Step", "Does work", ArchStepKind.Step, new[] { anchor });
        var arch = new WorkspaceArchitectureRecord(
            "ws-1", null,
            new[]
            {
                new ArchSubsystemNode("sub:core", "Core", "Core", new[] { "src/Core/**" }, "src/Core",
                    Level1Graph: new ArchLevel1Graph("sub:core", new[] { step }, Array.Empty<ArchStepEdge>(), MappedFiles: new[] { FilePath }))
            },
            Array.Empty<ArchSubsystemEdge>());

        var report = await new ArchStalenessEvaluator().EvaluateAsync(
            true, arch, Map(), includeLiveExactIpc: false, fileTextProvider: _ => Text);

        var result = Assert.Single(report.SubsystemResults["sub:core"].StepResults["step:0"].Anchors);
        Assert.Equal(ArchNodeStaleness.Clean, result.Staleness);
        Assert.Equal(ArchSymbolUtilities.CurrentHashVersion, Assert.IsType<ArchAnchor>(result.RebaselinedAnchor).HashVersion);
    }
}
