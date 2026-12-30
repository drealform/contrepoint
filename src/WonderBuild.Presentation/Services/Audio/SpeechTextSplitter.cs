using System;
using System.Collections.Generic;

namespace WonderBuild.Presentation.Services.Audio;

/// <summary>
/// Splits a text into the parts it is read in. The first ones are short, so reading starts soon: a part plays only once
/// all its audio is there. Every part is spoken on its own, so its last words fall like the end of a sentence: a part
/// ends where a reader would pause (a paragraph, a line, a sentence), at a comma only when a sentence is very long, and
/// never inside a word that is not longer than a whole part.
/// </summary>
public static class SpeechTextSplitter
{
    /// <summary>The longest part; speech services take about twice this in one request.</summary>
    public const int MaxLength = 2000;

    /// <param name="Target">The length to stay under when there is a good place to end.</param>
    /// <param name="Limit">How far to look past the target for the end of a sentence.</param>
    private readonly record struct PartSize(int Target, int Limit)
    {
        /// <summary>Shorter parts end before the next one's audio is there, and are heard as a gap.</summary>
        public int Minimum => Target * 2 / 5;
    }

    // The first part is what the listener waits for: Phonon needs about a second for 100 characters on a laptop.
    // INVARIANT: each target is at most three times the one before, so a part can usually be made while that one plays by a
    // service three times faster than the reading. 100 characters are read in about 6 seconds.
    private static readonly PartSize[] FirstParts = [new(100, 350), new(300, 600), new(800, 1200)];

    /// <summary>
    /// How natural a pause is after a character, weakest first. An <see cref="OpenLine"/> ends without a full stop: a list
    /// item, but it can also be a wrapped line whose sentence goes on with a name, so a sentence's end is looked for first.
    /// </summary>
    private enum Pause { None, Word, Comma, Clause, OpenLine, Sentence, Line, Paragraph }

    private const int LongestHeading = 100;

    // Followed by a capital or a number too ("e.g. Core", "vs. 3"), so the next word alone does not tell.
    private static readonly HashSet<string> Abbreviations = new(StringComparer.OrdinalIgnoreCase)
    {
        "e.g", "i.e", "vs", "cf", "mr", "mrs", "ms", "dr", "prof", "st", "no", "nr", "fig", "sec", "approx", "incl", "resp", "ca"
    };

    /// <summary>The parts <paramref name="text"/> is read in, the first ones short.</summary>
    public static IReadOnlyList<string> Split(string? text) => Split(text, FirstParts, MaxLength);

    /// <summary>Parts of at most <paramref name="maxLength"/> characters, without shorter first ones.</summary>
    internal static IReadOnlyList<string> Split(string? text, int maxLength) => Split(text, [], maxLength);

    private static List<string> Split(string? text, PartSize[] firstParts, int maxLength)
    {
        var parts = new List<string>();
        string rest = (text ?? string.Empty).Replace("\r\n", "\n").Replace('\r', '\n').Trim();
        int step = 0;
        while (rest.Length > 0)
        {
            bool isLastSize = step >= firstParts.Length;
            var size = isLastSize ? new PartSize(maxLength, maxLength) : firstParts[step];
            step++;

            // A little more than a short part is read as one, rather than leaving a scrap for the next.
            if (rest.Length <= (isLastSize ? size.Limit : size.Target + size.Minimum))
            {
                parts.Add(rest);
                break;
            }

            int cut = FindCut(rest, size);
            if (cut == 0)
            {
                if (!isLastSize) continue; // no good place for a short part here: the next size looks further
                cut = LastResort(rest, size.Limit);
            }
            parts.Add(rest[..cut].TrimEnd());
            rest = rest[cut..].TrimStart();
        }
        return parts;
    }

