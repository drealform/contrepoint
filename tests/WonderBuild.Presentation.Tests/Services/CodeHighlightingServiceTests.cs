using WonderBuild.Presentation.Services;

namespace WonderBuild.Presentation.Tests.Services;

public sealed class CodeHighlightingServiceTests
{
    private readonly CodeHighlightingService _service = new();

    [Theory]
    [InlineData("")]
    public void Tokenize_NullOrEmptyCode_ReturnsEmptyList(string? code)
    {
        var tokens = _service.Tokenize(code!, "csharp");
        Assert.Empty(tokens);
    }

    [Theory]
    [InlineData("public sealed class Calculator { }", "csharp", "public")]
    [InlineData("const handleRun = async () => {};", "typescript", "const")]
    [InlineData("namespace MySpace;", "", "namespace")]
    public void Tokenize_KnownLanguages_ProducesTokenForKeyword(string code, string language, string expectedText)
    {
        var tokens = _service.Tokenize(code, language);

        Assert.NotEmpty(tokens);
        Assert.Contains(tokens, t => t.Text == expectedText);
    }

    [Theory]
    [InlineData("def execute_plan(): pass", "unknown_custom_lang", "Plain Text")]
    public void Tokenize_UnknownLanguage_FallsBackToPlainTextScope(string code, string language, string expectedScopeName)
    {
        var tokens = _service.Tokenize(code, language);

        Assert.NotEmpty(tokens);
        Assert.Contains(tokens, t => t.ScopeName == expectedScopeName);
    }
}
