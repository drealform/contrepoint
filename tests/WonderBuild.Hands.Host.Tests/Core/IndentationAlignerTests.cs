using WonderBuild.Hands.Host.Core;

namespace WonderBuild.Hands.Host.Tests.Core;

/// <summary>coreUtilities.test.ts (indentationAligner), ported.</summary>
public sealed class IndentationAlignerTests
{
    private static string L(params string[] lines) => string.Join('\n', lines);

    public static TheoryData<string, string, string, bool, string> Cases => new()
    {
        { "removes excess indentation", "    const a = 1;\n    const b = 2;", "  ", false, "  const a = 1;\n  const b = 2;" },
        { "keeps relative child indentation and blank lines", "    if (c) {\n\n        nested();\n    }", "  ", false, "  if (c) {\n\n      nested();\n  }" },
        { "normalizes CRLF to LF", "const x = 1;\r\nconst y = 2;", "  ", false, "  const x = 1;\n  const y = 2;" },
        { "adds no trailing newline to existing code", "const a = 1;", "", false, "const a = 1;" },
        { "ends new code with a newline", "const a = 1;", "", true, "const a = 1;\n" },
        { "turns empty new code into a single newline", "", "    ", true, "\n" },
        { "LLM artifact: first line stripped to column 0, rest at 8 spaces", "int count = 1;\n        var a = 2;\n        var b = 3;", "    ", false, "    int count = 1;\n    var a = 2;\n    var b = 3;" },
        { "LLM artifact: signature at column 0, body and brace at 8 spaces", "public void Foo()\n        {\n            Bar();\n        }", "    ", false, "    public void Foo()\n    {\n        Bar();\n    }" },
        { "Python block opener keeps its relative indentation", "def calculate(x):\n    y = x * 2\n    return y", "    ", false, "    def calculate(x):\n        y = x * 2\n        return y" },
        { "attribute at column 0 followed by an 8-space declaration", "[Fact]\n        public void TestFoo()\n        {\n        }", "    ", false, "    [Fact]\n    public void TestFoo()\n    {\n    }" },
        { "LLM artifact: first line over-indented relative to the rest", "        int a = 1;\nint b = 2;\nint c = 3;", "  ", false, "  int a = 1;\n  int b = 2;\n  int c = 3;" },
        {
            "tag continuation lines keep their offset from the open tag",
            "                <TextBlock Text=\"{Binding Count}\"\n                           FontSize=\"11\"\n                           Foreground=\"White\"/>", "    ", false,
            "    <TextBlock Text=\"{Binding Count}\"\n               FontSize=\"11\"\n               Foreground=\"White\"/>"
        },
        { "call continuation lines keep their offset from the call", "Run(first,\n    second);", "        ", false, "        Run(first,\n            second);" },
        { "a first line at column 0 that continues keeps its continuation lines deeper", "total = (value +\n         2)", "    ", false, "    total = (value +\n             2)" },
        { "a doc comment ending in ? or = is complete, not continued", "/// Is it ready?\n    public bool Ready => true;", "    ", false, "    /// Is it ready?\n    public bool Ready => true;" },
        { "a preprocessor line ending in \\ is still continued", "#define TWICE(x) \\\n    ((x) * 2)", "", false, "#define TWICE(x) \\\n    ((x) * 2)" },
        { "a doc comment at column 0 with the rest at file indentation lost its indent", "/// <summary>Runs.</summary>\n    /// <returns>Done.</returns>\n    public bool Run() => true;", "    ", false, "    /// <summary>Runs.</summary>\n    /// <returns>Done.</returns>\n    public bool Run() => true;" },
        {
            "expression-bodied member sent with its indent keeps its body one level deeper",
            "    public bool IsNear(DateOnly d) =>\n        !Contains(d) &&\n        ((a && b) ||\n         (c && d));", "    ", false,
            "    public bool IsNear(DateOnly d) =>\n        !Contains(d) &&\n        ((a && b) ||\n         (c && d));"
        },
        { "tab target indentation with a nested block", "if (c) {\n    nested();\n}", "\t", false, "\tif (c) {\n\t\tnested();\n\t}" },
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void Aligns(string label, string code, string indent, bool isNew, string expected)
    {
        _ = label;
        Assert.Equal(expected, IndentationAligner.AlignIndentation(code, indent, isNew));
    }

    [Fact]
    public void PreservesInteriorLinesOfMultiLineTemplateVerbatimPythonAndGoStringLiterals()
    {
        Assert.Equal(
            L("    const sql = `", "SELECT *", "  FROM items  ", "`;", "    return sql;"),
            IndentationAligner.AlignIndentation(L("const sql = `", "SELECT *", "  FROM items  ", "`;", "return sql;"), "    ", false, "typescript"));

        Assert.Equal(
            L("        var text = @\"line1", "flush-left", "  indented\";", "        return text;"),
            IndentationAligner.AlignIndentation(L("var text = @\"line1", "flush-left", "  indented\";", "return text;"), "        ", false, "csharp"));

        Assert.Equal(
            L("    def greet():", "        msg = \"\"\"", "hello", "  world", "\"\"\"", "        return msg"),
            IndentationAligner.AlignIndentation(L("def greet():", "    msg = \"\"\"", "hello", "  world", "\"\"\"", "    return msg"), "    ", false, "python"));
    }

    [Fact]
    public void ShiftsCSharpRawStringLiteralsTogetherWithTheirClosingDelimiter() =>
        Assert.Equal(
            L("        var json = \"\"\"", "            { \"a\": 1 }", "            \"\"\";", "        return json;"),
            IndentationAligner.AlignIndentation(L("var json = \"\"\"", "    { \"a\": 1 }", "    \"\"\";", "return json;"), "        ", false, "csharp"));

    [Fact]
    public void ShiftsPythonStatementLevelDocstringsWithTheirFunctionAndHandlesCSharpQuote()
    {
        Assert.Equal(
            L("    def greet():", "        \"\"\"", "        Returns a greeting.", "        \"\"\"", "        return \"hi\""),
            IndentationAligner.AlignIndentation(L("def greet():", "    \"\"\"", "    Returns a greeting.", "    \"\"\"", "    return \"hi\""), "    ", false, "python"));

        Assert.Equal(
            L("    const string q = @\"\"\"\";", "    return q;"),
            IndentationAligner.AlignIndentation(L("const string q = @\"\"\"\";", "return q;"), "    ", false, "csharp"));
    }

    [Fact]
    public void DoesNotFreezeTheLinesAfterABacktickThatOpensNoString()
    {
        // A backtick inside a JS regex literal.
        Assert.Equal(L("    const tick = /`/g;", "    if (ok) {", "      run();", "    }"),
            IndentationAligner.AlignIndentation(L("const tick = /`/g;", "if (ok) {", "  run();", "}"), "    ", false, "typescript"));

        // The regex's backtick does not pair with the template literal that follows it.
        Assert.Equal(L("    const tick = /`/g;", "    run();", "    const s = `a", "  b`;", "    done();"),
            IndentationAligner.AlignIndentation(L("const tick = /`/g;", "run();", "const s = `a", "  b`;", "done();"), "    ", false, "typescript"));

        // PowerShell: the backtick is a line continuation, not a string.
        Assert.Equal(L("    Get-Item `", "      -Path $p", "    Write-Host done"),
            IndentationAligner.AlignIndentation(L("Get-Item `", "  -Path $p", "Write-Host done"), "    ", false, "powershell"));

        // A backtick in a comment opens a string the snippet never closes: the rest is still aligned.
        Assert.Equal(L("    const a = 1; /* use ` here */", "    const b = 2;", "    const c = 3;"),
            IndentationAligner.AlignIndentation(L("const a = 1; /* use ` here */", "const b = 2;", "const c = 3;"), "    ", false, "typescript"));

        Assert.Equal(L("    const s = `a", "    b", "    c"),
            IndentationAligner.AlignIndentation(L("const s = `a", "b", "c"), "    ", false, "typescript"));
    }
}
