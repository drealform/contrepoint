using System;
using System.Collections.Generic;
using WonderBuild.Benchmarking.Models;

namespace WonderBuild.Presentation.ViewModels;

/// <summary>How a benchmark cell is coloured; each shell maps it to its own brush.</summary>
public enum BenchmarkTone
{
    Default,
    Muted,
    Good,
    Warn,
    Bad,
    Accent
}

/// <summary>
/// One row of the benchmark cases table (Group · Case · Quality · Mech · Judge · Speed · Time). <see cref="Case"/> is
/// null for the pending row: the case the running benchmark is working on.
/// </summary>
public sealed record BenchmarkCaseTableRow(
    BenchmarkCaseDisplayItem? Case,
    string Group,
    string Title,
    BenchmarkTone TitleTone,
    string TitleTooltip,
    string Quality,
    BenchmarkTone QualityTone,
    string? QualityTooltip,
    string Mech,
    string Judge,
    BenchmarkTone JudgeTone,
    string? JudgeTooltip,
    string Speed,
    BenchmarkTone SpeedTone,
    string Time)
{
    public bool IsPending => Case == null;
}

/// <summary>One scorecard tile: "QUALITY" · "7.6 / 10".</summary>
public sealed record BenchmarkStatTile(string Caption, string Value, BenchmarkTone Tone);

/// <summary>One row of the scores-by-group table (Group · Cases · Clean · Quality · Speed · Median).</summary>
public sealed record BenchmarkCategoryRow(
    string Group,
    string Cases,
    string Clean,
    string Quality,
    BenchmarkTone QualityTone,
    string Speed,
    BenchmarkTone SpeedTone,
    string Median);

/// <summary>Builds the benchmark tables both shells show, so their texts and colours agree.</summary>
public static class BenchmarkTables
{
    /// <summary>8 and up good, 5 and up a warning, below that bad.</summary>
    public static BenchmarkTone ScoreTone(double score) =>
        score >= 8.0 ? BenchmarkTone.Good : score >= 5.0 ? BenchmarkTone.Warn : BenchmarkTone.Bad;

    public static IReadOnlyList<BenchmarkCaseTableRow> CaseRows(
        IReadOnlyList<BenchmarkCaseDisplayItem> cases,
        bool isRunning,
        string currentCaseTitle,
        string currentCaseGroup,
        string currentCaseStage)
    {
        var rows = new List<BenchmarkCaseTableRow>(cases.Count + 1);
        foreach (var c in cases) rows.Add(CaseRow(c));

        if (isRunning && !string.IsNullOrEmpty(currentCaseTitle))
        {
            // The case being worked on, so the table shows the run moving, not only the status line.
            rows.Add(new BenchmarkCaseTableRow(
                null, currentCaseGroup, currentCaseTitle, BenchmarkTone.Muted, currentCaseTitle,
                currentCaseStage, BenchmarkTone.Accent, null,
                string.Empty, string.Empty, BenchmarkTone.Default, null,
                string.Empty, BenchmarkTone.Default, string.Empty));
        }
        return rows;
    }

