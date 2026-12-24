using WonderBuild.Hands.Host.Core;
using WonderBuild.Hands.Host.Editor;
using WonderBuild.Hands.Host.Locator;
using CSharpSymbols = WonderBuild.Hands.Host.Symbols.CSharpSymbols;
using LocateMutationPayload = WonderBuild.Hands.Host.Core.LocateMutationPayload;

namespace WonderBuild.Hands.Host.Tests.Core;

/// <summary>
/// 1.1.0 items 21 and 6: a change lands on the member it names; when several fit, direct apply refuses and Arm &amp; Locate
/// selects the first and names the others, never the likeliest one silently; the post-edit check knows which member was chosen; code keeps its lines' offsets, also when it steps out of a block.
/// </summary>
public sealed class StrictTargetTests
{
    private static readonly PlanMode[] Modes = [PlanMode.Arm, PlanMode.Direct];

    private static IReadOnlyList<SymbolNode> Symbols(string text) => CoreLocator.Symbols(CSharpSymbols.Of(text));

    private static string L(params string[] lines) => string.Join('\n', lines);

    private static LocateAndPlanResult Run(string text, string action, string? target, string? anchor, string code, PlanMode mode, string path = "/A.cs", string language = "csharp")
    {
        var symbols = language == "csharp" ? Symbols(text) : null;
        return LocateAndPlan.Run(new LocateAndPlanInput(new TextSnapshot(text, path, language), symbols,
            new LocateMutationPayload("m", path, action, target, anchor, code, null, text), mode, symbols != null));
    }

    private static string After(string text, EditPlan plan)
    {
        var document = new TextSnapshot(text, "/A.cs", "csharp");
        return text[..document.OffsetAt(plan.EditRange.Start)] + plan.Text + text[document.OffsetAt(plan.EditRange.End)..];
    }

    /// <summary>The document after the change, the same in both modes and accepted by the post-edit check.</summary>
    private static void AssertEdited(string expected, string text, string action, string? target, string? anchor, string code)
    {
        foreach (var mode in Modes)
        {
            var plan = Assert.IsType<EditPlan>(Run(text, action, target, anchor, code, mode).Plan);
            string after = After(text, plan);
            Assert.Equal(expected, after);
            var check = EditPlan.VerifyEdit(plan, new LocateMutationPayload("m", "/A.cs", action, target, anchor, code), "csharp",
                new DocumentState(text, Symbols(text)), new DocumentState(after, Symbols(after)));
            Assert.True(check.Valid, check.Reason);
        }
    }

    /// <summary>Several places fit: direct apply refuses with the reason, Arm &amp; Locate selects the first and says so.</summary>
    private static void AssertSeveral(string text, string action, string? target, string? anchor, string code, int selectedLine, string warning, params string[] reasonHolds)
    {
        var refusal = Assert.IsType<EditPlanRefusal>(Run(text, action, target, anchor, code, PlanMode.Direct).Plan);
        foreach (string part in reasonHolds) Assert.Contains(part, refusal.Reason);

        var armed = Assert.IsType<EditPlan>(Run(text, action, target, anchor, code, PlanMode.Arm).Plan);
        Assert.Equal(selectedLine, armed.EditRange.Start.Line + 1);
        Assert.Equal([$"Contrepoint: {warning}"], armed.Resolution.Warnings);
    }

    // Names

    private static readonly string FieldAndProperty = L("public class User", "{", "    private string name;", "", "    public string Name", "    {", "        get { return name; }", "    }", "}");

    [Theory]
    [InlineData("Name", "public string Name")]
    [InlineData("User.Name", "public string Name")]
    [InlineData("User.Name", null)]
    public void APropertyIsNotItsFieldInOtherCase(string target, string? anchor) =>
        AssertEdited(FieldAndProperty.Replace("return name;", "return name.Trim();"), FieldAndProperty, "ReplaceSymbol", target, anchor,
            L("public string Name", "{", "    get { return name.Trim(); }", "}"));

    [Fact]
    public void ANameInTheWrongCaseIsStillFoundWhenItIsTheOnlyOne()
    {
        string text = L("public class User", "{", "    public void Save() { }", "}");
        AssertEdited(text.Replace("{ }", "{ Go(); }"), text, "ReplaceSymbol", "user.save", null, "public void Save() { Go(); }");
    }