    /// <summary>Where to end a part of this size: the number of characters in it, or 0 when no place is good enough.</summary>
    private static int FindCut(string text, PartSize size)
    {
        int minimum = size.Minimum;
        int early = 0, past = 0;
        int best = 0;
        var bestPause = Pause.None;
        for (int length = Math.Max(1, minimum / 3); length <= size.Limit; length++)
        {
            var pause = PauseAfter(text, length);
            if (pause == Pause.None) continue;
            bool endsSentence = pause >= Pause.Sentence;

            if (length < minimum)
            {
                if (endsSentence) early = length;
            }
            else if (length <= size.Target)
            {
                if (pause >= bestPause) (best, bestPause) = (length, pause); // of equal pauses, the later one
            }
            else if (endsSentence)
            {
                past = length;
                break;
            }
        }

        // The end of a sentence wherever there is one, even in a longer or a shorter part than asked for.
        if (bestPause >= Pause.Sentence) return best;
        if (past > 0) return past;
        if (early > 0) return early;
        // Between two words only when no longer part is left to try.
        return bestPause >= Pause.Comma || size.Limit == size.Target ? best : 0;
    }

    /// <summary>For a word (a path, encoded data) too long for any part: before it, else inside it.</summary>
    private static int LastResort(string text, int limit)
    {
        for (int length = limit; length > 0; length--)
        {
            if (char.IsWhiteSpace(text[length])) return length;
        }
        return char.IsLowSurrogate(text[limit]) && limit > 1 ? limit - 1 : limit;
    }

    /// <summary>The pause a reader makes after the first <paramref name="length"/> characters of <paramref name="text"/>.</summary>
    private static Pause PauseAfter(string text, int length)
    {
        char last = text[length - 1];
        if (char.IsWhiteSpace(last)) return Pause.None; // counted where the words before it end
        if (length >= text.Length) return Pause.Paragraph;
        if (last is '。' or '！' or '？') return Pause.Sentence; // no space follows these
        if (!char.IsWhiteSpace(text[length])) return Pause.None;

        int lines = 0;
        int next = length;
        for (; next < text.Length && char.IsWhiteSpace(text[next]); next++)
        {
            if (text[next] == '\n') lines++;
        }
        if (next >= text.Length) return Pause.Paragraph;

        int end = length - 1;
        while (end > 0 && text[end] is '"' or '\'' or ')' or ']' or '”' or '’' or '»') end--;
        bool goesOn = char.IsLower(text[next]);
        bool stops = text[end] is '!' or '?' or '…' || (text[end] == '.' && EndsSentence(text, end));

        // A heading is read with what it is about, not at the end of what came before it.
        if (lines > 1) return stops ? Pause.Paragraph : IsHeading(text, length) ? Pause.Clause : Pause.Sentence;
        // A text wrapped at a fixed width goes on in small letters; a list item does not.
        if (lines == 1 && !goesOn) return stops ? Pause.Line : Pause.OpenLine;
        if (stops && !goesOn) return Pause.Sentence;
        return text[end] switch
        {
            ';' or ':' or '—' or '–' => Pause.Clause,
            ',' => Pause.Comma,
            _ => Pause.Word
        };
    }

    /// <summary>Whether the line that ends at <paramref name="length"/> stands alone and is short, as a heading does.</summary>
    private static bool IsHeading(string text, int length)
    {
        int start = text.LastIndexOf('\n', length - 1) + 1;
        return length - start <= LongestHeading && (start == 0 || (start >= 2 && text[start - 2] == '\n'));
    }

    /// <summary>Whether the full stop at <paramref name="stop"/> is one, and not an abbreviation's, an initial's or a list number's.</summary>
    private static bool EndsSentence(string text, int stop)
    {
        int start = stop;
        while (start > 0 && !char.IsWhiteSpace(text[start - 1])) start--;
        string word = text[start..stop].TrimStart('(', '[', '"', '\'', '“', '‘');
        if (word.Length == 0 || Abbreviations.Contains(word)) return false;
        if (word.Length == 1 && char.IsUpper(word[0]) && word[0] != 'I') return false; // "J. Smith"

        bool startsLine = start == 0 || text[start - 1] == '\n';
        return !(startsLine && word.Length <= 3 && IsNumber(word)); // "2. Run the tests"
    }

    private static bool IsNumber(string word)
    {
        foreach (char c in word)
        {
            if (!char.IsAsciiDigit(c)) return false;
        }
        return true;
    }
}
