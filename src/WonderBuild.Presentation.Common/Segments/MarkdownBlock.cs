using System;
using System.Collections.Generic;
using System.Linq;

namespace WonderBuild.Presentation.Segments;

public enum MarkdownBlockKind
{
    Text,
    Heading,
    /// <summary>A list item, or (with spaces as its marker) a further paragraph of one.</summary>
    Item,
    Quote,
    Divider,
    Table,
    Code,
    /// <summary>A ``` line. Only a view that prints line by line shows it.</summary>
    Fence
}

[Flags]
public enum MarkdownStyle
{
    None = 0,
    Bold = 1,
    Italic = 2,
    Code = 4,
    /// <summary>A link's address, shown after its text: it comes from a model, so nothing opens it.</summary>
    Address = 8
}

/// <summary>A piece of text in one style. A line break inside a block is a "\n" in the text.</summary>
public sealed record MarkdownRun(string Text, MarkdownStyle Style = MarkdownStyle.None);

/// <summary>One drawn part of an answer, as <see cref="MarkdownReader"/> read it.</summary>
/// <param name="Level">A heading's 1–6; how deep a list item or a quote is nested, from 0.</param>
/// <param name="Marker">What stands before a list item: "•", "2.", "☐" or "☑".</param>
/// <param name="Text">Code, a fence and a table as they were written; empty for the others.</param>
/// <param name="HasGapBefore">There was an empty line before it.</param>
public sealed record MarkdownBlock(
    MarkdownBlockKind Kind,
    IReadOnlyList<MarkdownRun> Runs,
    int Level = 0,
    string Marker = "",
    string Text = "",
    bool HasGapBefore = false,
    MarkdownTable? Table = null)
{
    /// <summary>Draws the same as <paramref name="other"/>, so a view that shows it can keep it while an answer streams.</summary>
    public bool IsSameAs(MarkdownBlock other) =>
        Kind == other.Kind && Level == other.Level && Marker == other.Marker && Text == other.Text
        && HasGapBefore == other.HasGapBefore && Runs.SequenceEqual(other.Runs);
}
