using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace WonderBuild.Presentation.Segments;

/// <summary>
/// Reads an answer's Markdown for all three apps: headings, bold, italic, inline code, links, lists, task boxes, quotes,
/// dividers, tables and code. Everything else (pictures, HTML, footnotes, math) stays as it was written. An answer that
/// arrives in parts is read with one reader, part after part.
/// </summary>
public sealed partial class MarkdownReader
{
    private readonly List<(int Indent, int MarkerLength)> _items = [];
    private readonly List<string> _heldBack = [];
    private string? _fence;
    private bool _hasGap;
    private bool _hasBlocks;

    public static IReadOnlyList<MarkdownBlock> ReadAll(string? text) => new MarkdownReader().Read(text ?? string.Empty, isEnd: true);

    /// <summary>One line's bold, italic, code and links, for text that is no whole answer.</summary>
    public static IReadOnlyList<MarkdownRun> ReadLine(string line) => MarkdownInline.Read(line);

    /// <summary>What Read aloud says: the words without the signs, a table row by row.</summary>
    public static string ToSpokenText(string? text)
    {
        var spoken = new StringBuilder();
        foreach (var block in ReadAll(text))
        {
            string line = block.Kind switch
            {
                MarkdownBlockKind.Divider or MarkdownBlockKind.Fence => string.Empty,
                MarkdownBlockKind.Code => block.Text,
                MarkdownBlockKind.Table => string.Join("\n", block.Table!.Rows.Select(row => string.Join(", ", row.Where(cell => cell.Length > 0)) + ".")),
                _ => (block.Marker.Length > 0 && char.IsDigit(block.Marker[0]) ? block.Marker.Split(' ')[0] + " " : string.Empty)
                    + string.Concat(block.Runs.Where(run => !run.Style.HasFlag(MarkdownStyle.Address) || !run.Text.StartsWith(" (", StringComparison.Ordinal)).Select(run => run.Text))
            };
            if (line.Length == 0) continue;
            if (spoken.Length > 0) spoken.Append(block.HasGapBefore ? "\n\n" : "\n");
            spoken.Append(line);
        }
        return spoken.ToString();
    }

