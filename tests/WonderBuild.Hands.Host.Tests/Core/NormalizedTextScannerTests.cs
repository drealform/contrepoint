using WonderBuild.Hands.Host.Core;
using WonderBuild.Hands.Host.Core.Locator;

namespace WonderBuild.Hands.Host.Tests.Core;

/// <summary>normalizedTextScanner.test.ts, anchorClosingLines.test.ts and the textMatcher cases of textMatcherAndDrift.test.ts, ported.</summary>
public sealed class NormalizedTextScannerTests
{
    private static TextSnapshot Mock(string content) => EditPlanTests.Mock(content);

    [Theory]
    [InlineData("public async Task<List<Dictionary<string, int>>> ProcessTransactionsAsync<T>(int id, CancellationToken ct)", "processtransactionsasync")]
    [InlineData("export async function calculateOrderTotal(items: CartItem[]): Promise<number> {", "calculateordertotal")]
    [InlineData("public sealed class OrderProcessorService<T> : BaseService, IOrderProcessor", "orderprocessorservice")]
    [InlineData("ProcessPayment, ValidatePaymentMethod", "processpayment")]
    [InlineData("WonderBuild.Core.Services.PaymentGateway.AuthorizeTransaction", "authorizetransaction")]
    public void ExtractsTheBaseIdentifier(string input, string expected) =>
        Assert.Equal(expected, NormalizedTextScanner.ExtractBaseIdentifier(input));

    [Fact]
    public void ExtractsTheParentQualifierOfADottedSymbolOnly()
    {
        Assert.Equal("orderservice", NormalizedTextScanner.ExtractParentQualifier("OrderService.ProcessPayment"));
        Assert.Equal("invoiceaggregator", NormalizedTextScanner.ExtractParentQualifier("Company.App.Domain.InvoiceAggregator.CalculateTax(decimal rate)"));
        Assert.Null(NormalizedTextScanner.ExtractParentQualifier("CalculateTax"));
    }

    [Fact]
    public void SanitizesFencesLineEndingsAndDoubledXmlQuotes()
    {
        string markdown = "```csharp\r\npublic void DoWork()\r\n{\r\n    Console.WriteLine(42);\r\n}\r\n```";
        Assert.Equal("public void DoWork()\n{\n    Console.WriteLine(42);\n}", NormalizedTextScanner.SanitizeLlmSnippet(markdown));

        string xaml = "<ComboBox FontSize=\"\"11\"\" Height=\"\"26\"\" IsEnabled=\"\"{Binding CanSendPrompt}\"\" />";
        Assert.Equal("<ComboBox FontSize=\"11\" Height=\"26\" IsEnabled=\"{Binding CanSendPrompt}\" />", NormalizedTextScanner.SanitizeLlmSnippet(xaml));
    }

    [Fact]
    public void NormalizesLinesAndCompressesSignatureTokens()
    {
        Assert.Equal("public static void Main( string[] args )", NormalizedTextScanner.NormalizeLine("   public    static   void    Main( string[]  args )  "));
        Assert.Equal("public void run(int a,string b);", NormalizedTextScanner.NormalizeSignatureTokens("public void Run ( int a , string b ) ;"));
    }

    public static TheoryData<string, string[], string, int?, int?> AnchorCases() => new()
    {
        { "different indentation", ["class Service {", "    public execute(): void {", "        const x = 10;", "        doSomething(x);", "    }", "}"], "  const x = 10;\n  doSomething(x);", 2, 3 },
        { "CRLF document, LF anchor", ["function run() {\r", "    const ready = true;\r", "    return ready;\r", "}"], "const ready = true;\nreturn ready;", 1, 2 },
        { "blank line between anchor lines", ["function test() {", "    stepOne();", "", "    stepTwo();", "}"], "stepOne();\nstepTwo();", 1, 3 },
        { "missing anchor", ["function test() {", "    stepOne();", "}"], "const missing = 4;", null, null },
        {
            "anchor without the trailing open brace",
            ["namespace App;", "", "public class Worker", "{", "    public void ExecuteJob(int jobId)", "    {", "        LogJob(jobId);", "    }", "}"],
            "public void ExecuteJob(int jobId)", 4, null
        },
        { "one anchor line that is not in the document", ["void Run() {", "    stepOne();", "    stepTwo();", "}"], "stepOne();\nstepThree();\nstepTwo();", null, null },
        {
            "a compact anchor for attributes on several lines is not guessed (1.1.0 item 4)",
            ["<!-- Start block -->", "<Widget Height=\"100\"", "        Width=\"200\"", "        IsEnabled=\"True\"", "        Title=\"Test\">", "    <Child Tag=\"One\"/>", "    <Child Tag=\"Two\"/>", "</Widget>", "<!-- Other stuff -->"],
            "<!-- Start block -->\n<Widget Height=\"100\" IsEnabled=\"True\" Title=\"Test\" Width=\"200\">\n</Widget>", null, null
        },
    };

