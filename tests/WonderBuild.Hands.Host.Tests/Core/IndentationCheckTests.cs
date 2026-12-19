using WonderBuild.Hands.Host.Core;

namespace WonderBuild.Hands.Host.Tests.Core;

/// <summary>indentationCheck.test.ts, ported.</summary>
public sealed class IndentationCheckTests
{
    private static readonly string Expected = string.Join('\n', "    /// <summary>", "    /// Gets the name.", "    /// </summary>");

    [Fact]
    public void APasteWithTheChangesIndentationHasNoMismatchWhateverItsLineEndingsAndTrailingSpaces() =>
        Assert.Null(IndentationCheck.FindIndentMismatch(Expected.Replace("\n", "\r\n") + "  \r\n", Expected));

    [Fact]
    public void AFirstLineThatLostItsIndentIsNamedWithBothWidths()
    {
        string pasted = string.Join('\n', "/// <summary>", "    /// Gets the name.", "    /// </summary>");
        var m = IndentationCheck.FindIndentMismatch(pasted, Expected);
        Assert.NotNull(m);
        Assert.Equal(0, m.Line);
        Assert.Equal(4, m.ExpectedWidth);
        Assert.Equal(0, m.ActualWidth);
        Assert.Equal("/// <summary>", m.ActualLine);
    }

    [Fact]
    public void ATabCountsAsFourColumns() =>
        Assert.Null(IndentationCheck.FindIndentMismatch(System.Text.RegularExpressions.Regex.Replace(Expected, "^ {4}", "\t", System.Text.RegularExpressions.RegexOptions.Multiline), Expected));

    [Fact]
    public void ChangedCodeIsTheUsersEditNotALostIndent()
    {
        string edited = string.Join('\n', "/// <summary>", "    /// Gets the other name.", "    /// </summary>");
        Assert.Null(IndentationCheck.FindIndentMismatch(edited, Expected));
    }

    [Fact]
    public void ADifferentNumberOfLinesIsNotCompared() =>
        Assert.Null(IndentationCheck.FindIndentMismatch(string.Join('\n', "    /// <summary>", "    /// </summary>"), Expected));

    [Fact]
    public void TheSavedDocumentIsReadFromTheFirstNonBlankLineOverTheComparedLines()
    {
        string payload = "\n\n" + Expected + "\n\n";
        Assert.Equal(2, IndentationCheck.LeadingBlankLines(payload));
        Assert.Equal(3, IndentationCheck.ComparedLineCount(payload));
    }

    [Fact]
    public void IndentRepairsListsOnlyTheLinesWhoseIndentationDiffers()
    {
        string pasted = string.Join('\n', "", "/// <summary>", "    /// Gets the name.", "  /// </summary>");
        Assert.Equal(
            [new IndentRepair(1, "    ", 0), new IndentRepair(3, "    ", 2)],
            IndentationCheck.IndentRepairs(pasted, Expected));
    }

    [Fact]
    public void IndentRepairsIsEmptyForACorrectPasteAndNullWhenTheCodeDiffers()
    {
        Assert.Empty(IndentationCheck.IndentRepairs(Expected, Expected)!);
        Assert.Null(IndentationCheck.IndentRepairs(string.Join('\n', "/// <summary>", "    /// Other.", "    /// </summary>"), Expected));
    }

    [Fact]
    public void ArmedPasteTextTheSameCodeWithOtherWhitespacePastesAsTheArmedText()
    {
        string raw = string.Join('\n', "/// <summary>", "    /// Gets the name.", "    /// </summary>");
        Assert.Equal(Expected, IndentationCheck.ArmedPasteText(raw, Expected));
    }

    [Fact]
    public void ArmedPasteTextTheArmedTextItselfOrOtherTextPastesAsItIs()
    {
        Assert.Null(IndentationCheck.ArmedPasteText(Expected.Replace("\n", "\r\n"), Expected));
        Assert.Null(IndentationCheck.ArmedPasteText("something the user copied", Expected));
        Assert.Null(IndentationCheck.ArmedPasteText(null, Expected));
        Assert.Null(IndentationCheck.ArmedPasteText("x", "   "));
    }

    [Fact]
    public void CheckSavedReadsTheFileFromTheLineThePasteStartedOn()
    {
        string file = string.Join("\r\n", "class C", "{", "/// <summary>", "    /// Gets the name.", "    /// </summary>", "}");
        var result = IndentationCheck.CheckSaved(file, 2, "\n" + Expected);
        Assert.Equal(3, result.FirstLine);
        Assert.Null(result.Mismatch);
        var shifted = IndentationCheck.CheckSaved(file, 1, "\n" + Expected);
        Assert.Equal(0, shifted.Mismatch?.Line);
        Assert.Null(IndentationCheck.CheckSaved(file, 5, Expected).Mismatch);
    }

    /// <summary>
    /// The TypeScript core refused it with "Missing or invalid required parameter: 'startLine'" (read from it before it
    /// was removed). Not in the oracle fixture: the C# exception's message adds
    /// " (Parameter 'startLine')".
    /// </summary>
    [Fact]
    public void CheckSavedRefusesANegativeStartLineWithTheCoresMessage()
    {
        var error = Assert.Throws<ArgumentOutOfRangeException>(() => IndentationCheck.CheckSaved("x", -1, "x"));
        Assert.StartsWith("Missing or invalid required parameter: 'startLine'", error.Message);
    }
}
