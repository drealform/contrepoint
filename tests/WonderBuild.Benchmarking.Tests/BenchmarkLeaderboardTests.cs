using System;
using System.Collections.Generic;
using System.Linq;
using WonderBuild.Benchmarking.Models;
using WonderBuild.Benchmarking.Scoring;
using Xunit;

namespace WonderBuild.Benchmarking.Tests;

public sealed class BenchmarkLeaderboardTests
{
    private static readonly BenchmarkFixture[] Fixtures =
    {
        new("h1", "Hydrate", BenchmarkCategory.Hydration, "C#", "d", "p", GoldenAnswer: "{\"h\":1}"),
        new("p1", "Plan", BenchmarkCategory.PlanGoal, "C#", "d", "p", GoldenAnswer: "{\"p\":1}"),
        new("c1", "Code", BenchmarkCategory.CodingSingle, "C#", "d", "p", GoldenAnswer: "{\"c\":1}"),
    };

    [Fact]
    public void Runs_of_one_profile_and_level_are_averaged_and_ranked_with_their_weakest_run()
    {
        var runs = new[]
        {
            Run("Luna", "High", 8.0, at: 1),
            Run("Luna", "high", 6.0, at: 2),
            Run("Neon", "Low", 7.5, at: 3),
            Run("Luna", "Low", 9.0, at: 4),
            Run("Neon", null, 5.0, at: 5),
        };

        var board = BenchmarkLeaderboard.Build(runs, Fixtures);

        Assert.Equal(5, board.CountedRuns);
        Assert.Empty(board.LeftOut);
        Assert.Equal(new[] { "Luna Low", "Neon Low", "Luna High", "Neon None" },
            board.Entries.Select(e => $"{e.ProfileName} {e.ReasoningEffort}"));
        Assert.Equal(new[] { 1, 2, 3, 4 }, board.Entries.Select(e => e.Rank));

        var lunaHigh = board.Entries.Single(e => e.ProfileName == "Luna" && e.ReasoningEffort.Equals("High", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(2, lunaHigh.RunCount);
        Assert.Equal(7.0, lunaHigh.AverageQuality);
        Assert.Equal(6.0, lunaHigh.LowestQuality);
        Assert.Equal(8.0, lunaHigh.HighestQuality);

        var onlyLow = BenchmarkLeaderboard.Build(runs, Fixtures, thinkingLevel: "Low");
        Assert.Equal(new[] { "Luna", "Neon" }, onlyLow.Entries.Select(e => e.ProfileName));
    }

    [Fact]
    public void Runs_that_are_not_comparable_are_left_out_with_a_reason()
    {
        var older = Run("Luna", "Low", 9.9, at: 1);
        older = older with { Cases = older.Cases.Select(c => c with { GoldenAnswer = "old golden" }).ToList() };
        var providerError = Run("Neon", "Low", 0.0, at: 2);
        providerError = providerError with { Cases = providerError.Cases.Select((c, i) => i == 1 ? c with { TransportSucceeded = false } : c).ToList() };
        var judgeFailed = Run("Neon", "Low", 6.0, at: 3);
        judgeFailed = judgeFailed with { Cases = judgeFailed.Cases.Select((c, i) => i == 2 ? c with { Judge = Judge(false) } : c).ToList() };
        var mechanicalOnly = Run("Neon", "Low", 9.0, at: 4) with { JudgeMode = BenchmarkJudgeMode.MechanicalOnly };
        var codingOnly = Run("Neon", "Low", 7.0, at: 5);
        codingOnly = codingOnly with { Cases = codingOnly.Cases.Where(c => c.FixtureId == "c1").ToList() };
        var good = Run("Neon", "Low", 6.5, at: 6);

        var runs = new[] { older, providerError, judgeFailed, mechanicalOnly, codingOnly, good };
        var board = BenchmarkLeaderboard.Build(runs, Fixtures);

        var entry = Assert.Single(board.Entries);
        Assert.Equal("Neon", entry.ProfileName);
        Assert.Equal(6.5, entry.AverageQuality);
        Assert.Equal(1, board.CountedRuns);
        Assert.Contains("1 run on an older version of the cases", board.LeftOut);
        Assert.Contains("1 run with provider errors", board.LeftOut);
        Assert.Contains("1 run with judge failures", board.LeftOut);
        Assert.Contains("1 mechanical-only run", board.LeftOut);
        Assert.Contains("1 run missing some of these cases", board.LeftOut);

        // For the Coding group only its case matters: the coding-only run and the run whose provider error hit a plan
        // case now count; the judge failure was on the coding case, so that run is still out.
        var coding = BenchmarkLeaderboard.Build(runs, Fixtures, group: "Coding");
        var codingEntry = Assert.Single(coding.Entries);
        Assert.Equal(3, codingEntry.RunCount);
        Assert.Equal(4.5, codingEntry.AverageQuality);
        Assert.Equal("High", BenchmarkLeaderboard.LevelOf(Run("x", " high ", 1, at: 1)));
    }

    [Fact]
    public void After_a_reset_only_later_runs_count_and_the_earlier_ones_are_named()
    {
        var runs = new[] { Run("Meta", "Low", 3.5, at: 1), Run("Meta", "Low", 4.0, at: 2), Run("Meta", "Low", 6.9, at: 5) };
        var resetAt = new DateTime(2026, 11, 1, 3, 0, 0, DateTimeKind.Utc);

        var board = BenchmarkLeaderboard.Build(runs, Fixtures, countSinceUtc: resetAt);

        Assert.Equal(1, board.CountedRuns);
        Assert.Equal(6.9, Assert.Single(board.Entries).AverageQuality);
        Assert.Equal(new[] { "2 runs from before the leaderboard reset" }, board.LeftOut);
        Assert.Equal(3, BenchmarkLeaderboard.Build(runs, Fixtures).CountedRuns); // no reset: every run counts
    }

    [Fact]
    public void Minimal_is_a_level_of_its_own_between_None_and_Low()
    {
        Assert.Equal("Minimal", BenchmarkLeaderboard.LevelOf(Run("x", " minimal ", 1, at: 1)));
        var order = new[] { "None", "Minimal", "Low", "Medium", "High", "Unheard-of" }.Select(BenchmarkLeaderboard.LevelOrder).ToList();
        Assert.Equal(order.OrderBy(o => o), order);
        Assert.Equal(order.Count, order.Distinct().Count());
    }

    [Fact]
    public void Ranking_by_speed_orders_by_the_average_speed_score()
    {
        var runs = new[]
        {
            Run("Slow", "Low", 9.0, at: 1, speed: 3.0),
            Run("Fast", "Low", 5.0, at: 2, speed: 9.0),
        };

        var board = BenchmarkLeaderboard.Build(runs, Fixtures, rankBy: BenchmarkLeaderboardMetric.Speed);

        Assert.Equal(new[] { "Fast", "Slow" }, board.Entries.Select(e => e.ProfileName));
        Assert.Equal(9.0, board.Entries[0].AverageSpeed);
    }

    [Fact]
    public void Combined_ranking_weighs_quality_70_and_speed_30_percent_per_run()
    {
        var runs = new[]
        {
            Run("Careful", "High", 9.0, at: 1, speed: 2.0),   // 6.9
            Run("Balanced", "Low", 8.0, at: 2, speed: 8.0),   // 8.0
            Run("Balanced", "Low", 7.0, at: 3, speed: 7.0),   // 7.0 -> average 7.5, lowest 7.0
            Run("Rushed", "None", 4.0, at: 4, speed: 10.0),   // 5.8
        };

        var board = BenchmarkLeaderboard.Build(runs, Fixtures, rankBy: BenchmarkLeaderboardMetric.Combined);

        Assert.Equal(new[] { "Balanced", "Careful", "Rushed" }, board.Entries.Select(e => e.ProfileName));
        Assert.Equal(7.5, board.Entries[0].AverageCombined);
        Assert.Equal(7.0, board.Entries[0].LowestCombined);
        Assert.Equal(6.9, board.Entries[1].AverageCombined);

        // Quality alone puts the careful, slow profile first.
        Assert.Equal("Careful", BenchmarkLeaderboard.Build(runs, Fixtures).Entries[0].ProfileName);
    }

    private static BenchmarkRunRecord Run(string profile, string? level, double quality, int at, double speed = 5.0)
    {
        var cases = Fixtures.Select(f => new BenchmarkCaseResult(
            f.Id, f.Title, f.Category, f.Language,
            TransportSucceeded: true, TransportError: null,
            ElapsedSeconds: 10, TtftSeconds: 1, GenerationTokensPerSec: 50,
            SubjectInputTokens: 100, SubjectOutputTokens: 100, SubjectCachedTokens: 0,
            SpeedScore: speed,
            Mechanical: new BenchmarkMechanicalResult(true, false, 10, null, Array.Empty<BenchmarkCheckOutcome>(), Array.Empty<string>()),
            Judge: Judge(true),
            QualityScore: quality,
            AllDriftFlags: Array.Empty<string>(),
            RawSubjectResponse: "{}",
            GoldenAnswer: f.GoldenAnswer)).ToList();

        return new BenchmarkRunRecord(
            Id: Guid.NewGuid().ToString("N")[..12],
            ExecutedAtUtc: new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc).AddHours(at),
            SubjectProfileName: profile,
            SubjectProviderId: "openai",
            SubjectModelName: profile.ToLowerInvariant(),
            ReasoningEffort: level,
            JudgeMode: BenchmarkJudgeMode.DedicatedProfile,
            JudgeProfileName: "Hydrogen",
            JudgeModelName: "hydrogen",
            IsSelfJudged: false,
            OverallQualityScore: quality,
            OverallSpeedScore: speed,
            ReliableCount: cases.Count,
            TotalCount: cases.Count,
            MedianElapsedSeconds: 10,
            MedianTtftSeconds: 1,
            MedianTokensPerSec: 50,
            TotalSubjectInputTokens: 300,
            TotalSubjectOutputTokens: 300,
            TotalJudgeInputTokens: 0,
            TotalJudgeOutputTokens: 0,
            RoleFitAdvisory: string.Empty,
            CategoryScores: new List<BenchmarkCategoryScore>(),
            Cases: cases);
    }

    private static BenchmarkJudgeResult Judge(bool ok) =>
        new(ok, ok ? 8.0 : null, Array.Empty<BenchmarkCriterionGrade>(), Array.Empty<string>(), string.Empty, 0, 0, 0, ok ? null : "failed");
}
