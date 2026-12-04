using WonderBuild.Core.Llm.PromptCache;

namespace WonderBuild.Core.Tests.Llm;

public sealed class RunContextSectionsTests
{
    private static string Block(string header, string body) => $"{header}\n{body}\n{new string('=', 20)}";

    [Fact]
    public void Split_SeparatesOutlinesAndInventoryFromFilesAndExcerpts()
    {
        string runContext = string.Join("\n\n",
            Block(RunContextSections.Phase1SymbolOutlineHeader, "[src/A.cs]\n  class A"),
            Block(RunContextSections.FileInventoryHeader, "src: A.cs"),
            Block(RunContextSections.RequisitionedFilesHeader, "[File: src/A.cs]\nclass A { }"),
            Block(RunContextSections.UsageExcerptsHeader, "[File: src/B.cs | lines 1-3]\nnew A();"));

        var (structure, sourceCode) = RunContextSections.Split(runContext);

        Assert.Contains("class A\n", structure + "\n");
        Assert.Contains("src: A.cs", structure);
        Assert.DoesNotContain("class A { }", structure);
        Assert.Contains("class A { }", sourceCode);
        Assert.Contains("new A();", sourceCode);
        Assert.DoesNotContain(RunContextSections.FileInventoryHeader, sourceCode);
    }

    [Fact]
    public void Split_TreatsUnheadedEditorContextAsSourceCode()
    {
        string runContext = Block(RunContextSections.Phase1SymbolOutlineHeader, "[src/A.cs]\n  class A")
            + "\n\nFile: src/A.cs\nFull File Content:\n```\nclass A { }\n```";

        var (structure, sourceCode) = RunContextSections.Split(runContext);

        Assert.DoesNotContain("Full File Content", structure);
        Assert.StartsWith("File: src/A.cs", sourceCode);
    }

    [Fact]
    public void Split_KeepsEveryLine()
    {
        string runContext = Block(RunContextSections.Phase0SymbolOutlineHeader, "x")
            + "\n\nloose text\n\n" + Block(RunContextSections.RequisitionedFilesHeader, "y");

        var (structure, sourceCode) = RunContextSections.Split(runContext);

        int nonBlank(string s) => s.Split('\n').Count(l => l.Trim().Length > 0);
        Assert.Equal(nonBlank(runContext), nonBlank(structure) + nonBlank(sourceCode));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("   ")]
    public void Split_EmptyInput_ReturnsEmptyParts(string? runContext)
    {
        Assert.Equal((string.Empty, string.Empty), RunContextSections.Split(runContext));
    }
}
