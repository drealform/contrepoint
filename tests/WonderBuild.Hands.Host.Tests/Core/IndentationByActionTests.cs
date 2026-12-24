using WonderBuild.Hands.Host.Core;
using Range = WonderBuild.Hands.Host.Core.Range;

namespace WonderBuild.Hands.Host.Tests.Core;

/// <summary>
/// indentationByAction.test.ts, ported: every action that places code keeps the code's own relative indentation,
/// whatever base indent the model wrote it at. Each case is checked in the edited document, in both modes.
/// </summary>
public sealed class IndentationByActionTests
{
    private static readonly PlanMode[] Modes = [PlanMode.Arm, PlanMode.Direct];

    /// <summary>The base indents a model writes a snippet at: none, the file's member or statement indent, or deeper.</summary>
    private static readonly int[] ModelBases = [0, 4, 8, 12];

    private static string[] Indent(IEnumerable<string> lines, int width) => lines.Select(l => l.Length == 0 ? "" : new string(' ', width) + l).ToArray();

    private static string[] Edited(TextSnapshot document, LocateMutationPayload payload, IReadOnlyList<SymbolNode>? symbols, PlanMode mode)
    {
        var plan = LocateAndPlan.Run(new LocateAndPlanInput(document, symbols, payload, mode, symbols != null)).Plan;
        var ok = Assert.IsType<EditPlan>(plan);
        string text = document.GetText();
        string after = text.Substring(0, document.OffsetAt(ok.EditRange.Start)) + ok.Text + text.Substring(document.OffsetAt(ok.EditRange.End));
        return System.Text.RegularExpressions.Regex.Split(after, "\r\n|\r|\n");
    }

    /// <summary>The expected lines appear in the document as one run; on a mismatch the assertion shows the run as it came out.</summary>
    private static void AssertContainsBlock(string[] lines, string[] expected)
    {
        int start = Array.IndexOf(lines, expected[0]);
        Assert.Equal(expected, start < 0 ? lines : lines.Skip(start).Take(expected.Length).ToArray());
    }

    private static SymbolNode Sym(string name, SymbolKind kind, Range range, Range selection, params SymbolNode[] children) =>
        new(name, kind, range, selection, children, "");

    private static readonly string[] CsLines =
    [
        "namespace N;", "", "public sealed class Outer", "{", "    private int _count;", "", "    public void Run()", "    {",
        "        if (_count > 0)", "        {", "            Stop();", "        }", "    }", "", "    public sealed class Inner", "    {",
        "        public int Size() => 1;", "    }", "}",
    ];

    private static TextSnapshot CsDocument() => new(string.Join('\n', CsLines), "/Outer.cs", "csharp");

    private static SymbolNode[] CsSymbols() =>
    [
        Sym("Outer", SymbolKind.Class, new Range(2, 0, 18, 1), new Range(2, 20, 2, 25),
            Sym("_count", SymbolKind.Field, new Range(4, 4, 4, 23), new Range(4, 16, 4, 22)),
            Sym("Run() : void", SymbolKind.Method, new Range(6, 4, 12, 5), new Range(6, 16, 6, 19)),
            Sym("Inner", SymbolKind.Class, new Range(14, 4, 17, 5), new Range(14, 24, 14, 29),
                Sym("Size() : int", SymbolKind.Method, new Range(16, 8, 16, 31), new Range(16, 19, 16, 23)))),
    ];

    /// <summary>Members at base indent 0; NAME is the member's name.</summary>
    private static readonly (string Name, string[] Lines)[] MemberShapes =
    [
        ("expression body with continuation lines", ["public bool NAME(int d) =>", "    !Contains(d) &&", "    ((d > 1 && d < 5) ||", "     (d > 9));"]),
        ("expression body two levels deep", ["public int NAME(int a, int b) =>", "        a + b;"]),
        ("fluent chain", ["public int[] NAME() =>", "    _items", "        .Where(x => x % 2 == 0)", "        .ToArray();"]),
        ("block body with a nested block", ["public void NAME()", "{", "    if (_count > 0)", "    {", "        Stop();", "    }", "}"]),
        ("wrapped parameters", ["public void NAME(", "    int first,", "    int second)", "{", "    Use(first, second);", "}"]),
        ("doc comment and attribute", ["/// <summary>Counts.</summary>", "[Obsolete]", "public int NAME() => _count;"]),
        ("blank line in the body", ["public void NAME()", "{", "    First();", "", "    Second();", "}"]),
    ];