    [Fact]
    public void AnExactNameInAnotherTypeDoesNotWinOverTheNamedType()
    {
        string text = L("public class A", "{", "    public void run() { }", "}", "public class B", "{", "    public void Run() { }", "}");
        AssertEdited(text.Replace("Run() { }", "Run() { Go(); }"), text, "ReplaceSymbol", "B.run", null, "public void Run() { Go(); }");
    }

    [Theory]
    [InlineData("Log.Record")]
    [InlineData("Record")]
    [InlineData("public MyType Record(string s)")]
    public void AMethodNamedLikeAKeywordIsTheMethodNotItsClass(string target)
    {
        string text = L("public class Log", "{", "    private int _n;", "", "    public MyType Record(string s)", "    {", "        _n++;", "    }", "", "    public void Other() { }", "}");
        AssertEdited(text.Replace("_n++;", "_n += 2;"), text, "ReplaceSymbol", target, "public MyType Record(string s)", L("public MyType Record(string s)", "{", "    _n += 2;", "}"));
    }

    // Several members of one name

    private static readonly string Effects = L(
        "public interface IEffect", "{", "    void Apply();", "}",
        "public class A : IEffect", "{", "    public void Apply() { One(); }", "}",
        "public class B : IEffect", "{", "    public void Apply() { Two(); }", "}");

    [Theory]
    [InlineData("ReplaceSymbol", "public void Apply()", "public void Apply() { New(); }")]
    [InlineData("ReplaceSymbol", null, "public void Apply() { New(); }")]
    [InlineData("DeleteSymbol", "public void Apply()", "")]
    [InlineData("DeleteSymbol", null, "")]
    public void AnUndecidedNameTakesTheFirstOnlyInArm_NamingThePlaces(string action, string? anchor, string code) =>
        AssertSeveral(Effects, action, "Apply", anchor, code, 3, "3 places match. Selected line 3; also fits lines 7, 11.", "IEffect.Apply (line 3)", "A.Apply (line 7)", "B.Apply (line 11)");

    [Fact]
    public void TheTypeTheAnchorOrTheCodeDecidesBetweenThem()
    {
        string expected = Effects.Replace("Two();", "New();");
        AssertEdited(expected, Effects, "ReplaceSymbol", "B.Apply", "public void Apply()", "public void Apply() { New(); }");
        AssertEdited(expected, Effects, "ReplaceSymbol", "Apply", "public void Apply() { Two(); }", "public void Apply() { New(); }");
        AssertEdited(Effects.Replace("void Apply();", "void Apply(); // changed"), Effects, "ReplaceSymbol", "Apply", "void Apply();", "void Apply(); // changed");
    }

    private static readonly string Overloads = L("public class S", "{", "    public void Save(int a) { One(); }", "    public void Save(string b)", "    {", "        Two();", "    }", "}");

    [Theory]
    [InlineData(null)]
    [InlineData("public void Save(string text)")]
    public void AnOverloadIsChosenByTheCodesOwnDeclaration(string? anchor) =>
        AssertEdited(Overloads.Replace("Two();", "New();"), Overloads, "ReplaceSymbol", "S.Save", anchor, L("public void Save(string b)", "{", "    New();", "}"));

    [Fact]
    public void AnOverloadNothingNamesTakesTheFirstOnlyInArm() =>
        AssertSeveral(Overloads, "ReplaceSymbol", "S.Save", null, "public void Save(long c) { }", 3, "2 places match. Selected line 3; also fits line 4.", "S.Save (line 3)", "S.Save (line 4)");

    [Fact]
    public void ABlockEditGoesToTheOverloadHoldingItsAnchor() =>
        AssertEdited(Overloads.Replace("Two();", "New();"), Overloads, "ReplaceBlock", "S.Save", "Two();", "        New();");

    [Fact]
    public void ABlockEditWhoseAnchorIsInSeveralMembersNamesTheAnchorsLines()
    {
        // The anchor is twice in the first Save and once in the second: one message for all of them.
        string text = L("public class S", "{", "    public void Save(int a)", "    {", "        Go();", "        Go();", "    }", "    public void Save(string b)", "    {", "        Go();", "    }", "}");
        AssertSeveral(text, "ReplaceBlock", "S.Save", "Go();", "Stop();", 5, "3 places match. Selected line 5; also fits lines 6, 10.", "S.Save (line 3)", "S.Save (line 8)");
    }

