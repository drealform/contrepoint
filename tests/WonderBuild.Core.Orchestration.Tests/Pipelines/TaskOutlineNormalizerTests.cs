using WonderBuild.Core.Llm.Schemas;

namespace WonderBuild.Core.Tests.Pipelines;

public sealed class TaskOutlineNormalizerTests
{
    [Fact]
    public void NormalizePlan_ValidAndDefaultContext_NormalizesCleanly()
    {
        Assert.Throws<ArgumentNullException>(() => TaskOutlineNormalizer.NormalizePlan(null!));

        var outlineWithDefaults = new TaskOutlineSchema(
            ChallengeLevel: ChallengeLevel.Moderate,
            ArchitecturalNotes: null!,
            Challenges: null,
            Alternatives: null,
            TargetChanges: null,
            MissingFiles: null
        );
        var planDefaults = TaskOutlineNormalizer.NormalizePlan(outlineWithDefaults);
        Assert.Equal(string.Empty, planDefaults.ArchitecturalNotes);
        Assert.Empty(planDefaults.Challenges);
        Assert.Empty(planDefaults.Alternatives);
        Assert.Empty(planDefaults.DirectTargets);

        var outlinePopulated = new TaskOutlineSchema(
            ChallengeLevel: ChallengeLevel.Moderate,
            ArchitecturalNotes: "Architecture clean",
            Challenges: new List<ChallengeItem> { new(ChallengeCategory.Performance, "Risk 1", ChallengeSeverity.Major) },
            Alternatives: new List<AlternativeOption> { new("alt-1", "Opt A", "Desc", true, Array.Empty<TargetChangeItem>()) },
            TargetChanges: new List<TargetChangeItem> { new("tc-1", "File.cs", "Desc", "MethodA", MutationAction.ReplaceSymbol, "anchor") },
            MissingFiles: null
        );
        var planPopulated = TaskOutlineNormalizer.NormalizePlan(outlinePopulated);
        Assert.Equal("Moderate", planPopulated.ChallengeLevel);
        Assert.Equal("Architecture clean", planPopulated.ArchitecturalNotes);
        Assert.False(planPopulated.HasIncompleteContext);
        Assert.Single(planPopulated.Challenges);
        Assert.Single(planPopulated.Alternatives);
        Assert.Single(planPopulated.DirectTargets);
    }

    [Fact]
    public void NormalizePlan_MissingFiles_SetIncompleteContextAndSummary()
    {
        var outlineWithMissing = new TaskOutlineSchema(
            ChallengeLevel: ChallengeLevel.Complex,
            ArchitecturalNotes: "Notes",
            Challenges: null,
            Alternatives: null,
            TargetChanges: null,
            MissingFiles: new List<string> { "src/A.cs", "src/B.cs" }
        );
        var planMissing = TaskOutlineNormalizer.NormalizePlan(outlineWithMissing);
        Assert.True(planMissing.HasIncompleteContext);
        Assert.Equal("src/A.cs, src/B.cs", planMissing.MissingFilesSummary);
    }

    [Fact]
    public void NormalizeAlternative_NullAndPopulated_AppliesDefaultsOrPreserves()
    {
        Assert.Throws<ArgumentNullException>(() => TaskOutlineNormalizer.NormalizeAlternative(null!));

        var emptyAlt = new PlanAlternative("   ", "", null!, false, Array.Empty<MutationTarget>());
        var normEmpty = TaskOutlineNormalizer.NormalizeAlternative(emptyAlt);
        Assert.Equal(32, normEmpty.Id.Length);
        Assert.Equal("Alternative", normEmpty.Title);
        Assert.Equal(string.Empty, normEmpty.Description);

        var populatedAlt = new PlanAlternative("custom-id", "Custom Title", "Valid description", true, Array.Empty<MutationTarget>());
        var normPopulated = TaskOutlineNormalizer.NormalizeAlternative(populatedAlt);
        Assert.Equal("custom-id", normPopulated.Id);
        Assert.Equal("Custom Title", normPopulated.Title);
        Assert.Equal("Valid description", normPopulated.Description);
        Assert.True(normPopulated.IsRecommended);
    }

    [Fact]
    public void NormalizeTarget_NullAndPopulated_DerivesSymbolOrPreserves()
    {
        Assert.Throws<ArgumentNullException>(() => TaskOutlineNormalizer.NormalizeTarget(null!));

        var derivedTarget = new MutationTarget(
            Id: null!, FilePath: Path.Combine(Path.GetTempPath(), "MyProject", "NewService.cs"), Description: "Desc",
            TargetSymbol: "  ", Action: MutationAction.CreateFile, SearchAnchor: "  var x = 1;  \n",
            ChallengeLevel: "Moderate", ExecutionOrder: 0, DependsOn: null!);
        var normDerived = TaskOutlineNormalizer.NormalizeTarget(derivedTarget);
        Assert.False(string.IsNullOrWhiteSpace(normDerived.Id));
        Assert.Equal("NewService.cs", normDerived.TargetSymbol);
        Assert.Equal(string.Empty, normDerived.SearchAnchor); // file operations carry no anchor
        Assert.Equal(1, normDerived.ExecutionOrder);
        Assert.Empty(normDerived.DependsOn!);

        var existingTarget = new MutationTarget(
            Id: "target-42", FilePath: "src/Foo.cs", Description: "Refactoring",
            TargetSymbol: "ExecuteOperation", Action: MutationAction.ReplaceBlock, SearchAnchor: "void Run()",
            ChallengeLevel: "High", ExecutionOrder: 5, DependsOn: new[] { "target-41" });
        var normExisting = TaskOutlineNormalizer.NormalizeTarget(existingTarget);
        Assert.Equal("target-42", normExisting.Id);
        Assert.Equal("ExecuteOperation", normExisting.TargetSymbol);
        Assert.Equal(5, normExisting.ExecutionOrder);
        Assert.Single(normExisting.DependsOn!);
    }

