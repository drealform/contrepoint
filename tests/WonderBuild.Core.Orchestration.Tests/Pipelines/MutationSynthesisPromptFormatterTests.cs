using WonderBuild.Tests.Shared;
using WonderBuild.Core.Prompts;
namespace WonderBuild.Core.Tests.Pipelines;

public sealed class MutationSynthesisPromptFormatterTests
{
    private static TargetChangeItem Make(
        string id,
        IReadOnlyList<string>? needs = null,
        IReadOnlyList<string>? provides = null,
        IReadOnlyList<string>? consumes = null) => new(
        Id: id,
        FilePath: "src/App.cs",
        Description: "d",
        TargetSymbol: "Foo",
        Action: MutationAction.ReplaceBlock,
        SearchAnchor: "anchor",
        DependsOn: needs,
        Provides: provides,
        Consumes: consumes);

    private static IReadOnlyDictionary<string, TargetChangeItem> Lookup(params TargetChangeItem[] targets)
    {
        var map = new Dictionary<string, TargetChangeItem>();
        foreach (var t in targets) map[t.Id] = t;
        return map;
    }

    [Fact]
    public void FormatTargetBlock_IncludesProvidesConsumesAndPrerequisiteProvides()
    {
        var c1 = Make("c1", provides: new[] { "Vm.TrySetPrompt" });
        var c2 = Make("c2", needs: new[] { "c1" }, consumes: new[] { "Vm.TrySetPrompt" }, provides: new[] { "Coordinator.Restore" });

        var block = MutationSynthesisPromptFormatter.FormatTargetBlock(TestPrompts.Catalog, c2, Lookup(c1, c2));

        Assert.Contains("provides (define exactly these names): Coordinator.Restore", block);
        Assert.Contains("consumes (existing names to use as named): Vm.TrySetPrompt", block);
        Assert.Contains("prerequisite c1 provides: Vm.TrySetPrompt", block);
    }

    /// <summary>A new action is not done until its synthesis prompt exists.</summary>
    [Fact]
    public void Every_action_has_an_instruction_and_a_Manual_one_asks_for_steps()
    {
        Assert.All(Enum.GetValues<MutationAction>(), action =>
            Assert.NotEmpty(MutationSynthesisPromptFormatter.GetActionInstruction(TestPrompts.Catalog, Make("c1") with { Action = action })));

        var manual = Make("h1") with { Action = MutationAction.Manual, FilePath = "" };
        Assert.Equal(TestPrompts.Catalog.Get(PromptIds.TaskActionManual), MutationSynthesisPromptFormatter.GetActionInstruction(TestPrompts.Catalog, manual));
    }

    [Fact]
    public void FormatTargetBlock_NoContract_OmitsContractLines()
    {
        var c1 = Make("c1");

        var block = MutationSynthesisPromptFormatter.FormatTargetBlock(TestPrompts.Catalog, c1, Lookup(c1));

        Assert.DoesNotContain("provides", block);
        Assert.DoesNotContain("consumes", block);
        Assert.DoesNotContain("prerequisite", block);
    }

    [Fact]
    public void FormatTargetBlock_UnknownPrerequisite_IsSkipped()
    {
        var c2 = Make("c2", needs: new[] { "missing" });

        var block = MutationSynthesisPromptFormatter.FormatTargetBlock(TestPrompts.Catalog, c2, Lookup(c2));

        Assert.DoesNotContain("prerequisite", block);
    }

    [Fact]
    public void CoreRules_NameTheMissingFilesField()
    {
        string rules = TestPrompts.Catalog.Get(PromptIds.TaskSynthesisRules);
        // The rules must name the schema field; their wording is free to change.
        Assert.Contains("`missing_files`", rules);
    }

    [Fact]
    public void GetActionInstruction_ReplaceFileAndWholeSymbol_AreDistinct()
    {
        var fullFile = MutationSynthesisPromptFormatter.GetActionInstruction(TestPrompts.Catalog, new TargetChangeItem(
            Id: "t1", FilePath: "src/App/Coordinator.cs", Description: "d",
            TargetSymbol: "Coordinator.cs", Action: MutationAction.ReplaceFile, SearchAnchor: string.Empty));
        var wholeSymbol = MutationSynthesisPromptFormatter.GetActionInstruction(TestPrompts.Catalog, new TargetChangeItem(
            Id: "t1", FilePath: "src/App/Coordinator.cs", Description: "d",
            TargetSymbol: "Coordinator", Action: MutationAction.ReplaceSymbol, SearchAnchor: "public sealed class Coordinator"));

        // A full-file rewrite names the file; a whole-symbol replace names only the symbol.
        Assert.NotEqual(fullFile, wholeSymbol);
        Assert.Contains("src/App/Coordinator.cs", fullFile);
        Assert.Contains("Coordinator", wholeSymbol);
        Assert.DoesNotContain("src/App/Coordinator.cs", wholeSymbol);
    }
}
