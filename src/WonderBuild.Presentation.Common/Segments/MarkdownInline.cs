using System;
using System.Collections.Generic;
using System.Text;

namespace WonderBuild.Presentation.Segments;

/// <summary>
/// Bold, italic, inline code and links in one line. Stricter than Markdown: an answer about code is full of stars that
/// mean something else (2 ** 3, **kwargs, src/**/*.cs), so a star counts only in a pair that hugs its words, and
/// whatever isn't surely Markdown stays as it was written.
/// </summary>
internal static class MarkdownInline
{
    private const string BeforeOpening = "([{<\"'“‘«„—–-:;,/>|!?…";
    private const string AfterOpening = "`\"'“‘«([{<#$@&~_+-";
    private const string NeverBeforeClosing = "/\\([{*";

    public static IReadOnlyList<MarkdownRun> Read(string line)
    {
        var runs = new List<MarkdownRun>();
        Read(line, MarkdownStyle.None, runs);
        return runs;
    }

    private static void Read(string text, MarkdownStyle style, List<MarkdownRun> runs)
    {
        var plain = new StringBuilder();
        void Add(string part, MarkdownStyle partStyle)
        {
            if (plain.Length > 0) runs.Add(new MarkdownRun(plain.ToString(), style));
            plain.Clear();
            if (part.Length > 0) runs.Add(new MarkdownRun(part, partStyle));
        }

        for (int i = 0; i < text.Length;)
        {
            char c = text[i];
            if (c == '`')
            {
                int ticks = CountOf(text, i);
                int end = EndOfCode(text, i, ticks);
                if (end < 0)
                {
                    plain.Append(c, ticks);
                    i += ticks;
                    continue;
                }
                Add(CodeText(text[(i + ticks)..(end - ticks)]), style | MarkdownStyle.Code);
                i = end;
            }
            else if (c == '*')
            {
                int stars = CountOf(text, i);
                int closing = stars <= 3 && CanOpen(text, i, stars) ? ClosingStars(text, i + stars, stars) : -1;
                if (closing < 0)
                {
                    plain.Append(c, stars);
                    i += stars;
                    continue;
                }
                Add(string.Empty, style);
                var inner = stars switch { 1 => MarkdownStyle.Italic, 2 => MarkdownStyle.Bold, _ => MarkdownStyle.Bold | MarkdownStyle.Italic };
                Read(text[(i + stars)..closing], style | inner, runs);
                i = closing + stars;
            }
            else if (c == '[' && TryReadLink(text, i, out string label, out string address, out int linkEnd))
            {
                Add(string.Empty, style);
                if (label != address)
                {
                    Read(label, style, runs);
                    runs.Add(new MarkdownRun(" (" + address + ")", style | MarkdownStyle.Address));
                }
                else runs.Add(new MarkdownRun(address, style | MarkdownStyle.Address));
                i = linkEnd;
            }
            else if (c == '\\' && i + 1 < text.Length && text[i + 1] is '*' or '`')
            {
                plain.Append(text, i, 2);
                i += 2;
            }
            else
            {
                plain.Append(c);
                i++;
            }
        }
        Add(string.Empty, style);
    }

    /// <summary>How often the character at <paramref name="start"/> repeats from there.</summary>
    private static int CountOf(string text, int start)
    {
        int end = start;
        while (end < text.Length && text[end] == text[start]) end++;
        return end - start;
    }

    /// <summary>The index after the closing backticks, or -1 when the code isn't closed on this line.</summary>
    internal static int EndOfCode(string text, int start, int ticks)
    {
        for (int i = start + ticks; i < text.Length; i++)
        {
            if (text[i] != '`') continue;
            int count = CountOf(text, i);
            if (count == ticks) return i + ticks;
            i += count - 1;
        }
        return -1;
    }

    // `` `a` `` has a space on both sides only to keep the backticks apart.
    private static string CodeText(string code) =>
        code.Length > 2 && code[0] == ' ' && code[^1] == ' ' && code.Contains('`') ? code[1..^1] : code;

    private static int ClosingStars(string text, int start, int stars)
    {
        for (int i = start; i < text.Length;)
        {
            if (text[i] == '`')
            {
                int ticks = CountOf(text, i);
                int end = EndOfCode(text, i, ticks);
                i = end < 0 ? i + ticks : end;
            }
            else if (text[i] == '\\') i += 2;
            else if (text[i] == '*')
            {
                int count = CountOf(text, i);
                if (count == stars && i > start)
                {
                    if (CanClose(text, i, stars)) return i;
                    // Another one opens first: this one is a lone star (**kwargs), the next may be a pair.
                    if (CanOpen(text, i, stars)) return -1;
                }
                i += count;
            }
            else i++;
        }
        return -1;
    }

    private static bool CanOpen(string text, int start, int stars)
    {
        if (start > 0 && !char.IsWhiteSpace(text[start - 1]) && !IsUnspaced(text[start - 1]) && !BeforeOpening.Contains(text[start - 1])) return false;
        int after = start + stars;
        if (after >= text.Length) return false;
        char next = text[after];
        // **.NET** is bold, *.cs is a file pattern.
        if (next == '.') return stars > 1 && after + 1 < text.Length && char.IsLetter(text[after + 1]);
        return char.IsLetterOrDigit(next) || next > 0x2000 || AfterOpening.Contains(next);
    }

    private static bool CanClose(string text, int start, int stars)
    {
        char last = text[start - 1];
        if (char.IsWhiteSpace(last) || NeverBeforeClosing.Contains(last)) return false;
        int after = start + stars;
        return after >= text.Length || IsUnspaced(text[after]) || !char.IsLetterOrDigit(text[after]);
    }

    /// <summary>Chinese, Japanese and the like put no spaces between words, so a star may stand right at one.</summary>
    private static bool IsUnspaced(char c) => c is >= '\u2E80' and <= '\uD7FF' or >= '\uF900' and <= '\uFAFF' or >= '\uFF00' and <= '\uFFEF';

    // Only with something like an address behind it: handlers[i](x) is code, and ![…](…) is a picture.
    private static bool TryReadLink(string text, int start, out string label, out string address, out int end)
    {
        label = address = string.Empty;
        end = 0;
        if (start > 0 && (char.IsLetterOrDigit(text[start - 1]) || text[start - 1] is '!' or ']' or ')' or '_')) return false;
        int close = EndOfBrackets(text, start, '[', ']');
        if (close <= start + 1 || close + 1 >= text.Length || text[close + 1] != '(') return false;
        int last = EndOfBrackets(text, close + 1, '(', ')');
        if (last < 0) return false;
        address = text[(close + 2)..last];
        if (address.AsSpan().ContainsAny(" \t") || address.AsSpan().IndexOfAny("/.#:") < 0) return false;
        label = text[(start + 1)..close];
        end = last + 1;
        return true;
    }

    private static int EndOfBrackets(string text, int start, char opening, char closing)
    {
        int depth = 0;
        for (int i = start; i < text.Length; i++)
        {
            if (text[i] == opening) depth++;
            else if (text[i] == closing && --depth == 0) return i;
        }
        return -1;
    }
}
