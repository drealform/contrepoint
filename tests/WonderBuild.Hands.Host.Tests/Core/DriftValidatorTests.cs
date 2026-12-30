using WonderBuild.Hands.Host.Core;
using Range = WonderBuild.Hands.Host.Core.Range;

namespace WonderBuild.Hands.Host.Tests.Core;

/// <summary>textMatcherAndDrift.test.ts (driftValidator and BaselineComparison), ported.</summary>
public sealed class DriftValidatorTests
{
    private const string Baseline = "class A {\n  first() {\n    return 1;\n  }\n\n  second() {\n    return 2;\n  }\n}";

    private static DriftCheckedChange ReplaceSecond(string? baselineText) => new("ReplaceSymbol", "second", baselineText);

    private static readonly Range SecondRange = new(5, 0, 7, 3);

    private static TextSnapshot Mock(string content) => EditPlanTests.Mock(content);

    [Fact]
    public void SkipsInsertsAndWholeFileActionsAndChangesThatCarryNoBaseline()
    {
        var doc = Mock("const x = 1;");
        var range = new Range(0, 0, 0, 12);
        foreach (string action in new[] { "InsertBefore", "CreateFile", "DeleteFile" })
        {
            DriftValidator.AssertNoDrift(doc, range, new DriftCheckedChange(action, BaselineText: "other"));
        }
        DriftValidator.AssertNoDrift(doc, range, new DriftCheckedChange("ReplaceBlock", BaselineText: null));
    }

    [Fact]
    public void PassesWhenTheTargetLinesReadAsInTheBaselineWhateverChangedElsewhereOrInLineEndings()
    {
        string live = string.Join("\r\n", Baseline.Replace("return 1;", "return 100;\n    // edited by the user").Split('\n'));
        var doc = Mock(string.Join('\n', live.Split("\r\n")));
        DriftValidator.AssertNoDrift(doc, new Range(6, 0, 8, 3), ReplaceSecond(string.Join("\r\n", Baseline.Split('\n'))));
    }

    [Fact]
    public void RefusesWhenATargetLineWasEditedNamingTheLine()
    {
        var doc = Mock(Baseline.Replace("return 2;", "return 22;"));
        var ex = Assert.ThrowsAny<Exception>(() => DriftValidator.AssertNoDrift(doc, SecondRange, ReplaceSecond(Baseline)));
        Assert.Matches("Conflict: 'second' was edited .*line 7", ex.Message);
    }

    [Fact]
    public void ASecondPlanTaskReplacingAMethodAnEarlierTaskReplacedIsRefusedOnTheOldBaselineAndPassesOnTheNextOne()
    {
        // The e2e run of 2026-12-30: both tasks replaced RefreshAll, and the second was sent with the file as it was.
        const string firstTask = "  second() {\n    return 2;\n    // task 1\n  }";
        string live = Baseline.Replace("  second() {\n    return 2;\n  }", firstTask);
        var secondNow = new Range(5, 0, 8, 3);
        Assert.ThrowsAny<Exception>(() => DriftValidator.AssertNoDrift(Mock(live), secondNow, ReplaceSecond(Baseline)));

        string next = new BaselineComparison(Baseline, Baseline).ApplyEdit(new LivePosition(5, 0), new LivePosition(7, 3), firstTask);
        DriftValidator.AssertNoDrift(Mock(live), secondNow, ReplaceSecond(next));

        // The user's own edit of that method is still refused.
        var edited = Mock(live.Replace("return 2;", "return 22;"));
        Assert.ThrowsAny<Exception>(() => DriftValidator.AssertNoDrift(edited, secondNow, ReplaceSecond(next)));
    }

    private const string Xaml = "<Grid>\n        <Grid Grid.Row=\"0\" HeightRequest=\"60\">\n            <Label Text=\"My Kanban\" />\n        </Grid>\n</Grid>";

