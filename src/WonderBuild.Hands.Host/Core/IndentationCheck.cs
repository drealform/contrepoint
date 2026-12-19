using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace WonderBuild.Hands.Host.Core;

/// <summary>A pasted line whose code matches the expected line but whose indentation does not.</summary>
/// <param name="Line">0-based line within the change.</param>
public sealed record IndentMismatch(int Line, int ExpectedWidth, int ActualWidth, string ExpectedLine, string ActualLine);

/// <summary>One pasted line to re-indent: its index among the pasted text's lines, and the indentation the change gives it.</summary>
public sealed record IndentRepair(int PastedLine, string ExpectedIndent, int ActualIndentLength);

/// <summary>
/// What <c>locator/checkIndentation</c> answers: the first mismatched line (or null), the line its line 0 is (in the
/// paste, or in the saved file), and the pasted lines to re-indent (null when there is no mismatch, the code differs, or
/// the saved file was checked).
/// </summary>
public sealed record IndentationCheckResult(IndentMismatch? Mismatch, int FirstLine, IReadOnlyList<IndentRepair>? Repairs);

/// <summary>The indentation of a paste over an armed change against the armed text (core/indentationCheck.ts).</summary>
public static class IndentationCheck
{
    private static readonly Regex LineBreak = new("\r?\n|\r", RegexOptions.CultureInvariant);

    private static int IndentWidth(string line)
    {
        int width = 0;
        foreach (char ch in line)
        {
            if (ch == ' ') width += 1;
            else if (ch == '\t') width += 4;
            else break;
        }
        return width;
    }

    private static string[] SplitLines(string? text) => LineBreak.Split(text ?? "");

    private static List<string> Lines(string? text)
    {
        var result = new List<string>();
        foreach (string l in SplitLines(text)) result.Add(JsText.TrimEnd(l));
        while (result.Count > 0 && result[^1].Length == 0) result.RemoveAt(result.Count - 1);
        int leading = 0;
        while (leading < result.Count && result[leading].Length == 0) leading++;
        if (leading > 0) result.RemoveRange(0, leading);
        return result;
    }

    /// <summary>
    /// The first line of <paramref name="actual"/> whose code equals the expected line but whose leading whitespace is
    /// wider or narrower. Null when every line matches, or when the code itself differs (the user edited it). Line endings
    /// and trailing spaces are ignored; a tab counts as 4 columns, as the aligner counts it.
    /// </summary>
    public static IndentMismatch? FindIndentMismatch(string? actual, string? expected)
    {
        var a = Lines(actual);
        var e = Lines(expected);
        if (a.Count != e.Count) return null;
        for (int i = 0; i < e.Count; i++)
        {
            if (JsText.TrimStart(a[i]) != JsText.TrimStart(e[i])) return null;
        }
        for (int i = 0; i < e.Count; i++)
        {
            int expectedWidth = IndentWidth(e[i]);
            int actualWidth = IndentWidth(a[i]);
            if (expectedWidth != actualWidth) return new IndentMismatch(i, expectedWidth, actualWidth, e[i], a[i]);
        }
        return null;
    }

    /// <summary>The number of non-blank-edged lines the check compares; the saved document is read over this many lines.</summary>
    public static int ComparedLineCount(string? expected) => Lines(expected).Count;

    /// <summary>The leading blank lines <see cref="Lines"/> skips, so the saved document is read from the first compared line.</summary>
    public static int LeadingBlankLines(string? expected)
    {
        var all = SplitLines(expected);
        int n = 0;
        while (n < all.Length && JsText.IsBlank(all[n])) n++;
        return n;
    }

    /// <summary>
    /// The lines of <paramref name="pasted"/> to re-indent so they match <paramref name="expected"/>: empty when the
    /// indentation already matches, null when the code itself differs (the user's edit is never touched) or the line
    /// counts differ.
    /// </summary>
    public static List<IndentRepair>? IndentRepairs(string? pasted, string? expected)
    {
        var a = Lines(pasted);
        var e = Lines(expected);
        if (a.Count != e.Count) return null;
        for (int i = 0; i < a.Count; i++)
        {
            if (JsText.TrimStart(a[i]) != JsText.TrimStart(e[i])) return null;
        }
        var raw = SplitLines(pasted);
        int first = LeadingBlankLines(pasted);
        var repairs = new List<IndentRepair>();
        for (int i = 0; i < e.Count; i++)
        {
            string expectedIndent = e[i].Substring(0, e[i].Length - JsText.TrimStart(e[i]).Length);
            string actual = raw[first + i];
            int actualIndentLength = actual.Length - JsText.TrimStart(actual).Length;
            if (IndentWidth(expectedIndent) != IndentWidth(actual))
            {
                repairs.Add(new IndentRepair(first + i, expectedIndent, actualIndentLength));
            }
        }
        return repairs;
    }

    /// <summary>
    /// What a paste over the armed change inserts: the armed text when the clipboard holds the same code with other
    /// whitespace, null to paste the clipboard as it is (it is the armed text already, or something else the user chose).
    /// </summary>
    public static string? ArmedPasteText(string? clipboard, string armed)
    {
        if (string.IsNullOrEmpty(clipboard) || JsText.IsBlank(armed)) return null;
        static string Norm(string s) => s.Replace("\r\n", "\n").Replace('\r', '\n');
        if (Norm(clipboard) == Norm(armed)) return null;
        return JsText.RemoveSpaces(clipboard) == JsText.RemoveSpaces(armed) ? armed : null;
    }

    /// <summary>
    /// <c>locator/checkIndentation</c> for a paste: <paramref name="pasted"/>, the text the paste inserted, against the
    /// armed text. FirstLine is the pasted line the mismatch's line 0 is; Repairs the pasted lines to re-indent.
    /// </summary>
    public static IndentationCheckResult CheckPaste(string pasted, string expected)
    {
        var mismatch = FindIndentMismatch(pasted, expected);
        return new IndentationCheckResult(mismatch, LeadingBlankLines(pasted), mismatch != null ? IndentRepairs(pasted, expected) : null);
    }

    /// <summary>
    /// <c>locator/checkIndentation</c> for a saved file: the lines <paramref name="document"/> holds from the line the
    /// paste started on, against the armed text. FirstLine is the file line of the mismatch's line 0; no mismatch when
    /// the file is shorter.
    /// </summary>
    public static IndentationCheckResult CheckSaved(string document, int startLine, string expected)
    {
        if (startLine < 0) throw new ArgumentOutOfRangeException(nameof(startLine), "Missing or invalid required parameter: 'startLine'");
        // In long: a start line near int.MaxValue must read as past the end of the file, not wrap to a negative line.
        long first = (long)startLine + LeadingBlankLines(expected);
        int count = ComparedLineCount(expected);
        var lines = SplitLines(document);
        int firstLine = (int)Math.Min(first, int.MaxValue);
        if (count == 0 || first + count > lines.Length) return new IndentationCheckResult(null, firstLine, null);
        return new IndentationCheckResult(FindIndentMismatch(string.Join('\n', lines, firstLine, count), expected), firstLine, null);
    }
}
