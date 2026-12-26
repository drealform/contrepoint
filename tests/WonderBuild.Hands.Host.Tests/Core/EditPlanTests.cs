using WonderBuild.Hands.Host.Core;
using WonderBuild.Hands.Host.Core.Locator;
using Range = WonderBuild.Hands.Host.Core.Range;

namespace WonderBuild.Hands.Host.Tests.Core;

/// <summary>editPlan.test.ts, deleteSpan.test.ts and additionInsert.test.ts, ported.</summary>
public sealed class EditPlanTests
{
    private static readonly string Source = string.Join('\n', "class A {", "    void Keep() { }", "    void Drop() { }", "}");

    private static TextSnapshot Doc() => new(Source, "/A.cs", "csharp");

    private static TargetRangeResolution Located(Range range, ResolutionSource source = ResolutionSource.Ast, bool degraded = false) =>
        new() { Range = range, Source = source, IsDegradedSignatureOnly = degraded };

    private static LocateMutationPayload Payload(string action = "ReplaceBlock", string? targetSymbol = null, string? anchor = null,
        string? expectedReplacement = null, string? baselineText = null) =>
        new("m1", "/A.cs", action, targetSymbol, anchor, expectedReplacement, null, baselineText);

    /// <summary>createMockSnapshot: the text with \n line endings.</summary>
    internal static TextSnapshot Mock(string content, string path = "/test.ts", string language = "typescript") =>
        new(content.Replace("\r\n", "\n"), path, language);

    [Fact]
    public void ReplacesFromColumnZeroWithTheCodeAlignedToTheTargetLine()
    {
        var plan = Assert.IsType<EditPlan>(EditPlan.PlanEdit(Doc(), Payload(anchor: "void Drop() { }", expectedReplacement: "void Drop() { Log(); }"), Located(new Range(2, 4, 2, 19)), PlanMode.Direct));
        Assert.Equal(new Range(2, 0, 2, 19), plan.EditRange);
        Assert.Equal("    void Drop() { Log(); }", plan.Text);
    }

    [Fact]
    public void RefusesLinesEditedSinceTheBaselineAndPointsAtThem()
    {
        string baseline = Source.Replace("Drop() { }", "Drop() { old(); }");
        var change = Payload(anchor: "void Drop() { }", expectedReplacement: "x", baselineText: baseline);
        var located = Located(new Range(2, 4, 2, 19));
        foreach (var refused in new[] { EditPlan.PlanEdit(Doc(), change, located, PlanMode.Direct), EditPlan.PlanEdit(Doc(), change with { RefuseIfEdited = true }, located, PlanMode.Arm) })
        {
            var plan = Assert.IsType<EditPlanRefusal>(refused);
            Assert.Equal(RefusalStage.Drift, plan.Stage);
            Assert.Equal(2, plan.RevealRange?.Start.Line);
        }

        // Arm & Locate selects them and warns: the developer decides.
        var armed = Assert.IsType<EditPlan>(EditPlan.PlanEdit(Doc(), change, located, PlanMode.Arm));
        Assert.Equal(new Range(2, 0, 2, 19), armed.EditRange);
        Assert.Contains("was edited after this change was generated (line 3). Pasting replaces", Assert.Single(armed.Warnings!));
        var delete = Assert.IsType<EditPlan>(EditPlan.PlanEdit(Doc(), change with { Action = "DeleteBlock" }, located, PlanMode.Arm));
        Assert.Contains("Deleting it removes those edits", Assert.Single(delete.Warnings!));
    }

    [Fact]
    public void AppliesTheEditToTheBaselineForTheNextChange()
    {
        var plan = Assert.IsType<EditPlan>(EditPlan.PlanEdit(Doc(), Payload(anchor: "void Drop() { }", expectedReplacement: "void Gone() { }", baselineText: Source), Located(new Range(2, 4, 2, 19)), PlanMode.Direct));
        Assert.Equal(Source.Replace("Drop", "Gone"), plan.NextBaselineText);
    }

    [Fact]
    public void DirectApplyRefusesASignatureOnlyLocationArmTakesIt()
    {
        var degraded = Located(new Range(2, 0, 2, 19), ResolutionSource.SignatureOnly, degraded: true);
        var change = Payload("ReplaceSymbol", targetSymbol: "Drop", expectedReplacement: "void Drop() { }");
        var direct = Assert.IsType<EditPlanRefusal>(EditPlan.PlanEdit(Doc(), change, degraded, PlanMode.Direct));
        Assert.Equal(RefusalStage.Locator, direct.Stage);
        Assert.True(EditPlan.PlanEdit(Doc(), change, degraded, PlanMode.Arm).Ok);
    }

    [Fact]
    public void ADeleteWritesNothingInDirectApplyArmKeepsTheAlignedCode()
    {
        var change = Payload("DeleteBlock", anchor: "void Drop() { }", expectedReplacement: "void Drop() { }");
        var direct = Assert.IsType<EditPlan>(EditPlan.PlanEdit(Doc(), change, Located(new Range(2, 4, 2, 19)), PlanMode.Direct));
        var arm = Assert.IsType<EditPlan>(EditPlan.PlanEdit(Doc(), change, Located(new Range(2, 4, 2, 19)), PlanMode.Arm));
        Assert.Equal("", direct.Text);
        Assert.Equal("    void Drop() { }", arm.Text);
        Assert.Equal(new Range(2, 0, 3, 0), direct.EditRange);
    }