    [Theory]
    [MemberData(nameof(AnchorCases))]
    public void FindNormalizedAnchorRange(string name, string[] lines, string anchor, int? start, int? end)
    {
        var doc = Mock(string.Join('\n', lines));
        var match = NormalizedTextScanner.FindNormalizedAnchorRange(doc, anchor, 0, doc.LineCount - 1);
        if (start == null)
        {
            Assert.Null(match);
            return;
        }
        Assert.True(match != null, name);
        Assert.Equal(start, match!.StartPos.Line);
        Assert.Equal(0, match.StartPos.Character);
        if (end != null) Assert.Equal(end, match.EndPos.Line);
    }

    [Fact]
    public void ALooseMatchCountsEveryPlace()
    {
        var doc = Mock("function a() {\n    log(1); // a\n}\nfunction b() {\n    log(1); // b\n}");
        Assert.Equal(2, NormalizedTextScanner.FindNormalizedAnchorRange(doc, "log(1);")!.MatchCount); // refused by the caller, never the first
    }

    // anchorClosingLines.test.ts: one anchor line no longer matches exactly, so the token fallback matches the anchor; the
    // anchor's closing '}' must still be part of the range, or replacing the range leaves an extra '}' behind.
    private static readonly string[] ConvertLines =
    [
        "public object Convert(object? value)",
        "{",
        "    if (value is bool boolValue)",
        "    {",
        "        return boolValue ? Visibility.Collapsed : Visibility.Visible; // edited",
        "    }",
        "",
        "    return Visibility.Visible;",
        "}",
    ];

    private static readonly string ConvertAnchor = string.Join('\n', "if (value is bool boolValue)", "{", "    return boolValue ? Visibility.Collapsed : Visibility.Visible;", "}");

    [Fact]
    public void TakesTheAnchorsClosingBraceAfterTheLastMatchedLine()
    {
        var doc = Mock(string.Join('\n', ConvertLines));
        var span = NormalizedTextScanner.FindNormalizedAnchorRange(doc, ConvertAnchor, 0, ConvertLines.Length - 1);
        Assert.Equal((2, 5), (span!.StartPos.Line, span.EndPos.Line));
    }

    [Fact]
    public void DoesNotTakeAClosingLineTheAnchorDoesNotHave()
    {
        var doc = Mock(string.Join('\n', ConvertLines));
        string withoutBrace = string.Join('\n', ConvertAnchor.Split('\n').Take(3));
        var span = NormalizedTextScanner.FindNormalizedAnchorRange(doc, withoutBrace, 0, ConvertLines.Length - 1);
        Assert.Equal(4, span?.EndPos.Line);
    }

    [Fact]
    public void TakesSeveralClosingLinesInOrderAcrossBlankLines()
    {
        var doc = Mock(string.Join('\n', "call(a, () => {", "  run(x); // edited", "", "});", "}", "next();"));
        var span = NormalizedTextScanner.FindNormalizedAnchorRange(doc, "call(a, () => {\n  run(x);\n});\n}", 0, 5);
        Assert.Equal(4, span?.EndPos.Line);
        var partial = NormalizedTextScanner.FindNormalizedAnchorRange(doc, "call(a, () => {\n  run(x);\n});\n)", 0, 5);
        Assert.Equal(3, partial?.EndPos.Line);
    }

    [Theory]
    [InlineData("tabs vs spaces from auto-formatting", "\t\tconst result = true;\n\t\treturn result;", "    const result = true;\n    return result;", true)]
    [InlineData("CRLF vs LF", "line1\r\nline2", "line1\nline2", true)]
    [InlineData("extra or missing indentation", "        const x = 10;", "  const x = 10;", true)]
    [InlineData("different code tokens", "const value = 1;", "const value = 2;", false)]
    [InlineData("whitespace-only inputs", "   ", "   ", false)]
    [InlineData("empty inputs", "", "", false)]
    public void IsSemanticMatchComparesCodeTokensOnly(string name, string actual, string expected, bool match) =>
        Assert.True(TextMatcher.IsSemanticMatch(actual, expected) == match, name);
}