    [Fact]
    public void NormalizeTarget_NullOrBlankEntryInDependsOn_IsDropped()
    {
        var target = new MutationTarget("t2", "src/Foo.cs", "d", "Run", MutationAction.ReplaceBlock, "void Run()",
            DependsOn: new string[] { null!, " ", "t1" });

        Assert.Equal(new[] { "t1" }, TaskOutlineNormalizer.NormalizeTarget(target).DependsOn);
    }

    [Fact]
    public void NormalizeTarget_BlockEditWithoutSymbol_NamesTheFile()
    {
        var target = new MutationTarget("t1", "src/Foo.cs", "d", "", MutationAction.DeleteBlock, "using System;");

        Assert.Equal("Foo.cs", TaskOutlineNormalizer.NormalizeTarget(target).TargetSymbol);
    }

    [Theory]
    [InlineData(MutationAction.ReplaceSymbol)]
    [InlineData(MutationAction.DeleteSymbol)]
    public void NormalizeTarget_WholeSymbolActionWithoutSymbol_StaysEmptyAndNeverBecomesAFileReplace(MutationAction action)
    {
        var target = new MutationTarget("t1", "src/Foo.cs", "d", " ", action, "void Run()");

        var once = TaskOutlineNormalizer.NormalizeTarget(target);
        var twice = TaskOutlineNormalizer.NormalizeTarget(once);

        Assert.Equal(string.Empty, twice.TargetSymbol);
        Assert.Equal(action, twice.Action);
    }

    [Theory]
    [InlineData("non-XML without angle brackets", "string s = \"\"hello\"\";", "Service.cs")]
    [InlineData("C# with angle brackets keeps empty strings", "protected HavenEffectBase(\n    string description = \"\",\n    string customIcon = \"\",\n    string loreText = \"Unassigned\")\n{\n    List<string> names = new(); // <-- filled later\n    Func<string> empty = () => \"\";\n    string verbatim = @\"say \"\"hi\"\"\";\n}", "CoreHaven/HavenEffects.cs")]
    [InlineData("no file path", "<ColumnDefinition Width=\"\"1.5*\"\" />", null)]
    [InlineData("razor markup mixed with code", "<p>@(name == \"\" ? fallback : name)</p>", "View.razor")]
    [InlineData("cshtml markup mixed with code", "<p>@(name == \"\" ? fallback : name)</p>", "Index.cshtml")]
    public void HealDoubledQuotes_PreservesContent(string caseName, string input, string? filePath)
    {
        _ = caseName;
        Assert.Equal(input, TaskOutlineNormalizer.HealDoubledQuotes(input, filePath));
    }

    [Theory]
    [InlineData("xaml", "<ColumnDefinition Width=\"\"1.5*\"\" Height=\"\"*\"\" Empty=\"\"\"\" />", "MainWindow.xaml", "<ColumnDefinition Width=\"1.5*\" Height=\"*\" Empty=\"\" />")]
    [InlineData("csproj", "<Item Include=\"\"a.cs\"\" />", "App.csproj", "<Item Include=\"a.cs\" />")]
    [InlineData("props", "<Item Include=\"\"a.cs\"\" />", "Directory.Build.props", "<Item Include=\"a.cs\" />")]
    [InlineData("resx uppercase extension", "<Item Include=\"\"a.cs\"\" />", "Strings.RESX", "<Item Include=\"a.cs\" />")]
    [InlineData("htm", "<Item Include=\"\"a.cs\"\" />", "page.htm", "<Item Include=\"a.cs\" />")]
    [InlineData("html keeps valid empty values", "<a href=\"\"x\"\" title=\"\"/><b id=\"\"></b><script>var s = \"\"; f(\"\", t = \"\");</script>", "index.html", "<a href=\"x\" title=\"\"/><b id=\"\"></b><script>var s = \"\"; f(\"\", t = \"\");</script>")]
    public void HealDoubledQuotes_HealsDoubledQuotes(string caseName, string input, string filePath, string expected)
    {
        _ = caseName;
        Assert.Equal(expected, TaskOutlineNormalizer.HealDoubledQuotes(input, filePath));
    }

    // The editor places every line by its offset from the first: a stripped first-line indent flattened the body of
    // an expression-bodied member to the header's column (seen 2026-12-15, Generation.IsNear).
    [Theory]
    [InlineData("Generation.cs", "\n    public bool IsNear(DateOnly d) =>\n        !Contains(d) &&\n        d > Start;  \n\n", "    public bool IsNear(DateOnly d) =>\n        !Contains(d) &&\n        d > Start;")]
    [InlineData("MainWindow.xaml", "\r\n  \r\n    <Grid Width=\"\"10\"\">\r\n        <Border />\r\n    </Grid>\r\n", "    <Grid Width=\"10\">\r\n        <Border />\r\n    </Grid>")]
    public void HealDoubledQuotesInCode_KeepsTheFirstLineIndent(string filePath, string input, string expected)
    {
        Assert.Equal(expected, TaskOutlineNormalizer.HealDoubledQuotesInCode(input, filePath));
    }
}
