using System;
using WonderBuild.Benchmarking.Models;
using WonderBuild.Benchmarking.Scoring;
using WonderBuild.Presentation.ViewModels;
using Xunit;

namespace WonderBuild.Presentation.Tests;

public sealed class BenchmarkTablesTests
{
    private static BenchmarkCaseResult Result(bool transportOk = true, string? transportError = null, double quality = 8.5,
        double speed = 9.0, BenchmarkJudgeResult? judge = null, double elapsed = 5.34) =>
        new("hydration-1", "Rename", BenchmarkCategory.Hydration, "C#", transportOk, transportError,
            elapsed, 1.0, 100, 10, 10, 0, speed,
            new BenchmarkMechanicalResult(true, false, 7.6, null, Array.Empty<BenchmarkCheckOutcome>(), Array.Empty<string>()),
            judge, quality, Array.Empty<string>(), "{}", "{}");

    private static BenchmarkCaseDisplayItem Item(BenchmarkCaseResult r, BenchmarkCaseOutlier? outlier = null, bool rejudged = false) =>
        new(r.FixtureId, r.FixtureTitle, "Hydration", "Rename detail", r.Language, $"{r.QualityScore:0.0}", "7.6", "-",
            $"{r.SpeedScore:0.0}", $"{r.ElapsedSeconds:0.0}s", "", "none", "", r.RawSubjectResponse, r.GoldenAnswer, r, outlier, rejudged);

    [Theory]
    [InlineData(8.0, BenchmarkTone.Good)]
    [InlineData(7.99, BenchmarkTone.Warn)]
    [InlineData(5.0, BenchmarkTone.Warn)]
    [InlineData(4.99, BenchmarkTone.Bad)]
    public void Scores_are_good_from_8_a_warning_from_5_and_bad_below(double score, BenchmarkTone tone) =>
        Assert.Equal(tone, BenchmarkTables.ScoreTone(score));

    [Fact]
    public void A_scored_case_fills_every_column_and_colours_quality_and_speed_by_score()
    {
        var row = BenchmarkTables.CaseRow(Item(Result(quality: 4.2, speed: 9.0)));

        Assert.Equal("Hydration", row.Group);
        Assert.Equal("Rename", row.Title);
        Assert.Equal("4.2", row.Quality);
        Assert.Equal(BenchmarkTone.Bad, row.QualityTone);
        Assert.Equal("7.6", row.Mech);
        Assert.Equal(BenchmarkTone.Good, row.SpeedTone);
        Assert.Equal("5.3 s", row.Time);
        Assert.False(row.IsPending);
    }

    [Fact]
    public void A_case_without_a_provider_answer_says_so_instead_of_scoring_zero()
    {
        var row = BenchmarkTables.CaseRow(Item(Result(transportOk: false, transportError: "429 rate limited", quality: 0)));

        Assert.Equal("no answer", row.Quality);
        Assert.Equal(BenchmarkTone.Bad, row.QualityTone);
        Assert.Equal(BenchmarkTone.Bad, row.TitleTone);
        Assert.Equal("Provider error: 429 rate limited", row.QualityTooltip);
        Assert.Equal("-", row.Speed);
    }

    [Fact]
    public void Outliers_get_an_arrow_and_a_failed_judge_is_flagged()
    {
        var failedJudge = new BenchmarkJudgeResult(false, null, Array.Empty<BenchmarkCriterionGrade>(), Array.Empty<string>(),
            "", 0, 0, 0, "timeout");
        var row = BenchmarkTables.CaseRow(Item(Result(quality: 3.0, judge: failedJudge),
            new BenchmarkCaseOutlier("hydration-1", 3.0, 7.8, 2)));

        Assert.Equal("↓ 3.0", row.Quality);
        Assert.Equal(BenchmarkTone.Warn, row.QualityTone);
        Assert.Equal("failed", row.Judge);
        Assert.Equal(BenchmarkTone.Warn, row.JudgeTone);
        Assert.Contains("timeout", row.JudgeTooltip);
    }

    [Fact]
    public void A_running_benchmark_adds_the_case_in_progress_as_a_last_pending_row()
    {
        var cases = new[] { Item(Result()) };

        var running = BenchmarkTables.CaseRows(cases, isRunning: true, "Missing-file eject", "Plan", "judging…");
        Assert.Equal(2, running.Count);
        Assert.True(running[1].IsPending);
        Assert.Equal("judging…", running[1].Quality);
        Assert.Equal(BenchmarkTone.Accent, running[1].QualityTone);

        Assert.Single(BenchmarkTables.CaseRows(cases, isRunning: false, "Missing-file eject", "Plan", "judging…"));
    }
}
