using System;
using System.Collections.Generic;
using System.Linq;

namespace WonderBuild.Presentation.Architecture.Graph;

/// <summary>One fact of a card's tooltip: "Size" → "2 files · 140 lines".</summary>
public sealed record ArchToolTipFact(string Label, string Value);

/// <summary>
/// A card's tooltip, laid out the same in both shells: the title (with what kind of card it is beside it), what it is or
/// does, a few facts as label / value rows, and how to use it. WPF draws it with a DataTemplate; Godot builds it as the
/// card's custom tooltip. <see cref="ToString"/> is the plain text (read aloud, accessibility, and the Godot tooltip
/// text that makes Godot ask for the custom one).
/// </summary>
public sealed record ArchCardToolTip(
    string Title,
    string? Kind = null,
    string? Summary = null,
    IReadOnlyList<ArchToolTipFact>? Facts = null,
    string? Hint = null)
{
    /// <summary>The widest the tooltip gets before its text wraps, in pixels at the default font size.</summary>
    public const double MaxWidth = 380;

    public IReadOnlyList<ArchToolTipFact> SafeFacts => Facts ?? Array.Empty<ArchToolTipFact>();
    public bool HasKind => !string.IsNullOrWhiteSpace(Kind);
    public bool HasSummary => !string.IsNullOrWhiteSpace(Summary);
    public bool HasFacts => SafeFacts.Count > 0;
    public bool HasHint => !string.IsNullOrWhiteSpace(Hint);

    /// <summary>Facts with an empty value left out, so callers can list optional ones inline.</summary>
    public static IReadOnlyList<ArchToolTipFact> FactsOf(params (string Label, string? Value)[] facts) =>
        facts.Where(f => !string.IsNullOrWhiteSpace(f.Value)).Select(f => new ArchToolTipFact(f.Label, f.Value!)).ToList();

    public override string ToString() => string.Join("\n", new[]
    {
        HasKind ? $"{Title} ({Kind})" : Title,
        HasSummary ? Summary : null
    }.Concat(SafeFacts.Select(f => $"{f.Label}: {f.Value}")).Append(HasHint ? Hint : null).OfType<string>());
}
