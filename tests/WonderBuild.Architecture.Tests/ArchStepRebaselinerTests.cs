using WonderBuild.Architecture;
using WonderBuild.Architecture.Anchors;
using WonderBuild.Architecture.Staleness;
using WonderBuild.Core.Ipc;

namespace WonderBuild.Architecture.Tests;

/// <summary>"Still correct" (0 tok): an Edited step's code becomes its baseline again; nothing else of it changes.</summary>
public sealed class ArchStepRebaselinerTests
{
    private const string FilePath = "src/Core/Worker.cs";

    private const string MappedText =
        "class Worker\n" +
        "{\n" +
        "    public void Run(int count)\n" +
        "    {\n" +
        "        Loop(count);\n" +
        "    }\n" +
        "}\n";

    private const string EditedText =
        "class Worker\n" +
        "{\n" +
        "    public void Run(int count)\n" +
        "    {\n" +
        "        Loop(count * 2);\n" +
        "    }\n" +
        "}\n";

    private static readonly FileSymbolOutline Outline =
        new(FilePath, new[] { new OutlineSymbol("Worker", "class", 1, 7, new[] { new OutlineSymbol("Run(int)", "method", 3, 6) }) });

    private static WorkspaceArchitectureRecord Arch(ArchAnchor anchor)
    {
        var step = new ArchStepNode("step:run", "sub:core", "Run the loop", "Loops count times", ArchStepKind.Step, new[] { anchor },
            InvariantNote: "Never negative");
        var level1 = new ArchLevel1Graph("sub:core", new[] { step }, Array.Empty<ArchStepEdge>(), MappedFiles: new[] { FilePath });
        return new WorkspaceArchitectureRecord(
            "ws-1", null,
            new[] { new ArchSubsystemNode("sub:core", "Core", "Core", new[] { "src/Core/**" }, "src/Core", Level1Graph: level1) },
            Array.Empty<ArchSubsystemEdge>());
    }

    private static async Task<ArchNodeStaleness> StalenessAsync(WorkspaceArchitectureRecord arch, string text)
    {
        var report = await new ArchStalenessEvaluator().EvaluateAsync(
            true, arch, new WorkspaceSymbolMapPayload(new[] { Outline }), includeLiveExactIpc: false, fileTextProvider: _ => text);
        return report.SubsystemResults["sub:core"].StepResults["step:run"].Staleness;
    }

    [Fact]
    public async Task An_edited_step_marked_still_correct_is_clean_and_keeps_its_description()
    {
        var matched = ArchSymbolUtilities.ResolveAnchorSymbols(Outline, "Worker.Run(int)");
        var anchor = ArchAnchorFactory.Create(FilePath, Outline, "Worker.Run(int)", matched, MappedText, "sha-mapped");
        var arch = Arch(anchor);
        Assert.Equal(ArchNodeStaleness.Edited, await StalenessAsync(arch, EditedText));

        var (marked, steps) = ArchStepRebaseliner.Rebaseline(
            arch, "sub:core", new[] { "step:run" }, new WorkspaceSymbolMapPayload(new[] { Outline }), "sha-now", _ => EditedText);

        Assert.Equal(1, steps);
        Assert.Equal(ArchNodeStaleness.Clean, await StalenessAsync(marked, EditedText));
        var step = marked.Subsystems[0].Level1Graph!.Steps[0];
        Assert.Equal(("Run the loop", "Loops count times", "Never negative"), (step.Title, step.BehaviorSummary, step.InvariantNote));
        Assert.Equal("sha-now", step.SafeAnchors[0].SyncedCommitSha);

        // Code that cannot be read is left as it is (never stamped from names alone).
        var (unread, none) = ArchStepRebaseliner.Rebaseline(
            arch, "sub:core", new[] { "step:run" }, new WorkspaceSymbolMapPayload(new[] { Outline }), "sha-now", _ => null);
        Assert.Equal(0, none);
        Assert.Same(arch, unread);
    }

    private const string TwoOverloadsText =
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

    private static readonly FileSymbolOutline TwoOverloadsOutline = new(FilePath, new[]
    {
        new OutlineSymbol("Worker", "class", 1, 11, new[]
        {
            new OutlineSymbol("Run(string)", "method", 3, 6),
            new OutlineSymbol("Run(int)", "method", 7, 10)
        })
    });

    private static Task<ArchEvaluationReport> EvaluateTwoOverloadsAsync(WorkspaceArchitectureRecord arch, string? text) =>
        new ArchStalenessEvaluator().EvaluateAsync(
            true, arch, new WorkspaceSymbolMapPayload(new[] { TwoOverloadsOutline }),
            includeLiveExactIpc: false, fileTextProvider: _ => text);

    private static ArchAnchorStalenessResult SingleStepAnchor(ArchEvaluationReport report) =>
        Assert.Single(report.SubsystemResults["sub:core"].StepResults["step:run"].Anchors);

    [Fact]
    public async Task CurrentAnchor_WithoutFileText_IsNotDrifted_ButARealSignatureChangeWithTextIs()
    {
        var symbols = ArchSymbolUtilities.ResolveAnchorSymbols(TwoOverloadsOutline, "Worker.Run(int)");
        var anchor = new ArchAnchor(FilePath, "Worker.Run(int)", "method",
            ArchSymbolUtilities.ComputeAnchorSignatureHash(TwoOverloadsOutline, symbols, TwoOverloadsText), 7, 10,
            BodyHash: ArchSymbolUtilities.ComputeAnchorBodyHash(TwoOverloadsText, symbols),
            HashVersion: ArchSymbolUtilities.CurrentHashVersion);
        var record = Arch(anchor);

        var blind = SingleStepAnchor(await EvaluateTwoOverloadsAsync(record, text: null));
        Assert.Equal(ArchNodeStaleness.Clean, blind.Staleness);
        Assert.Contains("signature not checked", blind.Reason);
        Assert.Null(blind.RebaselinedAnchor);

        var changed = SingleStepAnchor(await EvaluateTwoOverloadsAsync(record, TwoOverloadsText.Replace("Run(int count)", "Run(long count)")));
        Assert.Equal(ArchNodeStaleness.Drifted, changed.Staleness);
    }

    [Theory]
    [InlineData("Worker.Run", 3, 6)]
    [InlineData("Worker.Run(int)", 7, 10)]
    public async Task LegacyAnchor_WithoutFileText_IsNotRebaselined_AndLaterReadablePassIsNotDrifted(string symbolPath, int start, int end)
    {
        var legacy = new ArchAnchor(FilePath, symbolPath, "method", "OLD-SIGNATURE-HASH", start, end,
            BodyHash: ArchSymbolUtilities.ComputeSymbolBodyHash(TwoOverloadsText, start, end));
        var record = Arch(legacy);

        var blind = await EvaluateTwoOverloadsAsync(record, text: null);
        Assert.Null(SingleStepAnchor(blind).RebaselinedAnchor);
        Assert.Same(record, ArchAnchorRebaseline.Apply(record, blind));

        var stored = ArchAnchorRebaseline.Apply(record, blind);
        var readable = await EvaluateTwoOverloadsAsync(stored, TwoOverloadsText);
        var result = SingleStepAnchor(readable);
        Assert.Equal(ArchNodeStaleness.Clean, result.Staleness);

        var rebaselined = Assert.IsType<ArchAnchor>(result.RebaselinedAnchor);
        Assert.Equal(ArchSymbolUtilities.CurrentHashVersion, rebaselined.HashVersion);
        Assert.False(string.IsNullOrEmpty(rebaselined.BodyHash));
    }
}
