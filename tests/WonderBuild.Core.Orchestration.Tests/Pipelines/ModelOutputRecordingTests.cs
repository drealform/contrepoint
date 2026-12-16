using WonderBuild.Core.History;

namespace WonderBuild.Core.Orchestration.Tests.Pipelines;

public sealed class ModelOutputRecordingTests
{
    private static TargetChangeItem Change(string id, string path, string symbol, MutationAction action) =>
        new(id, path, "d", symbol, action, "anchor");

    [Fact]
    public void ADroppedGeneratedChange_AndAFileNamedReplace_AreMeaningChanges_InTheirScope()
    {
        var generated = Change("g1", "src/types.generated.ts", "Types", MutationAction.ReplaceSymbol);
        var outline = new TaskOutlineSchema(
            targetChanges: new[] { Change("d1", "src/Worker.cs", "Worker.cs", MutationAction.ReplaceSymbol) },
            alternatives: new[] { new AlternativeOption("alt", "t", "d", true, new[] { generated, Change("k1", "src/Keep.cs", "Run", MutationAction.ReplaceBlock) }) });

        var adjustments = ModelOutputRecording.PlanAdjustments(outline, new[] { generated });

        Assert.All(adjustments, a => Assert.Equal(ToolAdjustmentKind.Meaning, a.Kind));
        Assert.Contains(adjustments, a => a.TargetId == "d1" && a.ScopeId == ScopedMutationId.DirectScope && a.Reason.Contains("ReplaceFile"));
        Assert.Contains(adjustments, a => a.TargetId == "g1" && a.ScopeId == "alt" && a.Reason.Contains("generated"));
        Assert.DoesNotContain(adjustments, a => a.TargetId == "k1");
    }

    [Fact]
    public void JsonRepairAndHealedQuotes_AreFormatOnly_AndUnchangedTextRecordsNothing()
    {
        Assert.Equal(ToolAdjustmentKind.Format, ModelOutputRecording.JsonRepair("s", "```json\n{\"a\":1,}\n```")!.Kind);
        Assert.Null(ModelOutputRecording.JsonRepair("s", "{\"a\":1}"));
        Assert.Equal(ToolAdjustmentKind.Format, ModelOutputRecording.QuotesHealed("s", "<A x=\"\"1\"\"/>", "<A x=\"1\"/>", "t")!.Kind);
        Assert.Null(ModelOutputRecording.QuotesHealed("s", "  same ", "same", "t"));
        Assert.Null(ModelOutputRecording.QuotesHealed("s", "\n    void M() =>\n        X();\n", "    void M() =>\n        X();", "t"));
    }

    [Fact]
    public void AnAdjustmentWithoutScope_ConcernsOnlyTheActivePlansNode()
    {
        var change = ModelOutputRecording.Regenerated("m1", "broken accessor");

        Assert.True(change.Concerns(ScopedMutationId.Direct("m1"), isActive: true));
        Assert.False(change.Concerns(ScopedMutationId.ForAlternative("alt", "m1"), isActive: false));
        Assert.False(change.Concerns(ScopedMutationId.Direct("m2"), isActive: true));
    }

    [Fact]
    public void LongRawOutput_IsCutWithANote()
    {
        var entry = ModelOutputEvent.Raw("p", new string('x', TaskModelOutput.MaxContentChars + 10)).Output!;

        Assert.EndsWith("10 more characters not kept]", entry.Content);
    }
}