    /// <summary>
    /// The blocks of the next whole lines. Unless <paramref name="isEnd"/>, lines that may still become a table, or grow
    /// one, are held back for the next call: its columns are known only once all its rows are.
    /// </summary>
    public IReadOnlyList<MarkdownBlock> Read(string text, bool isEnd)
    {
        var lines = new List<string>(_heldBack);
        _heldBack.Clear();
        if (text.Length > 0)
        {
            lines.AddRange(text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'));
            if (lines[^1].Length == 0) lines.RemoveAt(lines.Count - 1);
        }

        var blocks = new List<MarkdownBlock>();
        for (int i = 0; i < lines.Count; i++)
        {
            string line = lines[i];
            string trimmed = line.Trim();
            if (_fence != null)
            {
                if (trimmed.StartsWith(_fence, StringComparison.Ordinal))
                {
                    _fence = null;
                    Add(blocks, new MarkdownBlock(MarkdownBlockKind.Fence, [], Text: line));
                }
                else if (blocks is [.., { Kind: MarkdownBlockKind.Code } code]) blocks[^1] = code with { Text = code.Text + "\n" + line };
                else Add(blocks, new MarkdownBlock(MarkdownBlockKind.Code, [], Text: line));
                continue;
            }
            if (trimmed.Length == 0)
            {
                _hasGap = _hasBlocks;
                continue;
            }
            if (trimmed.StartsWith("```", StringComparison.Ordinal) || trimmed.StartsWith("~~~", StringComparison.Ordinal))
            {
                _fence = trimmed[..3];
                Add(blocks, new MarkdownBlock(MarkdownBlockKind.Fence, [], Text: line));
                continue;
            }

            line = line.Replace("\t", "    ").TrimEnd();
            if (Heading().Match(line) is { Success: true } heading)
            {
                _items.Clear();
                Add(blocks, new MarkdownBlock(MarkdownBlockKind.Heading, MarkdownInline.Read(heading.Groups[2].Value), heading.Groups[1].Length));
            }
            else if (Divider().IsMatch(line)) Add(blocks, new MarkdownBlock(MarkdownBlockKind.Divider, []));
            else if (Item().Match(line) is { Success: true } item) AddItem(blocks, item);
            else if (Quote().Match(line) is { Success: true } quote)
            {
                AddOrContinue(blocks, new MarkdownBlock(MarkdownBlockKind.Quote, MarkdownInline.Read(quote.Groups[2].Value.Trim()), quote.Groups[1].Value.Count(c => c == '>') - 1));
            }
            else if (line.Contains('|') && !isEnd && i == lines.Count - 1) _heldBack.Add(lines[i]);
            else if (line.Contains('|') && i + 1 < lines.Count && Alignments(lines[i + 1]) is { } alignments && Cells(line).Count == alignments.Count)
            {
                int end = i + 2;
                while (end < lines.Count && lines[end].Contains('|')) end++;
                if (end == lines.Count && !isEnd)
                {
                    _heldBack.AddRange(lines.Skip(i));
                    break;
                }
                var rows = new List<IReadOnlyList<string>> { Cells(line) };
                rows.AddRange(lines.Skip(i + 2).Take(end - i - 2).Select(Cells));
                Add(blocks, new MarkdownBlock(MarkdownBlockKind.Table, [], Text: string.Join("\n", lines.Skip(i).Take(end - i)), Table: new MarkdownTable(rows, alignments)));
                i = end - 1;
            }
            else AddText(blocks, line);
        }
        return blocks;
    }

    private void Add(List<MarkdownBlock> blocks, MarkdownBlock block)
    {
        blocks.Add(block with { HasGapBefore = _hasGap });
        _hasGap = false;
        _hasBlocks = true;
    }

    /// <summary>A line right under one like it belongs to the same block.</summary>
    private void AddOrContinue(List<MarkdownBlock> blocks, MarkdownBlock block)
    {
        if (!_hasGap && blocks.Count > 0 && blocks[^1] is var last && last.Kind == block.Kind && last.Level == block.Level)
        {
            blocks[^1] = last with { Runs = [.. last.Runs, new MarkdownRun("\n"), .. block.Runs] };
        }
        else Add(blocks, block);
    }

    private void AddItem(List<MarkdownBlock> blocks, Match item)
    {
        // Two more spaces than the item above nest it; one is a slip.
        int indent = item.Groups[1].Length;
        while (_items.Count > 0 && _items[^1].Indent > indent - 2) _items.RemoveAt(_items.Count - 1);

        string marker = item.Groups[2].Value is "-" or "*" ? "•" : item.Groups[2].Value;
        string text = item.Groups[3].Value;
        if (TaskBox().Match(text) is { Success: true } box)
        {
            string sign = box.Groups[1].Value == " " ? "☐" : "☑";
            marker = marker == "•" ? sign : marker + " " + sign;
            text = box.Groups[2].Value;
        }
        _items.Add((indent, marker.Length));
        Add(blocks, new MarkdownBlock(MarkdownBlockKind.Item, MarkdownInline.Read(text), _items.Count - 1, marker));
    }

    private void AddText(List<MarkdownBlock> blocks, string line)
    {
        int indent = line.Length - line.TrimStart().Length;
        int level = _items.Count(item => item.Indent <= indent - 2) - 1;
        if (level >= 0)
        {
            AddOrContinue(blocks, new MarkdownBlock(MarkdownBlockKind.Item, MarkdownInline.Read(line.Trim()), level, new string(' ', _items[level].MarkerLength)));
            return;
        }
        _items.Clear();
        AddOrContinue(blocks, new MarkdownBlock(MarkdownBlockKind.Text, MarkdownInline.Read(line)));
    }

    /// <summary>The columns' alignments when <paramref name="line"/> is the |---|:-:| line under a table's header.</summary>
    private static List<MarkdownAlignment>? Alignments(string line)
    {
        if (!line.Contains('|') || !line.Contains('-')) return null;
        var alignments = new List<MarkdownAlignment>();
        foreach (string cell in RawCells(line))
        {
            if (!TableRule().IsMatch(cell)) return null;
            alignments.Add(cell[^1] != ':' ? MarkdownAlignment.Left : cell[0] == ':' ? MarkdownAlignment.Center : MarkdownAlignment.Right);
        }
        return alignments;
    }

    private static List<string> Cells(string line) =>
        RawCells(line).Select(cell => string.Concat(MarkdownInline.Read(cell).Select(run => run.Text))).ToList();

    /// <summary>A row's cells. A pipe inside `code` or written \| belongs to its cell.</summary>
    private static List<string> RawCells(string line)
    {
        string row = line.Trim();
        var cells = new List<string>();
        var cell = new StringBuilder();
        for (int i = row.StartsWith('|') ? 1 : 0; i < row.Length; i++)
        {
            if (row[i] == '\\' && i + 1 < row.Length && row[i + 1] == '|')
            {
                cell.Append('|');
                i++;
            }
            else if (row[i] == '`')
            {
                int ticks = 1;
                while (i + ticks < row.Length && row[i + ticks] == '`') ticks++;
                int end = MarkdownInline.EndOfCode(row, i, ticks);
                if (end < 0) end = i + ticks;
                cell.Append(row[i..end].Replace("\\|", "|"));
                i = end - 1;
            }
            else if (row[i] == '|')
            {
                cells.Add(cell.ToString().Trim());
                cell.Clear();
            }
            else cell.Append(row[i]);
        }
        if (!string.IsNullOrWhiteSpace(cell.ToString()) || !row.EndsWith('|')) cells.Add(cell.ToString().Trim());
        return cells;
    }

    [GeneratedRegex(@"^ {0,3}(#{1,6}) +(\S.*)$")]
    private static partial Regex Heading();

    [GeneratedRegex(@"^ {0,3}(-{3,}|\*{3,}|_{3,})$")]
    private static partial Regex Divider();

    [GeneratedRegex(@"^( *)([-*]|\d{1,9}[.)]) +(\S.*)$")]
    private static partial Regex Item();

    [GeneratedRegex(@"^\[([ xX])\] +(\S.*)$")]
    private static partial Regex TaskBox();

    // A space after each >: >>> x = 1 is a Python prompt.
    [GeneratedRegex(@"^ {0,3}((?:> )*>)( .*)?$")]
    private static partial Regex Quote();

    [GeneratedRegex(@"^:?-+:?$")]
    private static partial Regex TableRule();
}
