using WonderBuild.Core.Llm;
using WonderBuild.Core.Orchestration.Schemas;

namespace WonderBuild.Core.Orchestration.Tests.Llm;

public sealed class StrayQuoteRepairTests
{
    // A real Phase 2 answer: the anchor copies C# test code with its quotes unescaped, including "...}, x" after a string.
    private const string Response = """
{"target_id":"c3","code":"","anchor":"    [InlineData("int a = 1;", 1)]\n    var lines = result.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None);\n    Assert.StartsWith("0001 | ", lines[0]);\n    }"}
""";

    [Fact]
    public void UnescapedQuotesInCode_FollowedByBraceAndComma_StillParseWithTheExactAnchor()
    {
        bool ok = JsonExtraction.TryDeserializeBalancedJson(Response, OrchestrationJsonContext.Default.MutationCodeResult,
            r => string.IsNullOrEmpty(r.TargetId) ? 0 : 1, out var parsed, out var error);

        Assert.True(ok, error);
        Assert.Equal("c3", parsed!.TargetId);
        Assert.Contains("new[] { \"\r\n\", \"\n\" }, StringSplitOptions.None);", parsed.SearchAnchor);
        Assert.EndsWith("lines[0]);\n    }", parsed.SearchAnchor);
    }
}
