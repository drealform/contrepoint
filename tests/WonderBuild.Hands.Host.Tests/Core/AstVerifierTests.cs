using WonderBuild.Hands.Host.Core;
using Range = WonderBuild.Hands.Host.Core.Range;

namespace WonderBuild.Hands.Host.Tests.Core;

/// <summary>astVerifier.test.ts, ported.</summary>
public sealed class AstVerifierTests
{
    private static readonly DelimiterDelta Balanced = new(0, 0, 0);

    private static SymbolNode Symbol(string name, SymbolKind kind, params SymbolNode[] children)
    {
        var range = new Range(0, 0, 0, 0);
        return new SymbolNode(name, kind, range, range, children, "");
    }

    private static SymbolNode[] FormatterTree(string methodName, params SymbolNode[] extra) =>
    [
        Symbol("SourceCodeFormatter", SymbolKind.Class,
        [
            Symbol("FormatWithLineNumbers(string) : string", SymbolKind.Method),
            Symbol($"{methodName}(string?) : string", SymbolKind.Method),
            .. extra,
        ]),
    ];

    private static PostEditVerificationResult Verify(SymbolNode[] afterSymbols) =>
        AstVerifier.VerifyPostEditIntegrity(new PostEditVerificationInput(
            "csharp", "class C { void A() { } }", "class C { void A() { } }",
            FormatterTree("NormalizeMethodHeaderIndentation"), afterSymbols, "NormalizeMethodHeaderIndentation", "ReplaceBlock"));

    [Fact]
    public void AcceptsARenameReplacedByANewSymbolOfTheSameKindUnderTheSameParent() =>
        Assert.True(Verify(FormatterTree("AlignMethodHeaderWithBrace")).Valid);

    [Fact]
    public void RejectsAReplaceThatRemovedTheTargetWithoutASameKindReplacement()
    {
        var after = new[] { Symbol("SourceCodeFormatter", SymbolKind.Class, Symbol("FormatWithLineNumbers(string) : string", SymbolKind.Method), Symbol("_cache", SymbolKind.Field)) };
        var result = Verify(after);
        Assert.False(result.Valid);
        Assert.Contains("disappeared", result.Reason);
    }

    [Fact]
    public void StillRejectsARenameThatRemovedASibling()
    {
        var after = new[] { Symbol("SourceCodeFormatter", SymbolKind.Class, Symbol("AlignMethodHeaderWithBrace(string?) : string", SymbolKind.Method)) };
        var result = Verify(after);
        Assert.False(result.Valid);
        Assert.Contains("FormatWithLineNumbers", result.Reason);
    }

    private static PostEditVerificationResult RunNested(SymbolNode[] before, SymbolNode[] after) =>
        AstVerifier.VerifyPostEditIntegrity(new PostEditVerificationInput("csharp", "x", "x", before, after, "Options", "ReplaceBlock"));

    private static SymbolNode Options(params SymbolNode[] children) => Symbol("Options", SymbolKind.Class, children);

    private static readonly SymbolNode Ctor = Symbol("Options(string)", SymbolKind.Constructor);

    [Fact]
    public void RejectsAnEditThatNestsATypeInsideATypeOfTheSameName()
    {
        var result = RunNested([Options(Ctor)], [Options(Options(Ctor))]);
        Assert.False(result.Valid);
        Assert.Contains("same name", result.Reason);
    }

    [Fact]
    public void DoesNotFlagSelfNestingThatAlreadyExistedBeforeTheEdit()
    {
        SymbolNode[] nested = [Options(Options(Ctor))];
        Assert.True(RunNested(nested, nested).Valid);
    }

    private static readonly SymbolNode Parse = Symbol("Parse(string[]) : Options", SymbolKind.Method);
    private static readonly SymbolNode Name = Symbol("Name", SymbolKind.Property);

    private static PostEditVerificationResult RunPreserve(SymbolNode[] after, bool preserveTargetMembers = false) =>
        AstVerifier.VerifyPostEditIntegrity(new PostEditVerificationInput("csharp", "x", "x",
            [Options(Name, Symbol("Options(string)", SymbolKind.Constructor), Parse)], after, "Options", "ReplaceBlock", preserveTargetMembers));

    [Fact]
    public void RejectsTheReplacementWhenItDroppedAMember()
    {
        var result = RunPreserve([Options(Name, Symbol("Options(string, int)", SymbolKind.Constructor))], true);
        Assert.False(result.Valid);
        Assert.Contains("Parse(string[])", result.Reason);
    }

    [Fact]
    public void AcceptsTheReplacementWhenEveryMemberSurvivesAndOnlyTheConstructorChanged() =>
        Assert.True(RunPreserve([Options(Name, Symbol("Options(string, int)", SymbolKind.Constructor), Parse)], true).Valid);