    [Fact]
    public void PassesWhenTheEditorOnlyReindentedATargetLine()
    {
        // Visual Studio re-indented the line under a pasted insert with tabs (2026-12-19): the line itself is unchanged.
        string live = Xaml.Replace("        <Grid Grid.Row", "<Grid Grid.Row=\"0\" Tabs=\"x\" />\n\t\t<Grid Grid.Row");
        var doc = EditPlanTests.Mock(live, "/Views/BoardPage.xaml", "xaml");
        DriftValidator.AssertNoDrift(doc, new Range(2, 0, 2, 40), new DriftCheckedChange("ReplaceBlock", "Grid", Xaml));
    }

    [Fact]
    public void StillRefusesAReindentedLineWhoseTextChanged()
    {
        string live = Xaml.Replace("        <Grid Grid.Row=\"0\" HeightRequest=\"60\">", "\t\t<Grid Grid.Row=\"0\" HeightRequest=\"80\">");
        var doc = EditPlanTests.Mock(live, "/Views/BoardPage.xaml", "xaml");
        var ex = Assert.ThrowsAny<Exception>(() => DriftValidator.AssertNoDrift(doc, new Range(1, 0, 1, 40), new DriftCheckedChange("ReplaceBlock", "Grid", Xaml)));
        Assert.Contains("Conflict", ex.Message);
    }

    [Fact]
    public void TheNextBaseline_ReplacesAReindentedLine_WithNothingLeftOfIt()
    {
        // The live file: the header line re-indented with tabs. The change replaces that whole line.
        string live = Xaml.Replace("        <Grid Grid.Row", "\t\t<Grid Grid.Row");
        string line = live.Split('\n')[1];
        var payload = new LocateMutationPayload("c3", "/Views/BoardPage.xaml", "ReplaceBlock", "Grid", null, null, null, Xaml);

        string next = EditPlan.NextBaselineAfter(payload, live, new Range(1, 0, 1, line.Length), "\t\t<Grid Grid.Row=\"1\" HeightRequest=\"60\">")!;

        Assert.Equal(Xaml.Replace("        <Grid Grid.Row=\"0\" HeightRequest=\"60\">", "\t\t<Grid Grid.Row=\"1\" HeightRequest=\"60\">"), next);
    }

    [Fact]
    public void TheNextBaseline_ReplacesALineThatLostItsIndentation_FromItsStart()
    {
        // Live "<Grid>" at column 0 against baseline "    <Grid>": column 0 is the line's start, not past its indentation.
        var comparison = new BaselineComparison("x\n    <Grid>\ny", "x\n<Grid>\ny", ignoreIndentation: true);

        Assert.Equal("x\n<Grid Row=\"1\">\ny", comparison.ApplyEdit(new LivePosition(1, 0), new LivePosition(1, 6), "<Grid Row=\"1\">"));
    }

    [Fact]
    public void TheNextBaseline_MapsAColumnPastTheIndentation_ToTheSameText()
    {
        // Live "\t\tab" against baseline "        ab": column 3 (before 'b') is column 9 there.
        var comparison = new BaselineComparison("x\n        ab\ny", "x\n\t\tab\ny", ignoreIndentation: true);

        Assert.Equal("x\n        aZ\ny", comparison.ApplyEdit(new LivePosition(1, 3), new LivePosition(1, 4), "Z"));
    }

    [Theory]
    [InlineData("/app/main.py")]
    [InlineData("/ci/build.yml")]
    [InlineData("/Makefile")]
    public void WhereIndentationIsMeaning_ReindentingIsStillAnEdit(string path)
    {
        const string baseline = "def f():\n    if x:\n        run()\n";
        var doc = EditPlanTests.Mock(baseline.Replace("        run()", "    run()"), path, "python");
        var ex = Assert.ThrowsAny<Exception>(() => DriftValidator.AssertNoDrift(doc, new Range(2, 0, 2, 9), new DriftCheckedChange("ReplaceBlock", "f", baseline)));
        Assert.Contains("Conflict", ex.Message);
    }

    [Fact]
    public void RefusesWhenLinesWereInsertedInsideTheTarget()
    {
        var doc = Mock(Baseline.Replace("    return 2;", "    log();\n    return 2;"));
        var ex = Assert.ThrowsAny<Exception>(() => DriftValidator.AssertNoDrift(doc, new Range(5, 0, 8, 3), ReplaceSecond(Baseline)));
        Assert.Contains("Conflict", ex.Message);
    }