    public static BenchmarkCaseTableRow CaseRow(BenchmarkCaseDisplayItem c)
    {
        var r = c.Result;
        string tooltip = $"{c.Title}\n{c.FixtureId} · {c.CategoryDetail} · {c.Language}";
        string time = $"{r.ElapsedSeconds:0.0} s";

        if (!r.TransportSucceeded)
        {
            // No answer from the provider: the 0 is not the model's score, so the row says why instead.
            string error = string.IsNullOrWhiteSpace(r.TransportError) ? "The provider returned no answer." : r.TransportError!;
            return new BenchmarkCaseTableRow(
                c, c.CategoryGroup, c.Title, BenchmarkTone.Bad, $"Provider error: {error}",
                "no answer", BenchmarkTone.Bad, $"Provider error: {error}",
                "-", "-", BenchmarkTone.Default, null,
                "-", BenchmarkTone.Default, time);
        }

        string quality;
        BenchmarkTone qualityTone;
        string? qualityTooltip = null;
        if (c.Outlier is { } outlier)
        {
            // Far from this profile's usual grade on the case: an arrow and the usual grade in the tooltip.
            quality = $"{(outlier.IsLow ? "↓" : "↑")} {c.QualityDisplay}";
            qualityTone = BenchmarkTone.Warn;
            qualityTooltip = $"Outlier: {c.OutlierText}. Rejudge to check the grade.";
        }
        else if (c.WasRejudged)
        {
            // Graded again after the run: yellow, so it never passes for an original grade.
            quality = c.QualityDisplay;
            qualityTone = BenchmarkTone.Warn;
            qualityTooltip = c.RejudgedText;
        }
        else
        {
            quality = c.QualityDisplay;
            qualityTone = ScoreTone(r.QualityScore);
        }

        bool judgeFailed = r.Judge is { Succeeded: false };
        string judge = judgeFailed ? "failed" : c.WasRejudged ? $"↻ {c.SemanticDisplay}" : c.SemanticDisplay;
        BenchmarkTone judgeTone = judgeFailed || c.WasRejudged ? BenchmarkTone.Warn : BenchmarkTone.Default;
        string? judgeTooltip = judgeFailed
            ? $"Judge failed: {r.Judge!.Error}\nRejudge grades the saved answer again."
            : c.WasRejudged ? $"{c.RejudgedText}: graded again after the run." : null;

        return new BenchmarkCaseTableRow(
            c, c.CategoryGroup, c.Title, BenchmarkTone.Default, tooltip,
            quality, qualityTone, qualityTooltip,
            c.MechanicalDisplay, judge, judgeTone, judgeTooltip,
            c.SpeedDisplay, ScoreTone(r.SpeedScore), time);
    }

    public static IReadOnlyList<BenchmarkStatTile> StatTiles(BenchmarkRunRecord? run)
    {
        if (run == null) return Array.Empty<BenchmarkStatTile>();
        return new[]
        {
            new BenchmarkStatTile("QUALITY", $"{run.OverallQualityScore:0.0} / 10", ScoreTone(run.OverallQualityScore)),
            new BenchmarkStatTile("SPEED", $"{run.OverallSpeedScore:0.0} / 10", ScoreTone(run.OverallSpeedScore)),
            new BenchmarkStatTile("CLEAN ANSWERS", $"{run.ReliableCount} / {run.TotalCount}",
                run.ReliableCount == run.TotalCount ? BenchmarkTone.Good : BenchmarkTone.Warn),
            new BenchmarkStatTile("MEDIAN TIME", $"{run.MedianElapsedSeconds:0.0} s", BenchmarkTone.Default),
            new BenchmarkStatTile("FIRST TOKEN", $"{run.MedianTtftSeconds:0.0} s", BenchmarkTone.Default),
            new BenchmarkStatTile("OUTPUT SPEED", $"{run.MedianTokensPerSec:0} tok/s", BenchmarkTone.Default)
        };
    }

    public static IReadOnlyList<BenchmarkCategoryRow> CategoryRows(BenchmarkRunRecord? run)
    {
        if (run == null) return Array.Empty<BenchmarkCategoryRow>();
        var rows = new List<BenchmarkCategoryRow>(run.CategoryScores.Count);
        foreach (var c in run.CategoryScores)
        {
            rows.Add(new BenchmarkCategoryRow(
                c.GroupName, $"{c.CaseCount}", $"{c.PassedCleanCount}",
                $"{c.QualityScore:0.0}", ScoreTone(c.QualityScore),
                $"{c.SpeedScore:0.0}", ScoreTone(c.SpeedScore),
                $"{c.MedianElapsedSeconds:0.0} s"));
        }
        return rows;
    }
}