    [Fact]
    public void AllowsDroppingAMemberWhenTheTypeItselfWasTargeted() =>
        Assert.True(RunPreserve([Options(Name, Symbol("Options(string)", SymbolKind.Constructor))]).Valid);

    private static PostEditVerificationResult Lexical(string language, string before, string after, string target) =>
        AstVerifier.VerifyPostEditIntegrity(new PostEditVerificationInput(language, before, after, null, null, target, "ReplaceSymbol"));

    [Fact]
    public void IgnoresRustLifetimesAndRawStrings()
    {
        string before = "fn first(s: &str) -> &str {\n    let raw = r#\"{ not a brace\"#;\n    s\n}";
        string after = "fn first<'a>(s: &'a str) -> &'a str {\n    let raw = r#\"{ not a brace\"#;\n    s\n}";
        Assert.Equal(Balanced, AstVerifier.ComputeDelimiterDelta(after, "rust"));
        var res = Lexical("rust", before, after, "first");
        Assert.True(res.Valid, res.Reason);
    }

    [Fact]
    public void HandlesCSharpVerbatimAndRawStrings()
    {
        string before = "class C { string A() => \"ok\"; }";
        string after = "class C { string A() => @\"C:\\\" + @\"say \"\"{hi}\"\"\" + \"\"\"\n{raw}\n\"\"\"; }";
        Assert.Equal(Balanced, AstVerifier.ComputeDelimiterDelta(after, "csharp"));
        var res = Lexical("csharp", before, after, "A");
        Assert.True(res.Valid, res.Reason);
    }

    [Fact]
    public void HandlesGoBacktickRawStringsAndCppDigitSeparators()
    {
        Assert.Equal(Balanced, AstVerifier.ComputeDelimiterDelta("func f() string { return `C:\\{path}\\` }", "go"));
        Assert.Equal(Balanced, AstVerifier.ComputeDelimiterDelta("int f() { return 1'000'000 + 0xFF'FF; }", "cpp"));
    }

    [Fact]
    public void HandlesJsxApostrophesRegexLiteralsCssUrlsAndCSharpQuotes()
    {
        Assert.Equal(Balanced, AstVerifier.ComputeDelimiterDelta("export function Banner() { const s = 'ok'; return <p>Don't panic, users' data</p>; }", "typescriptreact"));
        Assert.Equal(Balanced, AstVerifier.ComputeDelimiterDelta("function f(x: string) { const r = /\\{|\\(/g; return /\\[/i.test(x) ? a / b : 0; }", "typescript"));
        Assert.Equal(Balanced, AstVerifier.ComputeDelimiterDelta(".hero { background: url(https://cdn.example.com/a.png); color: red; }", "css"));
        Assert.Equal(Balanced, AstVerifier.ComputeDelimiterDelta(".hero { background: url(//cdn.example.com/a.png); } // trailing comment (", "scss"));
        Assert.Equal(Balanced, AstVerifier.ComputeDelimiterDelta("class C { const string Quote = @\"\"\"\"; void Run() { } }", "csharp"));
    }

    [Fact]
    public void DoesNotReadAJsxClosingTagOrADivisionAfterIncrementAsARegexLiteral()
    {
        string list = "const List = () => <ul>{items.map(i => <li key={i}>{i}</li>)}</ul>;";
        Assert.Equal(Balanced, AstVerifier.ComputeDelimiterDelta(list, "typescriptreact"));
        Assert.Equal(Balanced, AstVerifier.ComputeDelimiterDelta(list, "javascriptreact"));
        Assert.Equal(Balanced, AstVerifier.ComputeDelimiterDelta("const Box = () => <div><span>x</span>{cond ? <b>y</b> : null}</div>;", "typescriptreact"));
        Assert.Equal(Balanced, AstVerifier.ComputeDelimiterDelta("const Row = () => <tr><td>{a}</td><Cell value={b} /><td>{c}</td></tr>;", "typescriptreact"));
        Assert.Equal(Balanced, AstVerifier.ComputeDelimiterDelta("const Nav = () => <Link to={home}>/home/{id}</Link>;", "typescriptreact"));
        Assert.Equal(Balanced, AstVerifier.ComputeDelimiterDelta("function half(a: number) { const x = a++ / 2; // half (rounded\n return x-- / 2; // again [\n}", "typescript"));
        // Still regex literals: after '=>', after a single '+', and as a call argument.
        Assert.Equal(Balanced, AstVerifier.ComputeDelimiterDelta("const f = (s: string) => /\\(/.test(s) ? 1 + /\\[/.exec(s)!.index : s.split(/\\{/).length;", "typescript"));
    }
}
