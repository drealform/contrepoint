using System.Linq;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.Segments;
using WonderBuild.Presentation.Services;
using Xunit;

namespace WonderBuild.Presentation.Tests.Segments;

public sealed class ResponseTextSegmenterTests
{
    private readonly DummyClipboardService _clipboard = new();
    private readonly CodeHighlightingService _highlighter = new();

    [Theory]
    [InlineData(null)]
    [InlineData("\r\n\t")]
    public void Segment_NullOrWhitespace_ReturnsEmptyList(string? input)
    {
        var segments = ResponseTextSegmenter.Segment(input, _clipboard, _highlighter);
        Assert.Empty(segments);
    }

    [Fact]
    public void Segment_PureProseMarkdown_ReturnsSingleTextSegment()
    {
        const string markdown = "This is a simple architectural review.\nIt spans multiple lines.";
        var segments = ResponseTextSegmenter.Segment(markdown, _clipboard, _highlighter);

        Assert.Single(segments);
        var textSegment = Assert.IsType<ResponseTextSegment>(segments[0]);
        Assert.Contains("This is a simple architectural review.", textSegment.Markdown);
        Assert.Contains("It spans multiple lines.", textSegment.Markdown);
    }

    [Theory]
    [InlineData("```csharp\nConsole.WriteLine(\"Hello\");\n```", "csharp", "C#", "Console.WriteLine")]
    [InlineData("~~~json\n{\n  \"key\": \"value\"\n}\n~~~", "json", "JSON", "\"key\": \"value\"")]
    [InlineData("```csharp title=\"Calc.cs\" {1-5}\nint Add(int a, int b) => a + b;\n```", "csharp", "C#", "int Add")]
    public void Segment_CodeFenceStyles_ExtractsLanguageBadgeAndCode(
        string markdown, string expectedLang, string expectedBadge, string expectedSnippet)
    {
        var segments = ResponseTextSegmenter.Segment(markdown, _clipboard, _highlighter);

        Assert.Single(segments);
        var codeSegment = Assert.IsType<ResponseCodeSegment>(segments[0]);
        Assert.Equal(expectedLang, codeSegment.Language);
        Assert.Equal(expectedBadge, codeSegment.LanguageBadge);
        Assert.Contains(expectedSnippet, codeSegment.Code);
    }

    [Fact]
    public void Segment_UnclosedCodeFence_ExtractsCodeSegmentGracefully()
    {
        const string markdown = "Some text before\n```python\ndef run():\n    print(42)";
        var segments = ResponseTextSegmenter.Segment(markdown, _clipboard, _highlighter);

        Assert.Equal(2, segments.Count);
        Assert.IsType<ResponseTextSegment>(segments[0]);
        var code = Assert.IsType<ResponseCodeSegment>(segments[1]);
        Assert.Equal("python", code.Language);
        Assert.Equal("PYTHON", code.LanguageBadge);
        Assert.Contains("print(42)", code.Code);
    }

    [Fact]
    public void Segment_MultipleAlternatingCodeBlocks_PreservesOrderAndBadge()
    {
        const string markdown =
            "```bash\ndotnet test\n```\nNext run PowerShell:\n```powershell\nGet-ChildItem\n```";

        var segments = ResponseTextSegmenter.Segment(markdown, _clipboard, _highlighter);

        Assert.Equal(3, segments.Count);
        var bash = Assert.IsType<ResponseCodeSegment>(segments[0]);
        Assert.Equal("bash", bash.Language);

        var prose = Assert.IsType<ResponseTextSegment>(segments[1]);
        Assert.Equal("Next run PowerShell:", prose.Markdown);

        var pwsh = Assert.IsType<ResponseCodeSegment>(segments[2]);
        Assert.Equal("powershell", pwsh.Language);
    }

    [Theory]
    [InlineData("Para 1\n\nPara 2\n```cs\nvar x = 1;\nvar y = 2;\n```")]
    [InlineData("Para 1\r\n\r\nPara 2\r\n```cs\r\nvar x = 1;\r\nvar y = 2;\r\n```")]
    [InlineData("Para 1\r\rPara 2\r```cs\rvar x = 1;\rvar y = 2;\r```")]
    public void Segment_NormalizesLineEndingsToLfOnly(string markdown)
    {
        var segments = ResponseTextSegmenter.Segment(markdown, _clipboard, _highlighter);

        Assert.Equal(2, segments.Count);
        var prose = Assert.IsType<ResponseTextSegment>(segments[0]);
        Assert.Equal("Para 1\n\nPara 2", prose.Markdown);
        Assert.DoesNotContain('\r', prose.Markdown);

        var code = Assert.IsType<ResponseCodeSegment>(segments[1]);
        Assert.Equal("var x = 1;\nvar y = 2;", code.Code);
        Assert.DoesNotContain('\r', code.Code);
    }

    [Fact]
    public void ResponseTextSegment_NormalizesLineEndingsToLfOnlyOnConstructAndUpdate()
    {
        var segment = new ResponseTextSegment("Line 1\r\n\r\nLine 2");
        Assert.Equal("Line 1\n\nLine 2", segment.Markdown);
        Assert.DoesNotContain('\r', segment.Content);

        segment.Markdown = "Updated 1\rUpdated 2\r\nLine 3";
        Assert.Equal("Updated 1\nUpdated 2\nLine 3", segment.Markdown);
        Assert.DoesNotContain('\r', segment.Content);
    }
}
