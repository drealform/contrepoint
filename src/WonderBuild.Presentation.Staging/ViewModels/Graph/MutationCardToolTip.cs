using System;
using System.Collections.Generic;
using System.Linq;

namespace WonderBuild.Presentation.Staging.ViewModels.Graph;

/// <summary>One fact of a change card's tooltip: "File" → "src/App/Foo.cs".</summary>
public sealed record MutationToolTipFact(string Label, string Value);

/// <summary>The first lines of a piece of code in a change card's tooltip: its heading, the lines, and how many are left out.</summary>
public sealed record MutationToolTipCode(string Heading, string Lines, string? More)
{
    public bool HasMore => !string.IsNullOrEmpty(More);
}

/// <summary>
/// A change card's hover summary, laid out the same in both shells: the target with its action beside it, a few facts
/// (file, kind, complexity, status, order, one line per need), the first lines of the anchor and of the new code, and a hint. WPF draws it
/// with a DataTemplate (MutationNodeTemplates.xaml); Godot builds it as the card's custom tooltip. <see cref="ToString"/>
/// is the plain text (accessibility, and the Godot tooltip text that makes Godot ask for the custom one).
/// </summary>
public sealed record MutationCardToolTip(
    string Title,
    string Action,
    IReadOnlyList<MutationToolTipFact> Facts,
    MutationToolTipCode? Anchor,
    MutationToolTipCode? Code,
    string? Hint)
{
    /// <summary>The widest the tooltip gets before its text wraps, in pixels at the default font size.</summary>
    public const double MaxWidth = 460;

    private const int PreviewLines = 2;
    private const int PreviewLineChars = 80;

    public bool HasFacts => Facts.Count > 0;
    public bool HasAnchor => Anchor != null;
    public bool HasCode => Code != null;
    public bool HasHint => !string.IsNullOrWhiteSpace(Hint);

    public static MutationCardToolTip For(MutationVertex mut)
    {
        ArgumentNullException.ThrowIfNull(mut);
        string title = string.IsNullOrWhiteSpace(mut.TargetSymbol)
            ? System.IO.Path.GetFileName(mut.FilePath)
            : mut.TargetSymbol;

        var facts = new List<MutationToolTipFact>();
        void Add(string label, string? value)
        {
            if (!string.IsNullOrWhiteSpace(value)) facts.Add(new MutationToolTipFact(label, value.Trim()));
        }
        Add("File", mut.FilePath);
        Add("Kind", mut.HasKind ? mut.KindLabel : null);
        Add("Complexity", Capitalize(mut.ChallengeLevel));
        Add("Status", mut.StatusDisplay);
        Add("Apply order", mut.HasQueuePosition ? mut.QueuePosition.ToString() : null);
        // Every need, drawn as a line or not (implied, folded, same-file): "Depends on 2 ColumnOperationsService.cs: IColumnOperationsService".
        foreach (var need in mut.Needs) Add("Depends on", NeedText(need));

        var anchor = mut.HasSearchAnchor ? Preview("Anchor", mut.SearchAnchor) : null;
        var code = mut.IsDeleteAction || string.IsNullOrWhiteSpace(mut.ReplacementCode)
            ? null
            : Preview(CodeHeading(mut), mut.ReplacementCode!);

        return new MutationCardToolTip(title, mut.SymbolScopeBadge, facts, anchor, code, "Double-click to inspect the whole change.");
    }

    /// <summary>The need's place in apply order (when it has one), its file and what is used of it.</summary>
    private static string NeedText(MutationNeed need)
    {
        string order = need.Change.HasQueuePosition ? $"{need.Change.QueuePosition} " : string.Empty;
        string lane = need.Change.Lane.Name;
        return string.IsNullOrWhiteSpace(need.Symbols) ? $"{order}{lane}" : $"{order}{lane}: {need.Symbols}";
    }

    private static string CodeHeading(MutationVertex mut)
    {
        if (mut.Steps is { } steps) return $"Steps · {steps.Lines.Count}";

        int lines = CountLines(mut.ReplacementCode!);
        string noun = mut.IsCreateFile || mut.IsReplaceFile ? "File content" : "New code";
        return $"{noun} · {lines} line{(lines == 1 ? "" : "s")}";
    }

    /// <summary>The first lines of <paramref name="text"/> without the indent they share, each cut to a readable width.</summary>
    internal static MutationToolTipCode? Preview(string heading, string text)
    {
        var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Replace("\t", "    ").Split('\n');
        int start = Array.FindIndex(lines, l => !string.IsNullOrWhiteSpace(l));
        if (start < 0) return null;
        int end = Array.FindLastIndex(lines, l => !string.IsNullOrWhiteSpace(l));
        var body = lines[start..(end + 1)];

        var shown = body.Take(PreviewLines).ToList();
        int indent = shown.Where(l => !string.IsNullOrWhiteSpace(l)).Min(l => l.Length - l.TrimStart().Length);
        string preview = string.Join("\n", shown.Select(l => Clip((l.Length >= indent ? l[indent..] : l.TrimStart()).TrimEnd())));

        int remaining = body.Length - shown.Count;
        string? more = remaining > 0 ? $"… {remaining} more line{(remaining == 1 ? "" : "s")}" : null;
        return new MutationToolTipCode(heading, preview, more);
    }

    private static int CountLines(string text) =>
        text.Replace("\r\n", "\n").Trim('\n').Split('\n').Length;

    private static string Clip(string line) =>
        line.Length <= PreviewLineChars ? line : line[..(PreviewLineChars - 1)] + "…";

    private static string? Capitalize(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : char.ToUpperInvariant(value[0]) + value[1..];

    public override string ToString() => string.Join("\n", new[]
    {
        $"{Title} ({Action})"
    }
    .Concat(Facts.Select(f => $"{f.Label}: {f.Value}"))
    .Concat(Anchor is { } a ? new[] { $"{a.Heading}:", a.Lines, a.More } : Array.Empty<string?>())
    .Concat(Code is { } c ? new[] { $"{c.Heading}:", c.Lines, c.More } : Array.Empty<string?>())
    .Append(Hint)
    .OfType<string>());
}