    [Fact]
    public void AnInsertAnchorFoundOnlyOutsideTheUndecidedMembersCarriesNoWarning()
    {
        string text = L("using System;", "public class S", "{", "    public void Save(int a) { }", "    public void Save(string b) { }", "}");
        var armed = Assert.IsType<EditPlan>(Run(text, "InsertBefore", "S.Save", "using System;", "using System.IO;", PlanMode.Arm).Plan);
        Assert.Equal(0, armed.EditRange.Start.Line);
        Assert.Empty(armed.Resolution.Warnings ?? []);
    }

    [Fact]
    public void ManyPlacesAreCountedAndTheFirstLinesNamed()
    {
        string text = L([.. Enumerable.Repeat("go();", 12)]);
        var armed = Assert.IsType<EditPlan>(Run(text, "ReplaceBlock", null, "go();", "stop();", PlanMode.Arm, "/a.js", "javascript").Plan);
        Assert.Equal(["Contrepoint: 12 places match. Selected line 1; also fits lines 2, 3, 4, 5, 6, 7, 8, 9, ..."], armed.Resolution.Warnings);
    }

    [Fact]
    public void AnOverloadCanStillBeInsertedAtAnotherMember()
    {
        string text = L("public class S", "{", "    public void Save(int a) { }", "    public void Save(string b) { }", "    public void Other() { }", "}");
        AssertEdited(text.Replace("    public void Other", "    public void Save(long c) { }\n    public void Other"), text, "InsertBefore", "S.Save", "public void Other() { }", "public void Save(long c) { }");
    }

    [Fact]
    public void AnInsertGoesToTheAnchorsOwnLine_NotToOneThatResemblesItInTheNamedMember()
    {
        string text = L("public class S", "{", "    private static readonly Item[] Items = new[]", "    {", "        new Item(),", "    };", "    public Item[] Save()", "    {", "        return", "            new[]", "            {", "                new Item(),", "            };", "    }", "}");
        AssertEdited(text.Replace("    private static readonly Item[]", "    public void Save(int a) { }\n    private static readonly Item[]"), text,
            "InsertBefore", "S.Save", "private static readonly Item[] Items = new[]", "public void Save(int a) { }");
    }

    [Fact]
    public void AGenericTypeIsToldFromThePlainOneOfItsName()
    {
        string text = L("public class Repo", "{", "    public void Go() { One(); }", "}", "public class Repo<T>", "{", "    public void Go() { Two(); }", "}");
        AssertEdited(text.Replace("Two();", "New();"), text, "ReplaceSymbol", "Repo<T>.Go", null, "public void Go() { New(); }");
        AssertSeveral(text, "ReplaceSymbol", "Repo.Go", null, "public void Go() { New(); }", 3, "2 places match. Selected line 3; also fits line 7.", "Repo.Go (line 3)", "Repo<T>.Go (line 7)");
    }

    [Fact]
    public void AWholeTypeIsNotDeletedForItsConstructorsName()
    {
        string text = L("public class S", "{", "    public S() { }", "    public void Go() { }", "}");
        AssertSeveral(text, "DeleteSymbol", "S.S", null, "", 3, "2 places match. Selected line 3; also fits line 1.");
        AssertEdited(L("public class S", "{", "    public void Go() { }", "}"), text, "DeleteSymbol", "S.S", "public S() { }", "");
    }

    [Fact]
    public void APropertyNamedLikeItsTypeIsNotTheType()
    {
        string text = L("public class Color", "{", "    public int R;", "}", "public class Theme", "{", "    public Color Color { get; set; }", "}");
        AssertEdited(text.Replace("get; set;", "get; init;"), text, "ReplaceSymbol", "Theme.Color", null, "public Color Color { get; init; }");
        AssertSeveral(text, "DeleteSymbol", "Color", null, "", 1, "2 places match. Selected line 1; also fits line 7.", "Color (line 1)", "Theme.Color (line 7)");
    }

    [Fact]
    public void AConstructorNothingNamesTakesTheFirstOnlyInArm()
    {
        string text = L("public class S", "{", "    public S() { }", "    public S(int a)", "    {", "        One();", "    }", "    public void Go() { }", "    public void Go2() { }", "}");
        AssertSeveral(text, "ReplaceSymbol", "S.S", null, L("public S(long a)", "{", "}"), 3, "2 places match. Selected line 3; also fits line 4.", "S.S (line 3)");
        AssertEdited(text.Replace("One();", "Two();"), text, "ReplaceSymbol", "S.S", null, L("public S(int a)", "{", "    Two();", "}"));
    }

    // The post-edit check

