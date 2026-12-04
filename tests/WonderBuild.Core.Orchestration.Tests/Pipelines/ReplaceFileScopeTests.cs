using WonderBuild.Tests.Shared;
using WonderBuild.Core.Prompts;
namespace WonderBuild.Core.Tests.Pipelines;

public sealed class ReplaceFileScopeTests
{
    private const string FilePath = "src/App/Coordinator.cs";

    private static TargetChangeItem Make(
        MutationAction action = MutationAction.ReplaceSymbol,
        string symbol = "Coordinator",
        string anchor = "public sealed class Coordinator",
        string id = "t1") => new(
        Id: id,
        FilePath: FilePath,
        Description: "d",
        TargetSymbol: symbol,
        Action: action,
        SearchAnchor: anchor);

    [Fact]
    public void MutationAction_SerializesByNameSoOrdinalsAreNotPersisted()
    {
        string json = System.Text.Json.JsonSerializer.Serialize(MutationAction.ReplaceFile);

        Assert.Equal("\"ReplaceFile\"", json);
    }

    [Theory]
    [InlineData(MutationAction.ReplaceSymbol, "Coordinator.cs", MutationAction.ReplaceFile)]
    [InlineData(MutationAction.ReplaceSymbol, "coordinator.CS", MutationAction.ReplaceFile)]
    [InlineData(MutationAction.ReplaceSymbol, "Coordinator", MutationAction.ReplaceSymbol)]
    [InlineData(MutationAction.ReplaceBlock, "Coordinator.cs", MutationAction.ReplaceBlock)]
    [InlineData(MutationAction.DeleteSymbol, "Coordinator.cs", MutationAction.DeleteSymbol)]
    public void CanonicalizeAction_WholeSymbolNamingTheFile_BecomesReplaceFile(
        MutationAction action, string symbol, MutationAction expected)
    {
        var result = TaskOutlineNormalizer.CanonicalizeAction(Make(action: action, symbol: symbol, anchor: "using System;"));

        Assert.Equal(expected, result.Action);
        Assert.Equal(symbol, result.TargetSymbol);
        Assert.Equal(expected == MutationAction.ReplaceFile ? string.Empty : "using System;", result.SearchAnchor);
    }

    [Fact]
    public void NormalizeTarget_WholeSymbolNamingTheFile_BecomesReplaceFile()
    {
        // Not covered by the CanonicalizeAction Theory: this is the NormalizeTarget path that rewrites the target itself.
        var domain = new MutationTarget("t1", FilePath, "d", "Coordinator.cs", MutationAction.ReplaceSymbol, "public sealed class Coordinator");

        var normalized = TaskOutlineNormalizer.NormalizeTarget(domain);

        Assert.Equal(MutationAction.ReplaceFile, normalized.Action);
        Assert.Equal(string.Empty, normalized.SearchAnchor);
        Assert.Equal("Coordinator.cs", normalized.TargetSymbol);
    }

    [Fact]
    public void NormalizeTarget_ExplicitReplaceFile_UsesFileNameAsSymbol()
    {
        var domain = new MutationTarget("t1", FilePath, "d", "x", MutationAction.ReplaceFile, string.Empty);

        var normalized = TaskOutlineNormalizer.NormalizeTarget(domain);

        Assert.Equal(MutationAction.ReplaceFile, normalized.Action);
        Assert.Equal("Coordinator.cs", normalized.TargetSymbol);
    }

    [Fact]
    public void ResolveAllTargets_CanonicalizesWholeSymbolNamingTheFile()
    {
        var outline = new TaskOutlineSchema(
            ChallengeLevel: ChallengeLevel.Moderate,
            ArchitecturalNotes: "n",
            Challenges: null,
            Alternatives: null,
            TargetChanges: new List<TargetChangeItem> { Make(symbol: "Coordinator.cs", anchor: string.Empty) },
            MissingFiles: null);

        var target = Assert.Single(TaskPlanningPhase.ResolveAllTargets(outline));

        Assert.Equal(MutationAction.ReplaceFile, target.Action);
    }

    [Fact]
    public void PlannerRules_NameReplaceFile()
    {
        Assert.Contains(nameof(MutationAction.ReplaceFile), TestPrompts.Catalog.Get(PromptIds.TaskPlanningRules));
    }
}