    [Fact]
    public void AReplacementWithoutItsPreambleDirectRefusesArmSelectsFromTheDeclarationAndWarns()
    {
        string text = string.Join('\n', "/// <summary>Tests.</summary>", "[Collection(\"x\")]", "public class T", "{", "    void Run() { }", "}");
        TextSnapshot Documented() => new(text, "/T.cs", "csharp");
        var change = Payload("ReplaceSymbol", targetSymbol: "T", anchor: "public class T", expectedReplacement: "public class T\n{\n    void Run2() { }\n}");
        var whole = Located(new Range(1, 0, 5, 1));

        var direct = Assert.IsType<EditPlanRefusal>(EditPlan.PlanEdit(Documented(), change, whole, PlanMode.Direct));
        Assert.Equal(RefusalStage.Validation, direct.Stage);
        Assert.Contains("omits its attributes/doc comment", direct.Reason);

        var arm = Assert.IsType<EditPlan>(EditPlan.PlanEdit(Documented(), change, whole, PlanMode.Arm));
        Assert.Equal(new Range(2, 0, 5, 1), arm.EditRange);
        Assert.StartsWith("public class T", arm.Text);
        Assert.Single(arm.Warnings!);
        Assert.Contains("stay unchanged", arm.Warnings![0]);
        // With a baseline, the next baseline (the file after the paste) still holds the doc comment and attribute.
        var withBaseline = Assert.IsType<EditPlan>(EditPlan.PlanEdit(Documented(), change with { BaselineText = text }, whole, PlanMode.Arm));
        Assert.Equal(string.Join('\n', "/// <summary>Tests.</summary>", "[Collection(\"x\")]", "public class T", "{", "    void Run2() { }", "}"), withBaseline.NextBaselineText);
    }

    [Fact]
    public void ArmLeavesAWholeFileConflictCheckToTheEditorDirectChecksTheBaseline()
    {
        var change = Payload("ReplaceFile", expectedReplacement: "new", baselineText: "something else");
        var whole = Located(new Range(0, 0, 3, 1));
        Assert.True(EditPlan.PlanEdit(Doc(), change, whole, PlanMode.Arm).Ok);
        var direct = Assert.IsType<EditPlanRefusal>(EditPlan.PlanEdit(Doc(), change, whole, PlanMode.Direct));
        Assert.Equal(RefusalStage.Drift, direct.Stage);
    }

    // --- deleteSpan.test.ts: wholeLineDeleteSpan (no empty lines left where deleted code was) ---

    public static TheoryData<string, string[], int, int, int?, string[]> DeleteCases => new()
    {
        { "keeps one blank line between the neighbours", ["}", "", "class X", "{", "}", "", "class Y"], 2, 4, null, ["}", "", "class Y"] },
        { "adds no blank line between neighbours that had none", ["a", "X", "b"], 1, 1, null, ["a", "b"] },
        { "keeps the blank line before when none follows", ["a", "", "X", "b"], 2, 2, null, ["a", "", "b"] },
        { "leaves no blank first line at the top of the file", ["X", "", "b"], 0, 0, null, ["b"] },
        { "keeps the final line break at the end of the file", ["a", "", "X", ""], 2, 2, null, ["a", ""] },
        { "takes the line break before it at the end of a file without a final one", ["a", "", "X"], 2, 2, null, ["a", ""] },
        { "code following on its last line takes its place and indentation", ["a", "    class X", "    {", "    } class Y { }", "c"], 1, 3, 5, ["a", "    class Y { }", "c"] },
    };

    [Theory]
    [MemberData(nameof(DeleteCases))]
    public void WholeLineDeleteSpan(string name, string[] lines, int from, int to, int? endChar, string[] left)
    {
        _ = name;
        string text = string.Join('\n', lines);
        var doc = Mock(text);
        var span = EditPlan.WholeLineDeleteSpan(doc, new Range(from, 0, to, endChar ?? lines[to].Length));
        string after = text.Substring(0, doc.OffsetAt(span.Start)) + text.Substring(doc.OffsetAt(span.End));
        Assert.Equal(left, after.Split('\n'));
    }

    // --- additionInsert.test.ts: computeAdditionInsertPosition (AST & language-agnostic InsertBefore) ---

    private static SymbolNode Sym(string name, SymbolKind kind, Range range, Range selection, params SymbolNode[] children) =>
        new(name, kind, range, selection, children, "");

