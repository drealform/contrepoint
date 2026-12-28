using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace WonderBuild.Presentation.Segments;

public enum MarkdownAlignment
{
    Left,
    Center,
    Right
}

/// <summary>A table's cells as plain text; the first row is the header. Drawn as aligned columns in the code font.</summary>
public sealed class MarkdownTable
{
    private const int NarrowestColumn = 8;
    private const string Separator = " │ ";

    private readonly IReadOnlyList<IReadOnlyList<string>> _rows;
    private readonly IReadOnlyList<MarkdownAlignment> _alignments;

    public MarkdownTable(IReadOnlyList<IReadOnlyList<string>> rows, IReadOnlyList<MarkdownAlignment> alignments)
    {
        _rows = rows;
        _alignments = alignments;
    }

    public IReadOnlyList<IReadOnlyList<string>> Rows => _rows;

    /// <summary>The table with each row on one line, for a view that scrolls sideways.</summary>
    public string ToText() => string.Join("\n", ToLines(ColumnWidths(), (text, _) => [text]));

    /// <summary>
    /// The table's lines at most <paramref name="maxWidth"/> columns wide, long cells wrapped with
    /// <paramref name="wrap"/>; null when it has too many columns for that.
    /// </summary>
    public IReadOnlyList<string>? ToLines(int maxWidth, Func<string, int, IEnumerable<string>> wrap)
    {
        int[] widths = ColumnWidths();
        int excess = widths.Sum() + (Separator.Length * (widths.Length - 1)) - maxWidth;
        for (; excess > 0; excess--)
        {
            int widest = Array.IndexOf(widths, widths.Max());
            if (widths[widest] <= NarrowestColumn) return null;
            widths[widest]--;
        }
        return ToLines(widths, wrap);
    }

    private int[] ColumnWidths()
    {
        var widths = new int[_rows.Max(row => row.Count)];
        foreach (var row in _rows)
        {
            for (int i = 0; i < row.Count; i++) widths[i] = Math.Max(widths[i], TextColumns.Width(row[i]));
        }
        return widths;
    }

    private List<string> ToLines(int[] widths, Func<string, int, IEnumerable<string>> wrap)
    {
        var lines = new List<string>();
        for (int r = 0; r < _rows.Count; r++)
        {
            var cells = widths.Select((width, i) => i < _rows[r].Count ? wrap(_rows[r][i], width).ToList() : []).ToList();
            int height = Math.Max(1, cells.Max(cell => cell.Count));
            for (int h = 0; h < height; h++)
            {
                lines.Add(string.Join(Separator, cells.Select((cell, i) => Align(h < cell.Count ? cell[h] : string.Empty, widths[i], i))).TrimEnd());
            }
            if (r == 0) lines.Add(string.Join("─┼─", widths.Select(width => new string('─', width))));
        }
        return lines;
    }

    private string Align(string text, int width, int column)
    {
        int free = Math.Max(0, width - TextColumns.Width(text));
        int before = (column < _alignments.Count ? _alignments[column] : MarkdownAlignment.Left) switch
        {
            MarkdownAlignment.Right => free,
            MarkdownAlignment.Center => free / 2,
            _ => 0
        };
        return new StringBuilder().Append(' ', before).Append(text).Append(' ', free - before).ToString();
    }
}
