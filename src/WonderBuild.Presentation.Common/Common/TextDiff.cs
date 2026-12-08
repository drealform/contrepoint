using System;
using System.Collections.Generic;
using System.Linq;

namespace WonderBuild.Presentation.Common;

/// <summary>What a line of a side-by-side diff is.</summary>
public enum DiffLineKind
{
    /// <summary>The same on both sides (indentation aside).</summary>
    Same,

    /// <summary>Only in Before: the line goes.</summary>
    Removed,

    /// <summary>Only in After: the line is new.</summary>
    Added,

    /// <summary>In both, with changed words (<see cref="DiffLine.Changes"/>).</summary>
    Changed,

    /// <summary>An empty row that keeps the two sides aligned where the other side has a line.</summary>
    Filler
}

/// <summary>A changed range of a line: <see cref="Start"/> and <see cref="Length"/> in characters.</summary>
public readonly record struct DiffSpan(int Start, int Length);

/// <summary>One row of one side. <see cref="Changes"/> holds the changed words of a <see cref="DiffLineKind.Changed"/> line.</summary>
public sealed record DiffLine(string Text, DiffLineKind Kind, IReadOnlyList<DiffSpan> Changes)
{
    public static DiffLine Filler { get; } = new(string.Empty, DiffLineKind.Filler, Array.Empty<DiffSpan>());
}

/// <summary>Before and After, row for row: both lists have the same length, so row i of one sits beside row i of the other.</summary>
public sealed record SideBySideDiff(IReadOnlyList<DiffLine> Before, IReadOnlyList<DiffLine> After)
{
    public bool HasChanges => Before.Any(l => l.Kind != DiffLineKind.Same) || After.Any(l => l.Kind != DiffLineKind.Same);

    /// <summary>One side's text, a line per row (fillers empty), as a view shows it.</summary>
    public static string TextOf(IReadOnlyList<DiffLine> side) => string.Join("\n", side.Select(l => l.Text));
}

/// <summary>
/// A diff tool's comparison of two pieces of code: lines first (equal when equal but for indentation), then, within a
/// line that changed, its words. Changed lines of one stretch are paired in order; the rest are removed or added, with
/// filler rows on the other side.
/// </summary>
public static class TextDiff
{
    // Beyond these sizes the comparison would cost too much: every line counts as changed, or a line as changed whole.
    private const long MaxLineCells = 4_000_000;
    private const long MaxTokenCells = 250_000;

    public static SideBySideDiff Compare(string? before, string? after)
    {
        var left = SplitLines(before);
        var right = SplitLines(after);
        var rowsLeft = new List<DiffLine>();
        var rowsRight = new List<DiffLine>();

        var removed = new List<string>();
        var added = new List<string>();
        foreach (var (kind, line) in LineOps(left, right))
        {
            if (kind == Op.Equal)
            {
                Flush(removed, added, rowsLeft, rowsRight);
                rowsLeft.Add(new DiffLine(line.Left!, DiffLineKind.Same, Array.Empty<DiffSpan>()));
                rowsRight.Add(new DiffLine(line.Right!, DiffLineKind.Same, Array.Empty<DiffSpan>()));
            }
            else if (kind == Op.Delete) removed.Add(line.Left!);
            else added.Add(line.Right!);
        }
        Flush(removed, added, rowsLeft, rowsRight);
        return new SideBySideDiff(rowsLeft, rowsRight);
    }

    private enum Op { Equal, Delete, Insert }

    private static List<string> SplitLines(string? text)
    {
        if (string.IsNullOrEmpty(text)) return new List<string>();
        var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n').ToList();
        while (lines.Count > 0 && lines[^1].Trim().Length == 0) lines.RemoveAt(lines.Count - 1);
        return lines;
    }

    private static IEnumerable<(Op Kind, (string? Left, string? Right) Line)> LineOps(List<string> left, List<string> right)
    {
        if ((long)left.Count * right.Count > MaxLineCells)
        {
            foreach (var l in left) yield return (Op.Delete, (l, null));
            foreach (var r in right) yield return (Op.Insert, (null, r));
            yield break;
        }

        var a = left.Select(l => l.Trim()).ToArray();
        var b = right.Select(r => r.Trim()).ToArray();
        foreach (var (kind, i, j) in Lcs(a, b, string.Equals))
        {
            yield return (kind, (i >= 0 ? left[i] : null, j >= 0 ? right[j] : null));
        }
    }