    /// <summary>Where members go: [label, action, symbol the change names, anchor, the target's indent].</summary>
    private static readonly (string Label, string Action, string Name, string Anchor, int TargetIndent)[] MemberTargets =
    [
        ("InsertBefore a member", "InsertBefore", "Added", "public void Run()", 4),
        ("InsertBefore a nested class member", "InsertBefore", "Added", "public int Size() => 1;", 8),
        ("ReplaceSymbol a member", "ReplaceSymbol", "Run", "public void Run()", 4),
        ("ReplaceSymbol a nested class member", "ReplaceSymbol", "Size", "public int Size() => 1;", 8),
    ];

    public static TheoryData<int, int, int, int> MemberCases()
    {
        var data = new TheoryData<int, int, int, int>();
        for (int t = 0; t < MemberTargets.Length; t++)
            for (int s = 0; s < MemberShapes.Length; s++)
                for (int b = 0; b < ModelBases.Length; b++)
                    for (int m = 0; m < Modes.Length; m++) data.Add(t, s, b, m);
        return data;
    }

    [Theory]
    [MemberData(nameof(MemberCases))]
    public void CSharpMembers(int target, int shape, int modelBase, int mode)
    {
        var (_, action, name, anchor, targetIndent) = MemberTargets[target];
        var code = MemberShapes[shape].Lines.Select(l => l.Replace("NAME", name)).ToArray();
        var payload = new LocateMutationPayload("m", "/Outer.cs", action, name, anchor, string.Join('\n', Indent(code, ModelBases[modelBase])));
        AssertContainsBlock(Edited(CsDocument(), payload, CsSymbols(), Modes[mode]), Indent(code, targetIndent));
    }

    /// <summary>Statements at base indent 0, replacing the `if` block inside Run (statement indent 8).</summary>
    private static readonly string[][] StatementShapes =
    [
        ["if (_count > 0 &&", "    _count < 10)", "{", "    Stop();", "}"],
        ["var evens = _items", "    .Where(x => x > 0)", "    .ToArray();"],
        ["Log(", "    \"stopping\",", "    _count);", "Stop();"],
        ["_count =", "    _count + 1;"],
    ];

    public static TheoryData<int, int, int> StatementCases()
    {
        var data = new TheoryData<int, int, int>();
        for (int s = 0; s < StatementShapes.Length; s++)
            for (int b = 0; b < ModelBases.Length; b++)
                for (int m = 0; m < Modes.Length; m++) data.Add(s, b, m);
        return data;
    }

    [Theory]
    [MemberData(nameof(StatementCases))]
    public void CSharpReplaceBlock(int shape, int modelBase, int mode)
    {
        var payload = new LocateMutationPayload("m", "/Outer.cs", "ReplaceBlock", null,
            "if (_count > 0)\n        {\n            Stop();\n        }", string.Join('\n', Indent(StatementShapes[shape], ModelBases[modelBase])));
        AssertContainsBlock(Edited(CsDocument(), payload, CsSymbols(), Modes[mode]), Indent(StatementShapes[shape], 8));
    }

    private static readonly (string Label, string Path, string Language, string[] Lines, string Action, string Anchor, string[] Shape, int TargetIndent)[] OtherCases =
    [
        (
            "XAML InsertBefore a closing tag: element with aligned attributes", "/Panel.xaml", "xml",
            ["<UserControl>", "    <StackPanel>", "        <Button Content=\"Run\"/>", "    </StackPanel>", "</UserControl>"],
            "InsertBefore", "</StackPanel>",
            ["<Border Padding=\"4\"", "        Margin=\"2\">", "    <TextBlock Text=\"Hi\" />", "</Border>"], 8
        ),
        (
            "TypeScript ReplaceBlock: promise chain", "/handler.ts", "typescript",
            ["function handle() {", "    const value = 1;", "    replaceMe();", "    return value;", "}"],
            "ReplaceBlock", "replaceMe();",
            ["load()", "    .then(r => r.json())", "    .catch(() => null);"], 4
        ),
        (
            "Python ReplaceBlock: if/else", "/handler.py", "python",
            ["def handle():", "    value = 1", "    replace_me()", "    return value"],
            "ReplaceBlock", "replace_me()",
            ["if value:", "    print(value)", "else:", "    print(\"none\")"], 4
        ),
        (
            "Python ReplaceBlock: continued expression", "/handler.py", "python",
            ["def handle():", "    value = 1", "    replace_me()", "    return value"],
            "ReplaceBlock", "replace_me()",
            ["total = (value +", "         2)"], 4
        ),
    ];

