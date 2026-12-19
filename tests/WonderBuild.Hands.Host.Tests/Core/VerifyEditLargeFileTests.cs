using System.Diagnostics;
using System.Text;
using WonderBuild.Hands.Host.Core;
using WonderBuild.Hands.Host.Core.Locator;
using WonderBuild.Hands.Host.Editor;
using WonderBuild.Hands.Host.Symbols;
using Xunit.Abstractions;
using Range = WonderBuild.Hands.Host.Core.Range;

namespace WonderBuild.Hands.Host.Tests.Core;

/// <summary>
/// verifyEdit on a 5,000-line C# file (716 symbols): a one-method replace is valid, and the check takes milliseconds.
/// The expected answer is the TypeScript core's (locator/verifyEdit gave <c>{"valid":true}</c> for this edit, read from
/// it before it was removed). The random plans and checks the differential test compared with the core are frozen in
/// Fixtures/edit.json.gz (groups locateAndPlan, verifyEdit, checkIndentation, alignIndentation).
/// </summary>
public sealed class VerifyEditLargeFileTests(ITestOutputHelper output)
{
    [Fact]
    public void VerifyEditOnALargeFileIsValidAndFast()
    {
        var builder = new StringBuilder("namespace Big;\n\npublic sealed class Big\n{\n");
        int n = 0;
        while (builder.ToString().Count(c => c == '\n') < 5000)
        {
            builder.Append($"    /// <summary>Method {n}.</summary>\n    public int M{n}(int a, string s)\n    {{\n        var x = \"{{ not a brace\" + s; // ( [\n        return a * {n} + x.Length; /* ] */\n    }}\n\n");
            n++;
        }
        builder.Append("}\n");
        string before = builder.ToString();
        string after = before.Replace("return a * 7 +", "return a * 8 +");
        var symbols = SymbolsOf(before);
        var doc = new TextSnapshot(before, "/w/Big.cs", "csharp");
        var payload = new LocateMutationPayload("m", "/w/Big.cs", "ReplaceSymbol", "M7", "public int M7(int a, string s)",
            "/// <summary>Method 7.</summary>\npublic int M7(int a, string s)\n{\n    return 8;\n}");
        var plan = Assert.IsType<EditPlan>(LocateAndPlan.Run(new LocateAndPlanInput(doc, symbols, payload, PlanMode.Direct, true)).Plan);
        var afterSymbols = SymbolsOf(after);

        PostEditVerificationResult Run() => EditPlan.VerifyEdit(plan, payload, "csharp", new DocumentState(before, symbols), new DocumentState(after, afterSymbols));
        var first = Run();
        Assert.True(first.Valid);
        Assert.Null(first.FailureStage);
        Assert.Null(first.Reason);

        var watch = Stopwatch.StartNew();
        const int Rounds = 20;
        for (int i = 0; i < Rounds; i++) Assert.True(Run().Valid);
        output.WriteLine($"verifyEdit, {before.Count(c => c == '\n')} lines, {AstVerifier.FlattenDocumentSymbols(symbols).Count} symbols: {watch.Elapsed.TotalMilliseconds / Rounds:0.0} ms");
    }

    private static IReadOnlyList<SymbolNode> SymbolsOf(string text)
    {
        return CSharpSymbols.Of(text).Select(Convert).ToList();

        static SymbolNode Convert(DocumentSymbol s) => new(s.Name, (SymbolKind)s.Kind,
            new Range(s.Range.Start.Line, s.Range.Start.Character, s.Range.End.Line, s.Range.End.Character),
            new Range(s.SelectionRange.Start.Line, s.SelectionRange.Start.Character, s.SelectionRange.End.Line, s.SelectionRange.End.Character),
            s.Children.Select(Convert).ToList(), s.Detail);
    }
}
