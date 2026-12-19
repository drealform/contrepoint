using WonderBuild.Hands.Host.Core;
using WonderBuild.Hands.Host.Core.Locator;
using Range = WonderBuild.Hands.Host.Core.Range;

namespace WonderBuild.Hands.Host.Tests.Core;

/// <summary>braceScanner.test.ts, ported.</summary>
public sealed class BraceScannerTests
{
    private static TextSnapshot Mock(string content, string path, string language) => EditPlanTests.Mock(content, path, language);

    private static string Lines(params string[] lines) => string.Join('\n', lines);

    [Fact]
    public void CountsCodeBracesIgnoringStringsEscapedQuotesAndComments()
    {
        string code = Lines(
            "function test() {",
            "    const str1 = \" { not a brace } \";",
            "    const str2 = ' { also not } ';",
            "    const str3 = ` ` + \"{ neither }\";",
            "    const str4 = \"escaped \\\" { quote\";",
            "    // { comment brace",
            "    /* { block comment } */",
            "    if (true) {",
            "        doWork();",
            "    }",
            "}");

        var counts = BraceScanner.CountCodeBraces(code);
        Assert.Equal(2, counts.OpenBraces);
        Assert.Equal(2, counts.CloseBraces);
    }

    [Theory]
    [InlineData("public void Run() { if (true) { DoStuff(); } }", "csharp", true)]
    [InlineData("public void Run() { if (true) { DoStuff();", "csharp", false)]
    [InlineData("public abstract Task<Result> ExecuteAsync(Command cmd, CancellationToken ct);", "csharp", true)]
    [InlineData("public void BrokenSignature(", "csharp", false)]
    [InlineData("def compute():\n    return 42", "python", true)]
    public void EvaluatesHealth(string code, string lang, bool expectedHealthy)
    {
        var doc = Mock(code, $"/test.{(lang == "python" ? "py" : "cs")}", lang);
        var range = new Range(0, 0, doc.LineCount - 1, code.Length);
        Assert.Equal(expectedHealthy, BraceScanner.IsAstRangeHealthy(doc, range).Healthy);
    }

    [Fact]
    public void ScansABalancedMethodBlockWithItsAttributes()
    {
        var doc = Mock(Lines(
            "namespace Web;",
            "",
            "public class Controller",
            "{",
            "    [HttpGet]",
            "    [Authorize]",
            "    public IActionResult GetData()",
            "    {",
            "        var data = Fetch();",
            "        return Ok(data);",
            "    }",
            "}"), "/Controller.cs", "csharp");
        var result = BraceScanner.ScanBalancedBlock(doc, 6);
        Assert.Equal(ResolutionSource.BraceHeuristic, result.Source);
        Assert.NotNull(result.Range);
        Assert.Equal(4, result.Range!.Start.Line);
        Assert.Equal(10, result.Range.End.Line);
    }

    [Fact]
    public void ScansASingleLineSemicolonDeclaration()
    {
        var doc = Mock(Lines("public interface IRepo", "{", "    Task<Item> GetByIdAsync(int id);", "}"), "/IRepo.cs", "csharp");
        var result = BraceScanner.ScanBalancedBlock(doc, 2);
        Assert.Equal(ResolutionSource.BraceHeuristic, result.Source);
        Assert.Equal(2, result.Range!.Start.Line);
        Assert.Equal(2, result.Range.End.Line);
    }

    [Fact]
    public void ClampsToTheSiblingBoundaryWhenABraceIsNeverClosed()
    {
        var doc = Mock(Lines(
            "public class Broken",
            "{",
            "    public void MethodA()",
            "    {",
            "        brokenCode(",
            "    ",
            "    public void MethodB()",
            "    {",
            "        return;",
            "    }",
            "}"), "/Broken.cs", "csharp");
        var result = BraceScanner.ScanBalancedBlock(doc, 2);
        Assert.Equal(ResolutionSource.BraceHeuristic, result.Source);
        Assert.Equal(2, result.Range!.Start.Line);
        Assert.Equal(4, result.Range.End.Line);
    }

