using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Input;
using WonderBuild.Architecture;

namespace WonderBuild.Presentation.Architecture.Graph;

/// <summary>
/// One line of an expanded card: an optional label ("Note", "Code") and a short text. <see cref="FullText"/> is the
/// untrimmed text for the tooltip (null when nothing was cut); the inspector shows everything.
/// </summary>
public sealed record ArchCardDetailLine(string? Label, string Text, string? FullText = null)
{
    public bool HasLabel => !string.IsNullOrEmpty(Label);
    public string ToolTip => FullText ?? Text;
}

/// <summary>
/// A card that expands in place (▸ / ▾) to show its description, note and a few facts, kept short: the inspector has
/// the full text. The expanded set survives redraws (<see cref="ExpandedChanged"/> reports each toggle).
/// </summary>
public interface IArchExpandableVertex : IArchPositionedVertex
{
    bool IsExpanded { get; set; }

    /// <summary>What the expanded card shows; empty when there is nothing beyond the slim card.</summary>
    IReadOnlyList<ArchCardDetailLine> DetailLines { get; }

    bool HasDetails { get; }

    /// <summary>"▸" collapsed, "▾" expanded.</summary>
    string ExpandToggleText { get; }

    string ExpandToggleToolTip { get; }

    ICommand ToggleExpandCommand { get; }

    /// <summary>Set by the tab: (node id, expanded) after each toggle.</summary>
    Action<string, bool>? ExpandedChanged { get; set; }
}

/// <summary>The detail lines of each expandable card, trimmed so an expanded card stays a card.</summary>
public static class ArchCardDetails
{
    /// <summary>The most characters of a description before it ends in "…".</summary>
    public const int MaxDescription = 220;

    /// <summary>The most characters of a note before it ends in "…".</summary>
    public const int MaxNote = 120;

    public const string ExpandText = "▸";
    public const string CollapseText = "▾";

    public static string ToggleToolTip(bool expanded) => expanded ? "Hide details" : "Show description, note and details";

    public static IReadOnlyList<ArchCardDetailLine> ForSubsystem(ArchSubsystemVertex card)
    {
        var lines = new List<ArchCardDetailLine>();
        AddText(lines, null, card.Summary, MaxDescription);
        AddText(lines, "Note", card.InvariantNote, MaxNote);
        AddText(lines, "Folders", card.FolderPatternSummary, MaxNote);
        if (card.Tier != ArchSubsystemTier.TestSuite)
        {
            lines.Add(new ArchCardDetailLine("Flow", card.HasLevel1Graph
                ? $"{card.Level1StepCount} step{(card.Level1StepCount == 1 ? string.Empty : "s")}{CoverageSuffix(card.Level1CoveredFileCount, card.Level1OwnedFileCount)}"
                : "not mapped yet"));
        }
        return lines;
    }

    /// <summary>" · anchor 18 of 92 files" for a flow, so a summary of a large project shows how much of it the steps reach.</summary>
    public static string CoverageSuffix(int covered, int owned) =>
        owned > 0 ? $" · anchor {covered} of {owned} file{(owned == 1 ? string.Empty : "s")}" : string.Empty;

    public static IReadOnlyList<ArchCardDetailLine> ForStep(ArchStepVertex card)
    {
        var lines = new List<ArchCardDetailLine>();
        AddText(lines, null, card.BehaviorSummary, MaxDescription);
        AddText(lines, "Note", card.InvariantNote, MaxNote);
        AddText(lines, "Flow", card.FlowTitle, MaxNote);
        if (card.Anchors.Count > 0)
        {
            const int shown = 2;
            string code = string.Join(", ", card.Anchors.Take(shown).Select(a => a.DisplayText));
            if (card.Anchors.Count > shown) code += $" +{card.Anchors.Count - shown}";
            string full = string.Join("\n", card.Anchors.Select(a => a.DisplayText));
            var line = Trimmed("Code", code, MaxNote);
            lines.Add(line with { FullText = full });
        }
        return lines;
    }

    public static IReadOnlyList<ArchCardDetailLine> ForGroup(ArchGroupVertex card)
    {
        var lines = new List<ArchCardDetailLine>();
        AddText(lines, null, card.Summary, MaxDescription);
        if (card.MemberTitles.Count > 0)
        {
            const int shown = 4;
            string members = string.Join(", ", card.MemberTitles.Take(shown));
            if (card.MemberTitles.Count > shown) members += $" +{card.MemberTitles.Count - shown}";
            lines.Add(new ArchCardDetailLine("Projects", members, card.MembersSummary));
        }
        return lines;
    }

    // An expanded card's details at the detail font: about 44 characters per line on a ~250 px card, 15 px a line,
    // plus the gap above them. Generous on purpose: a little air is better than an overlap.
    private const int DetailCharsPerLine = 44;
    private const double DetailLineHeight = 15, DetailTopGap = 8;

    /// <summary>About how much taller <paramref name="lines"/> make a card when it is expanded (0 for none).</summary>
    public static double EstimateExtraHeight(IReadOnlyList<ArchCardDetailLine> lines)
    {
        if (lines.Count == 0) return 0;
        int rows = lines.Sum(l =>
        {
            int chars = (l.HasLabel ? l.Label!.Length + 2 : 0) + l.Text.Length;
            return Math.Max(1, (chars + DetailCharsPerLine - 1) / DetailCharsPerLine);
        });
        return DetailTopGap + rows * DetailLineHeight;
    }

    /// <summary>How much taller the card is drawn now: its details when expanded, else 0.</summary>
    public static double ExtraHeight(object vertex) =>
        vertex is IArchExpandableVertex { IsExpanded: true } card ? EstimateExtraHeight(card.DetailLines) : 0;

    private static void AddText(List<ArchCardDetailLine> lines, string? label, string? text, int max)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        lines.Add(Trimmed(label, text, max));
    }

    private static ArchCardDetailLine Trimmed(string? label, string text, int max)
    {
        string flat = string.Join(" ", text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (flat.Length <= max) return new ArchCardDetailLine(label, flat);
        int cut = flat.LastIndexOf(' ', max - 1);
        if (cut < max / 2) cut = max - 1;
        return new ArchCardDetailLine(label, flat[..cut].TrimEnd(',', '.', ';', ':', ' ') + "…", text.Trim());
    }
}