    private static PostEditVerificationResult Check(string before, string after, string action, string target, string? anchor, string code)
    {
        var plan = Assert.IsType<EditPlan>(Run(before, action, target, anchor, code, PlanMode.Direct).Plan);
        return EditPlan.VerifyEdit(plan, new LocateMutationPayload("m", "/A.cs", action, target, anchor, code), "csharp",
            new DocumentState(before, Symbols(before)), new DocumentState(after, Symbols(after)));
    }

    [Fact]
    public void TheCheckRejectsAnEditThatLosesAnotherOverload()
    {
        const string code = "public void Save(int a) { New(); }";
        var check = Check(Overloads, L("public class S", "{", "    " + code, "}"), "ReplaceSymbol", "S.Save", "public void Save(int a) { One(); }", code);
        Assert.False(check.Valid);
        Assert.Contains("Save", check.Reason);
    }

    [Fact]
    public void TheCheckRejectsAFieldLostToItsPropertyInOtherCase()
    {
        string code = L("public string Name", "{", "    get { return name.Trim(); }", "}");
        var check = Check(FieldAndProperty, FieldAndProperty.Replace("    private string name;\n\n", ""), "ReplaceSymbol", "User.Name", null, code);
        Assert.False(check.Valid);
        Assert.Contains("name", check.Reason);
    }

    [Fact]
    public void TheCheckRejectsAReplacementThatDeclaresAnotherMemberASecondTime()
    {
        // The anchor names one overload and the code is the other's: one is lost and the other is there twice.
        const string code = "public void Save(string b) { New(); }";
        string before = L("public class S", "{", "    public void Save(int a) { One(); }", "    public void Save(string b) { Two(); }", "}").Replace("{ Two(); }", "{ New(); }");
        var plan = Assert.IsType<EditPlan>(Run(before, "ReplaceSymbol", "S.Save", "public void Save(int a) { One(); }", code, PlanMode.Direct).Plan);
        string after = After(before, plan);
        var check = EditPlan.VerifyEdit(plan, new LocateMutationPayload("m", "/A.cs", "ReplaceSymbol", "S.Save"), "csharp", new DocumentState(before, Symbols(before)), new DocumentState(after, Symbols(after)));
        Assert.False(check.Valid);
        Assert.Contains("twice", check.Reason);
    }

    // Indentation

    private static readonly string Python = L("def f(x):", "    if x:", "        log(x)", "        return x", "    return 0", "");

    [Theory]
    [InlineData("        return x + 1\n    return 1")] // as in the file
    [InlineData("    return x + 1\nreturn 1")] // moved to the margin
    [InlineData("return x + 1\n    return 1")] // the first line lost its indent
    public void CodeThatStepsOutOfABlockKeepsTheStep(string code)
    {
        foreach (var mode in Modes)
        {
            var plan = Assert.IsType<EditPlan>(Run(Python, "ReplaceBlock", null, L("        return x", "    return 0"), code, mode, "/a.py", "python").Plan);
            Assert.Equal(Python.Replace("return x\n", "return x + 1\n").Replace("return 0", "return 1"), After(Python, plan));
        }
    }

    [Fact]
    public void ABlockThatClosesBracesKeepsTheirLayout()
    {
        string text = L("class C", "{", "    int F(int x)", "    {", "        if (x > 0)", "        {", "            Log(x);", "        }", "        return 0;", "    }", "}");
        AssertEdited(text.Replace("Log(x);", "Log(x + 1);").Replace("return 0;", "return 1;"), text, "ReplaceBlock", "C.F",
            L("            Log(x);", "        }", "        return 0;"), L("            Log(x + 1);", "        }", "        return 1;"));
    }

    [Theory]
    [InlineData("        a = 1\nb = 2", "    ")] // the step would leave the page
    [InlineData("        a = 1\nb = 2", "        ")] // later lines without any indent, at a level block
    [InlineData("            a = 1\n        b = 2", "        ")] // only the first line is too deep
    public void AFirstLineIndentedByMistakeIsStillStraightened(string code, string indent)
    {
        string text = L("def f():", indent + "x = 0", indent + "y = 0", "");
        var plan = Assert.IsType<EditPlan>(Run(text, "ReplaceBlock", null, L("x = 0", "y = 0"), code, PlanMode.Direct, "/a.py", "python").Plan);
        Assert.Equal(L("def f():", indent + "a = 1", indent + "b = 2", ""), After(text, plan));
    }
}