    [Fact]
    public void AnAnchorOnTheClassDeclarationLineInsertsBeforeTheClassAboveItsAttributes()
    {
        var doc = Mock(string.Join('\n',
            "namespace Demo;", "", "[GenViewModel]", "public sealed partial class PlanRootVertex : StagingVertexBase", "{",
            "    [GenProp]", "    [AlsoNotify(nameof(WarningBadgeText))]", "    private bool _hasIncompleteContext;", "}"));
        var container = Sym("PlanRootVertex", SymbolKind.Class, new Range(3, 0, 8, 1), new Range(3, 28, 3, 42),
            Sym("_hasIncompleteContext", SymbolKind.Field, new Range(7, 4, 7, 39), new Range(7, 17, 7, 38)));

        var pos = EditPlan.ComputeAdditionInsertPosition(doc, new Range(3, 0, 3, 62), true, SymbolKind.Class, container);

        Assert.Equal(2, pos.InsertLine);
        Assert.Equal(3, pos.IndentLine);
        Assert.False(pos.IsAtOrPastEof);
    }

    [Fact]
    public void AddsAContainerLevelMemberAsTheFirstMemberWhenThereIsNoAnchor()
    {
        var doc = Mock(string.Join('\n', "public class Service", "{", "    /// <summary>Existing.</summary>", "    private int _count;", "}"));
        var cls = Sym("Service", SymbolKind.Class, new Range(0, 0, 4, 1), new Range(0, 13, 0, 20),
            Sym("_count", SymbolKind.Field, new Range(3, 4, 3, 23), new Range(3, 16, 3, 22)));

        var pos = EditPlan.ComputeAdditionInsertPosition(doc, new Range(0, 0, 4, 1), false, SymbolKind.Class, cls);

        Assert.Equal(2, pos.InsertLine);
        Assert.Equal(3, pos.IndentLine);
    }

    [Fact]
    public void GivesCodeInsertedBeforeAFileScopedClassClosingBraceItsMembersIndentation()
    {
        var doc = Mock(string.Join('\n', "namespace Demo;", "", "public sealed class FormatterTests", "{", "    [Fact]", "    public void Existing() { }", "}"));
        var cls = Sym("FormatterTests", SymbolKind.Class, new Range(2, 0, 6, 1), new Range(2, 20, 2, 34),
            Sym("Existing", SymbolKind.Method, new Range(4, 4, 5, 30), new Range(5, 16, 5, 24)));

        var pos = EditPlan.ComputeAdditionInsertPosition(doc, new Range(6, 0, 6, 1), true, SymbolKind.Class, cls);

        Assert.Equal(6, pos.InsertLine);
        Assert.Equal(4, pos.IndentLine);
    }

    [Fact]
    public void InsertsBeforeXamlClosingTagAndGodotTscnNodeHeader()
    {
        var xamlDoc = Mock(string.Join('\n', "<StackPanel>", "    <TextBlock Text=\"Existing\" />", "</StackPanel>"));
        var xamlPos = EditPlan.ComputeAdditionInsertPosition(xamlDoc, new Range(2, 0, 2, 13), true);
        Assert.Equal(2, xamlPos.InsertLine);
        Assert.False(xamlPos.IsAtOrPastEof);

        var tscnDoc = Mock(string.Join('\n', "[node name=\"Root\" type=\"Control\"]", "", "[node name=\"Player\" type=\"Node2D\" parent=\".\"]", "position = Vector2(10, 20)"));
        var tscnPos = EditPlan.ComputeAdditionInsertPosition(tscnDoc, new Range(2, 0, 2, 45), true);
        Assert.Equal(2, tscnPos.InsertLine);
        Assert.False(tscnPos.IsAtOrPastEof);
    }

    [Fact]
    public void BuildAdditionLineReplacementSelectsTheExistingLineAndStagesTheInsertionBeforeIt()
    {
        var doc = Mock(string.Join('\n', "public class Service", "{", "    [Fact]", "    public void ExistingMethod()", "    {", "    }", "}"));

        var insertPos = EditPlan.ComputeAdditionInsertPosition(doc, new Range(3, 4, 3, 32), true);
        Assert.Equal(2, insertPos.InsertLine);
        Assert.Equal(3, insertPos.IndentLine);

        var replacement = EditPlan.BuildAdditionLineReplacement(doc, insertPos, "public void NewMethod()\n{\n    DoWork();\n}");

        Assert.Equal(new Range(2, 0, 2, "    [Fact]".Length), replacement.Range);
        Assert.Equal(string.Join('\n', "    public void NewMethod()", "    {", "        DoWork();", "    }", "", "    [Fact]"), replacement.Payload);
    }

    [Fact]
    public void BuildAdditionLineReplacementIndentsAChildOneLevelDeeperBeforeAXamlClosingTag()
    {
        var doc = Mock(string.Join('\n', "<UserControl>", "    <StackPanel>", "        <TextBlock Text=\"First\" />", "    </StackPanel>", "</UserControl>"));

        var insertPos = EditPlan.ComputeAdditionInsertPosition(doc, new Range(3, 4, 3, 17), true);
        var replacement = EditPlan.BuildAdditionLineReplacement(doc, insertPos, "<Button Content=\"Added\" />");

        Assert.Equal(new Range(3, 0, 3, "    </StackPanel>".Length), replacement.Range);
        Assert.Equal("        <Button Content=\"Added\" />\n    </StackPanel>", replacement.Payload);
    }
}
