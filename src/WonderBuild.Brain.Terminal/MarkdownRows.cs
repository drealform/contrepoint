using WonderBuild.Presentation.Segments;

namespace WonderBuild.Brain.Terminal;

/// <summary>An answer's Markdown as rows of the terminal.</summary>
public static class MarkdownRows
{
    private const string CodeColor = "\x1b[38;5;110m";
    private const string Italic = "\x1b[3m";

    /// <summary>The rows of <paramref name="block"/>, prose at most <paramref name="width"/> columns wide.</summary>
    public static IEnumerable<string> Of(MarkdownBlock block, int width)
    {
        if (block.HasGapBefore) yield return string.Empty;
        foreach (string row in Rows(block, width)) yield return row;
    }

    private static IEnumerable<string> Rows(MarkdownBlock block, int width)
    {
        switch (block.Kind)
        {
            case MarkdownBlockKind.Fence:
                return [Term.Paint(Term.Dim, block.Text)];
            case MarkdownBlockKind.Code:
                return block.Text.Split('\n').Select(line => Term.Paint(CodeColor, line));
            case MarkdownBlockKind.Divider:
                return [Term.Paint(Term.Dim, new string('─', Math.Min(40, width)))];
            case MarkdownBlockKind.Table:
                // Too narrow for its columns: as it was written.
                return block.Table!.ToLines(width, Term.WrapWords) ?? block.Text.Split('\n').SelectMany(line => Term.WrapWords(line, width));
            case MarkdownBlockKind.Heading:
                return Prose(block.Runs, Term.Bold, string.Empty, string.Empty, width);
            case MarkdownBlockKind.Quote:
                string bar = string.Concat(Enumerable.Repeat(Term.Paint(Term.Dim, "│") + " ", block.Level + 1));
                return Prose(block.Runs, Term.Dim, bar, bar, width);
            case MarkdownBlockKind.Item:
                string indent = new(' ', block.Level * 3);
                string marker = block.Marker + " ";
                return Prose(block.Runs, string.Empty, indent + marker, indent + new string(' ', Term.Width(marker)), width);
            default:
                return Prose(block.Runs, string.Empty, string.Empty, string.Empty, width);
        }
    }

    // Wrapped between words, the rows after the first under the text of the first.
    internal static IEnumerable<string> Prose(IReadOnlyList<MarkdownRun> runs, string color, string first, string next, int width)
    {
        string text = string.Concat(runs.Select(run => Paint(run, color)));
        string start = first;
        foreach (string row in Term.WrapWords(text, Math.Max(10, width - Term.Width(first))))
        {
            yield return start + row;
            start = next;
        }
    }

    // Each word carries its own colour, so a row can start anywhere in a run.
    private static string Paint(MarkdownRun run, string color)
    {
        if (run.Style.HasFlag(MarkdownStyle.Bold)) color += Term.Bold;
        if (run.Style.HasFlag(MarkdownStyle.Italic)) color += Italic;
        if (run.Style.HasFlag(MarkdownStyle.Code)) color += Term.Accent;
        if (run.Style.HasFlag(MarkdownStyle.Address)) color += Term.Dim;
        return color.Length == 0
            ? run.Text
            : string.Join('\n', run.Text.Split('\n').Select(line => string.Join(' ', line.Split(' ').Select(word => word.Length == 0 ? word : Term.Paint(color, word)))));
    }
}