    [Fact]
    public void StopsAtASiblingDeclarationWithoutABraceOrSemicolon()
    {
        var doc = Mock(Lines("const limit = 10", "", "export function run() {", "  return limit", "}"), "/app.ts", "typescript");
        var result = BraceScanner.ScanBalancedBlock(doc, 0);
        Assert.Equal(ResolutionSource.None, result.Source);
        Assert.Null(result.Range);
    }

    [Fact]
    public void AcceptsValidDeclarationsWithoutBracesOrSemicolons()
    {
        Assert.True(BraceScanner.IsAstRangeHealthy(Mock("type UserID int", "/types.go", "go"), new Range(0, 0, 0, 15), SymbolKind.Struct).Healthy);
        Assert.True(BraceScanner.IsAstRangeHealthy(Mock("export const add = (a: number, b: number) => a + b", "/math.ts", "typescript"), new Range(0, 0, 0, 50), SymbolKind.Function).Healthy);
        Assert.False(BraceScanner.IsAstRangeHealthy(Mock("export function broken(", "/broken.ts", "typescript"), new Range(0, 0, 0, 23), SymbolKind.Function).Healthy);
        Assert.True(BraceScanner.IsAstRangeHealthy(Mock("    Active = 1,", "/status.cs", "csharp"), new Range(0, 0, 0, 15), SymbolKind.EnumMember).Healthy);
        Assert.False(BraceScanner.IsAstRangeHealthy(Mock("public void BrokenMethod()", "/broken.cs", "csharp"), new Range(0, 0, 0, 26), SymbolKind.Method).Healthy);
    }

    [Fact]
    public void KeepsTheClosingBraceOfAColumnZeroFunction()
    {
        var doc = Mock(Lines("function topLevel() {", "  return 1;", "}"), "/top.ts", "typescript");
        var result = BraceScanner.ScanBalancedBlock(doc, 0);
        Assert.Equal(ResolutionSource.BraceHeuristic, result.Source);
        Assert.Equal(0, result.Range!.Start.Line);
        Assert.Equal(2, result.Range.End.Line);
    }

    [Fact]
    public void RejectsCutOffConcreteHeadersMissingTheirOpeningBrace()
    {
        Assert.False(BraceScanner.IsAstRangeHealthy(Mock("export function compute(a: number): string", "/cut.ts", "typescript"), new Range(0, 0, 0, 42), SymbolKind.Function).Healthy);
        Assert.False(BraceScanner.IsAstRangeHealthy(Mock("func Handle(x int) error", "/cut.go", "go"), new Range(0, 0, 0, 24), SymbolKind.Function).Healthy);
        Assert.False(BraceScanner.IsAstRangeHealthy(Mock("export class Service", "/cut.ts", "typescript"), new Range(0, 0, 0, 20), SymbolKind.Class).Healthy);
        Assert.True(BraceScanner.IsAstRangeHealthy(Mock("declare function external(x: number): void", "/env.d.ts", "typescript"), new Range(0, 0, 0, 42), SymbolKind.Function).Healthy);
    }

    [Fact]
    public void RejectsABracelessRangeThatStopsRightBeforeItsOwnOpeningBrace()
    {
        // A class method whose range ends at the return type: the body that follows would be left behind.
        var sameLine = Mock(Lines("class Service {", "  run(a: number): number {", "    return a;", "  }", "}"), "/service.ts", "typescript");
        Assert.False(BraceScanner.IsAstRangeHealthy(sameLine, new Range(1, 2, 1, 25), SymbolKind.Method).Healthy);

        // The brace on the next line (Allman style) counts as well.
        var nextLine = Mock(Lines("class Service", "{", "  run(a: number): number", "  {", "    return a;", "  }", "}"), "/service.ts", "typescript");
        Assert.False(BraceScanner.IsAstRangeHealthy(nextLine, new Range(2, 2, 2, 25), SymbolKind.Method).Healthy);

        // A signature that really has no body is followed by the next member or the parent's closing brace.
        var signatures = Mock(Lines("interface Repo {", "  run(a: number): number", "  stop(): void", "}"), "/repo.ts", "typescript");
        Assert.True(BraceScanner.IsAstRangeHealthy(signatures, new Range(1, 2, 1, 25), SymbolKind.Method).Healthy);
        Assert.True(BraceScanner.IsAstRangeHealthy(signatures, new Range(2, 2, 2, 14), SymbolKind.Method).Healthy);
    }

