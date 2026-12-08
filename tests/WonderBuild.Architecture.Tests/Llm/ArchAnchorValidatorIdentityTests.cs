using WonderBuild.Architecture;
using WonderBuild.Core.Ipc;
using WonderBuild.Architecture.Llm;

using WonderBuild.Architecture.Anchors;
using WonderBuild.Architecture.Staleness;
namespace WonderBuild.Architecture.Tests.Llm;

/// <summary>The validator stamps anchors with the same identity and hash rules the staleness evaluator checks.</summary>
public sealed class ArchAnchorValidatorIdentityTests
{
    private const string FilePath = "src/Core/Worker.cs";

    private const string Text =
        "class Worker\n" +
        "{\n" +
        "    public void Run(string name)\n" +
        "    {\n" +
        "        Log(name);\n" +
        "    }\n" +
        "    public void Run(int count)\n" +
        "    {\n" +
        "        Loop(count);\n" +
        "    }\n" +
        "}\n";

    private static readonly OutlineSymbol RunString = new("Run(string)", "method", 3, 6, Signature: "void Worker.Run(string name)");
    private static readonly OutlineSymbol RunInt = new("Run(int)", "method", 7, 10, Signature: "void Worker.Run(int count)");

    private static WorkspaceSymbolMapPayload Map() =>
        new(new[] { new FileSymbolOutline(FilePath, new[] { new OutlineSymbol("Worker", "class", 1, 11, new[] { RunString, RunInt }) }) });

    private static IReadOnlyList<ArchAnchor> Validate(params string[] symbolPaths)
    {
        var draft = new ArchLevel1Draft(
            symbolPaths.Select((p, i) => new ArchStepDraft($"step:{i}", $"Step {i}", "Does work", "Step", new[] { new ArchAnchorDraft(FilePath, p) })).ToList(),
            Array.Empty<ArchStepEdgeDraft>());
        var result = ArchAnchorValidator.ValidateAndBuild("sub:core", draft, Map(), new[] { FilePath }, "abc1234", "main", _ => Text);
        Assert.Empty(result.RejectedAnchors);
        return result.Graph.Steps.Select(s => Assert.Single(s.SafeAnchors)).ToList();
    }

    [Fact]
    public void ExactPath_StampsTheExactOverload_AndBarePath_StampsTheGroup()
    {
        var anchors = Validate("Worker.Run(int)", "Worker.Run");
        var exact = anchors[0];
        var group = anchors[1];

        Assert.All(anchors, a => Assert.Equal(ArchSymbolUtilities.CurrentHashVersion, a.HashVersion));

        Assert.Equal((7, 10), (exact.LastKnownStartLine, exact.LastKnownEndLine));
        Assert.Equal(ArchSymbolUtilities.ComputeSymbolBodyHash(Text, 7, 10), exact.BodyHash);

        Assert.Equal((3, 10), (group.LastKnownStartLine, group.LastKnownEndLine));
        Assert.Equal(ArchSymbolUtilities.ComputeAnchorBodyHash(Text, new[] { RunString, RunInt }), group.BodyHash);
        Assert.NotEqual(exact.SignatureHash, group.SignatureHash);
    }

    [Fact]
    public async Task ValidatedAnchors_EvaluateClean_WhenTheHostSignatureChangesButTheTextDoesNot()
    {
        var anchors = Validate("Worker.Run(int)", "Worker.Run");
        var steps = anchors.Select((a, i) => new ArchStepNode($"step:{i}", "sub:core", $"Step {i}", "Does work", ArchStepKind.Step, new[] { a })).ToList();
        var arch = new WorkspaceArchitectureRecord(
            "ws-1", null,
            new[]
            {
                new ArchSubsystemNode("sub:core", "Core", "Core", new[] { "src/Core/**" }, "src/Core",
                    Level1Graph: new ArchLevel1Graph("sub:core", steps, Array.Empty<ArchStepEdge>(), MappedFiles: new[] { FilePath }))
            },
            Array.Empty<ArchSubsystemEdge>());

        // Same text, but the outline now comes from a host that sends no detail and spells names differently.
        var otherHostMap = new WorkspaceSymbolMapPayload(new[]
        {
            new FileSymbolOutline(FilePath, new[]
            {
                new OutlineSymbol("Worker", "class", 1, 11, new[]
                {
                    new OutlineSymbol("Run(string) : void", "method", 3, 6, Signature: ""),
                    new OutlineSymbol("Run(int) : void", "method", 7, 10, Signature: "")
                })
            })
        });

        var report = await new ArchStalenessEvaluator().EvaluateAsync(
            true, arch, otherHostMap, includeLiveExactIpc: false, fileTextProvider: _ => Text);

        var results = report.SubsystemResults["sub:core"].StepResults;
        Assert.Equal(ArchNodeStaleness.Clean, results["step:0"].Staleness);
        Assert.Equal(ArchNodeStaleness.Clean, results["step:1"].Staleness);
    }

    [Fact]
    public async Task WithoutText_StampsLegacyHashVersion_AndLaterReadablePassRebaselinesInsteadOfDrifting()
    {
        var draft = new ArchLevel1Draft(
            new[] { new ArchStepDraft("step:0", "Step", "Does work", "Step", new[] { new ArchAnchorDraft(FilePath, "Worker.Run(int)") }) },
            Array.Empty<ArchStepEdgeDraft>());

        var withText = Assert.Single(Assert.Single(
            ArchAnchorValidator.ValidateAndBuild("sub:core", draft, Map(), new[] { FilePath }, "abc1234", "main", _ => Text).Graph.Steps).SafeAnchors);
        Assert.Equal(ArchSymbolUtilities.CurrentHashVersion, withText.HashVersion);
        Assert.NotNull(withText.BodyHash);

        var withoutText = Assert.Single(Assert.Single(
            ArchAnchorValidator.ValidateAndBuild("sub:core", draft, Map(), new[] { FilePath }, "abc1234", "main", _ => null).Graph.Steps).SafeAnchors);
        Assert.Equal(0, withoutText.HashVersion);

        var step = new ArchStepNode("step:0", "sub:core", "Step", "Does work", ArchStepKind.Step, new[] { withoutText });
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
