using System.Text.RegularExpressions;
using WonderBuild.Presentation.Services.Audio;

namespace WonderBuild.Presentation.Tests;

public sealed class SpeechTextSplitterTests
{
    private const string Sentence = "The narrator reports when a text cannot be read, and the app shows why. "; // 72 characters

    private static string Sentences(int count) => string.Concat(Enumerable.Repeat(Sentence, count)).Trim();

    [Fact]
    public void ALongText_StartsWithShortParts_ThatEndWithASentence()
    {
        var parts = SpeechTextSplitter.Split(Sentences(100));

        Assert.InRange(parts[0].Length, 40, 100);
        Assert.InRange(parts[1].Length, 120, 300);
        Assert.InRange(parts[2].Length, 320, 800);
        Assert.InRange(parts[3].Length, 800, 2000);
        Assert.All(parts, part => Assert.EndsWith("the app shows why.", part));
    }

    [Theory]
    [InlineData("")]
    [InlineData(" Then it is done, and that is all there is to say.")] // a scrap would be left after a short part
    public void AShortText_IsReadAsOne(string more) =>
        Assert.Equal(Sentences(1) + more, Assert.Single(SpeechTextSplitter.Split(Sentences(1) + more)));

    [Fact]
    public void NoWordIsLostOrCut()
    {
        string text = string.Join("\n\n", Enumerable.Range(1, 60).Select(i =>
            $"Heading {i}\n1. Open src/Core/File{i}.cs, e.g. in VS Code.\n2. " + Sentences(i % 7) + " Version 1.1." + i + " costs $4.50; that is all"));

        var parts = SpeechTextSplitter.Split(text);

        Assert.True(parts.Count > 3);
        Assert.All(parts, part => Assert.InRange(part.Length, 1, SpeechTextSplitter.MaxLength));
        Assert.Equal(Words(text), Words(string.Join(" ", parts)));
    }

    [Fact]
    public void ALongFirstSentence_IsReadToItsEnd()
    {
        string first = "This one goes on " + string.Concat(Enumerable.Repeat("and on, past the length, ", 6)) + "until here."; // about 180
        var parts = SpeechTextSplitter.Split(first + " " + Sentences(20));

        Assert.Equal(first, parts[0]);
    }

    [Fact]
    public void ASentenceTooLongForTheFirstPart_IsNotCutBetweenTwoWords()
    {
        string first = string.Concat(Enumerable.Repeat("words without any sign go on here ", 14)) + "until the end."; // about 490

        Assert.Equal(first, SpeechTextSplitter.Split(first + " " + Sentences(20))[0]);
    }

    [Fact]
    public void AWrappedSentence_IsNotCutWhereItsLineEnds()
    {
        string first = "The fix adds an event to the class that reads aloud, the one with the name\nNarrator, and shows why it is silent.";

        Assert.Equal(first, SpeechTextSplitter.Split(first + " " + Sentences(20))[0]);
    }

    [Fact]
    public void ASentenceLongerThanAnyFirstPart_IsCutAtACommaNotBetweenTwoWords()
    {
        string endless = string.Concat(Enumerable.Repeat("words without a stop go on here, ", 60));

        Assert.All(SpeechTextSplitter.Split(endless).SkipLast(1), part => Assert.EndsWith("here,", part));
    }

    [Theory]
    // The end of a paragraph or a line is a longer pause than the full stops before it.
    [InlineData(".\n\nThen ", "")]
    [InlineData(".\nThen ", "")]
    [InlineData(".\n2. Run ", "")] // before the number, never between it and its item
    // No sentence ends here, so the part ends at the sentence before.
    [InlineData(" see e.g. Core and ", "before")]
    [InlineData(" by J. Smith and ", "before")]
    [InlineData(" version 1.1.2 and ", "before")]
    [InlineData(" wrapped\nat a width and ", "before")]
    [InlineData("\n2. Run ", "before")]
    public void ThePartEnds_WhereAReaderPauses(string next, string where)
    {
        string before = Sentences(2) + " It ends here";
        string text = before + next + string.Concat(Enumerable.Repeat("more of the words that follow ", 40)) + ". " + Sentences(10);

        Assert.Equal(where == "before" ? Sentences(2) : before + ".", SpeechTextSplitter.Split(text, 300)[0]);
    }

    [Fact]
    public void AHeading_IsReadWithItsOwnSection()
    {
        var parts = SpeechTextSplitter.Split(Sentences(2) + "\n\nPrivacy and trust\n\n" + Sentences(30), 300);

        Assert.Equal(Sentences(2), parts[0]);
        Assert.StartsWith("Privacy and trust\n\nThe narrator", parts[1]);
    }

    [Fact]
    public void AListWithoutFullStops_IsCutBetweenItsItems()
    {
        var items = Enumerable.Range(1, 60).Select(i => $"Item {i} of the list, with a few words").ToArray();

        Assert.All(SpeechTextSplitter.Split(string.Join("\n", items)), part => Assert.All(part.Split('\n'), line => Assert.Contains(line, items)));
    }

    [Fact]
    public void AVeryShortFirstLine_IsReadWithWhatFollows()
    {
        var parts = SpeechTextSplitter.Split("Done.\n\n" + Sentences(30));

        Assert.StartsWith("Done.\n\nThe narrator", parts[0]);
    }

    [Fact]
    public void AWordLongerThanAPart_IsStillReadInParts()
    {
        var parts = SpeechTextSplitter.Split("Data: " + new string('x', 4500));

        Assert.All(parts, part => Assert.InRange(part.Length, 1, SpeechTextSplitter.MaxLength));
        Assert.Equal(4500, parts.Sum(part => part.Count(c => c == 'x')));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(" \r\n ")]
    public void NothingToRead_HasNoParts(string? text) => Assert.Empty(SpeechTextSplitter.Split(text));

    [Fact]
    public void AGivenLength_IsNeverPassed()
    {
        var parts = SpeechTextSplitter.Split("First sentence here. Second sentence here!\r\n\r\nThird paragraph with more text.", 30);

        Assert.Equal(new[] { "First sentence here.", "Second sentence here!", "Third paragraph with more", "text." }, parts);
    }

    private static string[] Words(string text) => Regex.Split(text.Trim(), @"\s+");
}