    /// <summary>The edit script of a longest common subsequence: Equal (i, j), Delete (i, -1), Insert (-1, j), in order.</summary>
    private static List<(Op Kind, int I, int J)> Lcs<T>(T[] a, T[] b, Func<T, T, bool> equal)
    {
        int n = a.Length, m = b.Length;
        var length = new int[n + 1, m + 1];
        for (int i = n - 1; i >= 0; i--)
        {
            for (int j = m - 1; j >= 0; j--)
            {
                length[i, j] = equal(a[i], b[j]) ? length[i + 1, j + 1] + 1 : Math.Max(length[i + 1, j], length[i, j + 1]);
            }
        }

        var ops = new List<(Op, int, int)>(n + m);
        int x = 0, y = 0;
        while (x < n && y < m)
        {
            if (equal(a[x], b[y])) ops.Add((Op.Equal, x++, y++));
            else if (length[x + 1, y] >= length[x, y + 1]) ops.Add((Op.Delete, x++, -1));
            else ops.Add((Op.Insert, -1, y++));
        }
        while (x < n) ops.Add((Op.Delete, x++, -1));
        while (y < m) ops.Add((Op.Insert, -1, y++));
        return ops;
    }

    /// <summary>One stretch of changed lines: pairs side by side with their changed words, the rest beside fillers.</summary>
    private static void Flush(List<string> removed, List<string> added, List<DiffLine> left, List<DiffLine> right)
    {
        int pairs = Math.Min(removed.Count, added.Count);
        for (int k = 0; k < pairs; k++)
        {
            var (before, after) = ChangedWords(removed[k], added[k]);
            bool changed = before.Count > 0 || after.Count > 0;
            left.Add(new DiffLine(removed[k], changed ? DiffLineKind.Changed : DiffLineKind.Same, before));
            right.Add(new DiffLine(added[k], changed ? DiffLineKind.Changed : DiffLineKind.Same, after));
        }
        for (int k = pairs; k < removed.Count; k++)
        {
            left.Add(new DiffLine(removed[k], DiffLineKind.Removed, Array.Empty<DiffSpan>()));
            right.Add(DiffLine.Filler);
        }
        for (int k = pairs; k < added.Count; k++)
        {
            left.Add(DiffLine.Filler);
            right.Add(new DiffLine(added[k], DiffLineKind.Added, Array.Empty<DiffSpan>()));
        }
        removed.Clear();
        added.Clear();
    }

    /// <summary>The words that differ between two lines, on each side; whitespace never counts as a change.</summary>
    private static (List<DiffSpan> Before, List<DiffSpan> After) ChangedWords(string before, string after)
    {
        var a = Tokenize(before);
        var b = Tokenize(after);
        if ((long)a.Count * b.Count > MaxTokenCells) return (WholeLine(before), WholeLine(after));

        var beforeSpans = new List<DiffSpan>();
        var afterSpans = new List<DiffSpan>();
        foreach (var (kind, i, j) in Lcs(a.ToArray(), b.ToArray(), SameToken))
        {
            if (kind == Op.Delete && !a[i].IsSpace) Add(beforeSpans, a[i], before);
            else if (kind == Op.Insert && !b[j].IsSpace) Add(afterSpans, b[j], after);
        }
        return (beforeSpans, afterSpans);
    }

    private readonly record struct Token(int Start, int Length, string Text, bool IsSpace);

    private static bool SameToken(Token x, Token y) => x.IsSpace ? y.IsSpace : !y.IsSpace && x.Text == y.Text;

    /// <summary>Words (letters, digits, _), runs of whitespace, and every other character on its own.</summary>
    private static List<Token> Tokenize(string line)
    {
        var tokens = new List<Token>();
        int i = 0;
        while (i < line.Length)
        {
            int start = i;
            char c = line[i];
            if (char.IsWhiteSpace(c))
            {
                while (i < line.Length && char.IsWhiteSpace(line[i])) i++;
                tokens.Add(new Token(start, i - start, line[start..i], true));
            }
            else if (char.IsLetterOrDigit(c) || c == '_')
            {
                while (i < line.Length && (char.IsLetterOrDigit(line[i]) || line[i] == '_')) i++;
                tokens.Add(new Token(start, i - start, line[start..i], false));
            }
            else
            {
                i++;
                tokens.Add(new Token(start, 1, line[start..i], false));
            }
        }
        return tokens;
    }

    /// <summary>Adds a changed token, joined to the span before it when only whitespace lies between them.</summary>
    private static void Add(List<DiffSpan> spans, Token token, string line)
    {
        if (spans.Count > 0)
        {
            var last = spans[^1];
            int end = last.Start + last.Length;
            if (end <= token.Start && line.AsSpan(end, token.Start - end).IsWhiteSpace())
            {
                spans[^1] = new DiffSpan(last.Start, token.Start + token.Length - last.Start);
                return;
            }
        }
        spans.Add(new DiffSpan(token.Start, token.Length));
    }

    private static List<DiffSpan> WholeLine(string line)
    {
        int start = line.Length - line.TrimStart().Length;
        int length = line.Trim().Length;
        return length == 0 ? new List<DiffSpan>() : new List<DiffSpan> { new(start, length) };
    }
}