    public static TheoryData<int, int, int> OtherLanguageCases()
    {
        var data = new TheoryData<int, int, int>();
        for (int c = 0; c < OtherCases.Length; c++)
            for (int b = 0; b < ModelBases.Length; b++)
                for (int m = 0; m < Modes.Length; m++) data.Add(c, b, m);
        return data;
    }

    [Theory]
    [MemberData(nameof(OtherLanguageCases))]
    public void OtherLanguagesAnchorsOnly(int index, int modelBase, int mode)
    {
        var (_, path, language, lines, action, anchor, shape, targetIndent) = OtherCases[index];
        var document = new TextSnapshot(string.Join('\n', lines), path, language);
        var payload = new LocateMutationPayload("m", path, action, path.Substring(1), anchor, string.Join('\n', Indent(shape, ModelBases[modelBase])));
        AssertContainsBlock(Edited(document, payload, null, Modes[mode]), Indent(shape, targetIndent));
    }

    /// <summary>
    /// A project file's one-line ReplaceBlock written without indentation (2026-12-20, Visual Studio with the 1.0.2
    /// extension: the Core project's line came out with a tab among lines indented with spaces). The line keeps the
    /// file's own indentation, spaces or tabs, in both modes.
    /// </summary>
    [Theory]
    [InlineData(0, false)]
    [InlineData(1, false)]
    [InlineData(0, true)]
    [InlineData(1, true)]
    public void A_project_file_line_written_without_indentation_takes_the_lines_own(int mode, bool tabs)
    {
        string inner = tabs ? "\t\t" : "    ";
        string[] lines = tabs
            ? ["<Project Sdk=\"Microsoft.NET.Sdk\">", "", "\t<PropertyGroup>", "\t\t<TargetFramework>net9.0-windows10.0.19041.0</TargetFramework>", "\t\t<OutputType>Exe</OutputType>", "\t</PropertyGroup>", "</Project>"]
            : ["<Project Sdk=\"Microsoft.NET.Sdk\">", "", "  <PropertyGroup>", "    <TargetFramework>net9.0</TargetFramework>", "    <ImplicitUsings>enable</ImplicitUsings>", "    <Nullable>enable</Nullable>", "  </PropertyGroup>", "</Project>"];
        string framework = tabs ? "net9.0-windows10.0.19041.0" : "net9.0";
        var document = new TextSnapshot(string.Join("\r\n", lines), "/App.csproj", "xml");
        var payload = new LocateMutationPayload("m", "/App.csproj", "ReplaceBlock", "TargetFramework",
            $"<TargetFramework>{framework}</TargetFramework>", $"<TargetFramework>{framework.Replace("net9.0", "net10.0")}</TargetFramework>");

        string[] after = Edited(document, payload, null, Modes[mode]);

        Assert.Contains($"{inner}<TargetFramework>{framework.Replace("net9.0", "net10.0")}</TargetFramework>", after);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void ReplaceFileWritesTheCodeAsTheModelWroteIt(int mode)
    {
        string[] file = ["namespace N;", "", "public sealed class Outer", "{", "    public bool IsNear(int d) =>", "        !Contains(d) &&", "         d > 1;", "}", ""];
        var payload = new LocateMutationPayload("m", "/Outer.cs", "ReplaceFile", "Outer.cs", null, string.Join('\n', file), null, string.Join('\n', CsLines));
        Assert.Equal(file, Edited(CsDocument(), payload, CsSymbols(), Modes[mode]));
    }
}