    [Fact]
    public void FindsTheFirstTopLevelSemicolon()
    {
        Assert.Equal(4, BraceScanner.FindStatementTerminator("_bar;"));
        Assert.Equal(10, BraceScanner.FindStatementTerminator("_s = \"a;b\"; // c;"));
        Assert.Equal(21, BraceScanner.FindStatementTerminator("_f = () => { Run(); };"));
        Assert.Equal(-1, BraceScanner.FindStatementTerminator("_bar"));
    }

    [Fact]
    public void RustCountsOnlyCodeBracesAroundLifetimesLabelsCharLiteralsAndRawStrings()
    {
        string code = Lines(
            "fn first<'a>(s: &'a str) -> &'a str {",
            "    'outer: loop { break 'outer; }",
            "    let open = '{';",
            "    let quote = '\\'';",
            "    let close = b'}';",
            "    let face = '😀';",
            "    let raw = r#\"a \"quoted\" { brace\"#;",
            "    let path = r\"C:\\dir\\\";",
            "    s",
            "}");
        Assert.Equal(new BraceCounts(2, 2), BraceScanner.CountCodeBraces(code, "rust"));
    }

    [Fact]
    public void RustFindsAStatementSemicolonAfterAStaticLifetime()
    {
        Assert.Equal(23, BraceScanner.FindStatementTerminator("let s: &'static str = x;", "rust"));
    }

    [Fact]
    public void RustAcceptsTheRangeOfAFunctionWithLifetimes()
    {
        var doc = Mock("fn first<'a>(s: &'a str) -> &'a str {\n    &s[..1]\n}", "/lib.rs", "rust");
        Assert.True(BraceScanner.IsAstRangeHealthy(doc, new Range(0, 0, 2, 1)).Healthy);
    }

    [Fact]
    public void RustEndsEachFunctionAtItsOwnBraceAndKeepsItsAttribute()
    {
        var doc = Mock(Lines(
            "impl Parser {",
            "    fn first<'a>(&self, s: &'a str) -> &'a str {",
            "        if s.is_empty() { return s; }",
            "        &s[..1]",
            "    }",
            "",
            "    #[inline]",
            "    fn second(&self) -> char {",
            "        let c = '{';",
            "        c",
            "    }",
            "}"), "/parser.rs", "rust");

        var first = BraceScanner.ScanBalancedBlock(doc, 1);
        Assert.Equal((1, 4, (bool?)null), (first.Range!.Start.Line, first.Range.End.Line, first.BoundsGuessed));
        var second = BraceScanner.ScanBalancedBlock(doc, 7);
        Assert.Equal((6, 10, (bool?)null), (second.Range!.Start.Line, second.Range.End.Line, second.BoundsGuessed));
    }

    [Fact]
    public void RustStopsAGuessedRangeAtTheNextFn()
    {
        var doc = Mock(Lines("impl Parser {", "    fn broken(&self) {", "        if ready {", "", "    fn next(&self) {}", "}"), "/parser.rs", "rust");
        var result = BraceScanner.ScanBalancedBlock(doc, 1);
        Assert.Equal((1, 2, (bool?)true), (result.Range!.Start.Line, result.Range.End.Line, result.BoundsGuessed));
    }
}
