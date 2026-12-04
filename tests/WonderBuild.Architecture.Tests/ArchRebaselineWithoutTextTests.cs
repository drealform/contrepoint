using WonderBuild.Architecture;
using WonderBuild.Architecture.Anchors;
using WonderBuild.Architecture.Staleness;
using WonderBuild.Core.Ipc;

namespace WonderBuild.Architecture.Tests;

/// <summary>
/// A legacy anchor is re-baselined only from file text: a pass that cannot read the file must not stamp the current
/// hash version over a name-only signature hash (or drop a body hash), or the next readable pass flags a false Drift.
/// </summary>
public sealed class ArchRebaselineWithoutTextTests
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

    private static readonly FileSymbolOutline Outline = new(FilePath, new[]
    {
        new OutlineSymbol("Worker", "class", 1, 11, new[]
        {
            new OutlineSymbol("Run(string)", "method", 3, 6),
            new OutlineSymbol("Run(int)", "method", 7, 10)
        })
    });

    private static WorkspaceArchitectureRecord Arch(ArchAnchor anchor)
    {
        var step = new ArchStepNode("step:0", "sub:core", "Step", "Does work", ArchStepKind.Step, new[] { anchor });
        var level1 = new ArchLevel1Graph("sub:core", new[] { step }, Array.Empty<ArchStepEdge>(), MappedFiles: new[] { FilePath });
        return new WorkspaceArchitectureRecord(
            "ws-1", null,
            new[] { new ArchSubsystemNode("sub:core", "Core", "Core", new[] { "src/Core/**" }, "src/Core", Level1Graph: level1) },
            Array.Empty<ArchSubsystemEdge>());
    }

    private static Task<ArchEvaluationReport> EvaluateAsync(WorkspaceArchitectureRecord arch, string? text) =>
        new ArchStalenessEvaluator().EvaluateAsync(
            true, arch, new WorkspaceSymbolMapPayload(new[] { Outline }),
            includeLiveExactIpc: false, fileTextProvider: _ => text);

    private static ArchAnchorStalenessResult Single(ArchEvaluationReport report) =>
        Assert.Single(report.SubsystemResults["sub:core"].StepResults["step:0"].Anchors);

    [Fact]
    public async Task CurrentAnchor_WithoutFileText_IsNotDrifted_ButARealSignatureChangeWithTextIs()
    {
        var symbols = ArchSymbolUtilities.ResolveAnchorSymbols(Outline, "Worker.Run(int)");
        var anchor = new ArchAnchor(FilePath, "Worker.Run(int)", "method",
            ArchSymbolUtilities.ComputeAnchorSignatureHash(Outline, symbols, Text), 7, 10,
            BodyHash: ArchSymbolUtilities.ComputeAnchorBodyHash(Text, symbols),
            HashVersion: ArchSymbolUtilities.CurrentHashVersion);
        var record = Arch(anchor);

        var blind = Single(await EvaluateAsync(record, text: null));
        Assert.Equal(ArchNodeStaleness.Clean, blind.Staleness);
        Assert.Contains("signature not checked", blind.Reason);
        Assert.Null(blind.RebaselinedAnchor);

        var changed = Single(await EvaluateAsync(record, Text.Replace("Run(int count)", "Run(long count)")));
        Assert.Equal(ArchNodeStaleness.Drifted, changed.Staleness);
    }

    [Theory]
    [InlineData("Worker.Run", 3, 6)]        // overload group: its body hash is recomputed on re-baseline
    [InlineData("Worker.Run(int)", 7, 10)]  // single symbol
    public async Task LegacyAnchor_WithoutFileText_IsNotRebaselined_AndLaterReadablePassIsNotDrifted(string symbolPath, int start, int end)
    {
        var legacy = new ArchAnchor(FilePath, symbolPath, "method", "OLD-SIGNATURE-HASH", start, end,
            BodyHash: ArchSymbolUtilities.ComputeSymbolBodyHash(Text, start, end));
        var record = Arch(legacy);

        // File text unavailable (unreadable file, or no root and no provider).
        var blind = await EvaluateAsync(record, text: null);
        Assert.Null(Single(blind).RebaselinedAnchor);
        Assert.Same(record, ArchAnchorRebaseline.Apply(record, blind));

        // Persist whatever the blind pass offered, then evaluate with the real text: never a false Drift.
        var stored = ArchAnchorRebaseline.Apply(record, blind);
        var readable = await EvaluateAsync(stored, Text);
        var result = Single(readable);
        Assert.NotEqual(ArchNodeStaleness.Drifted, result.Staleness);
        Assert.Equal(ArchNodeStaleness.Clean, result.Staleness);

        // The readable pass re-baselines it, keeping a body hash.
        var rebaselined = Assert.IsType<ArchAnchor>(result.RebaselinedAnchor);
        Assert.Equal(ArchSymbolUtilities.CurrentHashVersion, rebaselined.HashVersion);
        Assert.False(string.IsNullOrEmpty(rebaselined.BodyHash));
    }
}