    [Fact]
    public void RefusesAnEditedOneLinerEvenWhenTheSameTextExistsElsewhereInTheBaseline()
    {
        var doc = Mock(Baseline.Replace("return 2;", "return 1;"));
        var ex = Assert.ThrowsAny<Exception>(() => DriftValidator.AssertNoDrift(doc, new Range(6, 0, 6, 13), new DriftCheckedChange("ReplaceBlock", BaselineText: Baseline)));
        Assert.Contains("Conflict", ex.Message);
    }

    [Fact]
    public void DoesNotCountTheLineAWholeLineRangeEndsOnAtColumnZero()
    {
        var doc = Mock(Baseline.Replace("class A {", "class B {"));
        DriftValidator.AssertNoDrift(doc, new Range(1, 0, 4, 0), new DriftCheckedChange("DeleteSymbol", BaselineText: Baseline));
        var ex = Assert.ThrowsAny<Exception>(() => DriftValidator.AssertNoDrift(doc, new Range(0, 0, 2, 0), new DriftCheckedChange("DeleteSymbol", BaselineText: Baseline)));
        Assert.Contains("Conflict", ex.Message);
    }

    [Fact]
    public void AssertFileUnchangedNormalizesTheBomAndLineEndingsAndKeepsAFinalNewline()
    {
        DriftValidator.AssertFileUnchanged("\uFEFFa\r\nb\r\n", new DriftCheckedChange("DeleteFile", BaselineText: "a\nb\n"), "f.ts");
        Assert.Contains("Conflict", Assert.ThrowsAny<Exception>(() =>
            DriftValidator.AssertFileUnchanged("a\nb\n", new DriftCheckedChange("DeleteFile", BaselineText: "a\nb"), "f.ts")).Message);
        Assert.Contains("Conflict: 'f.ts'", Assert.ThrowsAny<Exception>(() =>
            DriftValidator.AssertFileUnchanged("a\nb2", new DriftCheckedChange("DeleteFile", BaselineText: "a\nb"), "f.ts")).Message);
        DriftValidator.AssertFileUnchanged("anything", new DriftCheckedChange("DeleteFile"), "f.ts");
    }

    private const string Abcd = "a\nb\nc\nd";

    [Fact]
    public void AppliesAnEditOnUnchangedLinesExactlyKeepingUserEditsElsewhereOutOfTheBaseline() =>
        Assert.Equal("a\nB\nC\nd", new BaselineComparison(Abcd, "USER\na\nb\nc\nd").ApplyEdit(new LivePosition(2, 0), new LivePosition(3, 1), "B\nC"));

    [Fact]
    public void PlacesAnInsertOnAChangedLineWhereThatChangedStretchStartsInTheBaseline() =>
        Assert.Equal("a\nnew\nb\nc\nd", new BaselineComparison(Abcd, "a\nX\nc\nd").ApplyEdit(new LivePosition(1, 0), new LivePosition(1, 0), "new\n"));

    [Fact]
    public void TreatsAFileTooLargeToDiffAsChangedInItsMiddleSoChecksFailSafe()
    {
        var big = Enumerable.Range(0, 3000).Select(i => $"line {i}").ToArray();
        var live = (string[])big.Clone();
        live[0] = "changed first";
        live[2999] = "changed last";
        Assert.False(new BaselineComparison(string.Join('\n', big), string.Join('\n', live)).IsRangeUnchanged(1500, 1500));
    }

    /// <summary>
    /// Expected values: the TypeScript core's driftValidator.ts coveredLines, read from it before it was removed.
    /// </summary>
    [Theory]
    [InlineData(2, 0, 2, 0, 2)]
    [InlineData(2, 3, 2, 0, 2)]
    [InlineData(2, 0, 3, 0, 2)]
    [InlineData(2, 0, 3, 1, 3)]
    [InlineData(2, 5, 2, 7, 2)]
    [InlineData(2, 0, 4, 0, 3)]
    public void CoveredLinesDropsALaterLineEndedAtColumnZeroOnly(int startLine, int startCharacter, int endLine, int endCharacter, int last) =>
        Assert.Equal((startLine, last), DriftValidator.CoveredLines(new Range(startLine, startCharacter, endLine, endCharacter)));
}
