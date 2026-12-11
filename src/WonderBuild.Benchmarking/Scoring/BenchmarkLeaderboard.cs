using System;
using System.Collections.Generic;
using System.Linq;
using WonderBuild.Benchmarking.Models;
using WonderBuild.Core.Llm;

namespace WonderBuild.Benchmarking.Scoring;

/// <summary>What a leaderboard ranks by.</summary>
public enum BenchmarkLeaderboardMetric
{
    Quality,
    Speed,
    /// <summary><see cref="BenchmarkLeaderboard.CombinedQualityWeight"/> quality plus the rest speed, per run.</summary>
    Combined
}

/// <summary>One profile at one thinking level, averaged over its counted runs.</summary>
public sealed record BenchmarkLeaderboardEntry(
    int Rank,
    string ProfileName,
    string ModelName,
    string ReasoningEffort,
    int RunCount,
    double AverageQuality,
    double LowestQuality,
    double HighestQuality,
    double AverageSpeed,
    double LowestSpeed,
    double MedianElapsedSeconds,
    bool AnySelfJudged,
    IReadOnlyList<string> JudgeNames,
    DateTime LatestRunUtc,
    double AverageCombined = 0,
    double LowestCombined = 0,
    int RejudgedCases = 0);

/// <summary>The ranked entries, how many runs they average, and why other saved runs were left out.</summary>
public sealed record BenchmarkLeaderboardResult(
    IReadOnlyList<BenchmarkLeaderboardEntry> Entries,
    int CountedRuns,
    IReadOnlyList<string> LeftOut);

/// <summary>
/// Ranks profiles per thinking level from saved runs. Several runs of the same profile and level are averaged.
/// A run counts only when its scores are comparable: it was judged, it covers every current case of the chosen group,
/// those cases are the current suite's (same golden answers), and none of them lost its answer to a provider error
/// or its grade to a judge failure (either would score the run on something other than the model).
/// </summary>
public static class BenchmarkLeaderboard
{
    public const string AllGroups = "All";
    public const string AllLevels = "All";

    /// <summary>Weight of quality in the combined score; speed gets the rest.</summary>
    public const double CombinedQualityWeight = 0.7;

    /// <summary>A run's combined score: 70% quality plus 30% speed (both 0–10).</summary>
    public static double Combine(double quality, double speed) =>
        (quality * CombinedQualityWeight) + (speed * (1 - CombinedQualityWeight));

    public static BenchmarkLeaderboardResult Build(
        IEnumerable<BenchmarkRunRecord> runs,
        IReadOnlyList<BenchmarkFixture> currentFixtures,
        string group = AllGroups,
        string thinkingLevel = AllLevels,
        BenchmarkLeaderboardMetric rankBy = BenchmarkLeaderboardMetric.Quality,
        DateTime? countSinceUtc = null)
    {
        ArgumentNullException.ThrowIfNull(runs);
        ArgumentNullException.ThrowIfNull(currentFixtures);

        var groupFixtures = currentFixtures
            .Where(f => IsAll(group) || string.Equals(BenchmarkCompositeScorer.CategoryGroupName(f.Category), group, StringComparison.OrdinalIgnoreCase))
            .GroupBy(f => f.Id, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        var counted = new List<(BenchmarkRunRecord Run, string Level, double Quality, double Speed, double Median, int Rejudged)>();
        var leftOut = new Dictionary<string, int>(StringComparer.Ordinal);

        foreach (var run in runs)
        {
            string level = LevelOf(run);
            if (!IsAll(thinkingLevel) && !string.Equals(level, thinkingLevel, StringComparison.OrdinalIgnoreCase)) continue;
            if (groupFixtures.Count == 0) continue;

            List<BenchmarkCaseResult> cases = new();
            string? reason = run.ExecutedAtUtc < countSinceUtc
                ? "run{s} from before the leaderboard reset"
                : LeftOutReason(run, groupFixtures, out cases);
            if (reason != null)
            {
                leftOut[reason] = leftOut.GetValueOrDefault(reason) + 1;
                continue;
            }

            counted.Add((
                run,
                level,
                cases.Average(c => c.QualityScore),
                cases.Average(c => c.SpeedScore),
                BenchmarkCompositeScorer.Median(cases.Select(c => c.ElapsedSeconds)),
                (run.RejudgedCaseIds ?? Array.Empty<string>()).Count(groupFixtures.ContainsKey)));
        }

        var entries = counted
            .GroupBy(c => (Profile: c.Run.SubjectProfileName.Trim().ToUpperInvariant(), Level: c.Level.ToUpperInvariant()))
            .Select(g =>
            {
                var latest = g.OrderByDescending(c => c.Run.ExecutedAtUtc).First();
                return new BenchmarkLeaderboardEntry(
                    Rank: 0,
                    ProfileName: latest.Run.SubjectProfileName,
                    ModelName: latest.Run.SubjectModelName,
                    ReasoningEffort: latest.Level,
                    RunCount: g.Count(),
                    AverageQuality: Round1(g.Average(c => c.Quality)),
                    LowestQuality: Round1(g.Min(c => c.Quality)),
                    HighestQuality: Round1(g.Max(c => c.Quality)),
                    AverageSpeed: Round1(g.Average(c => c.Speed)),
                    LowestSpeed: Round1(g.Min(c => c.Speed)),
                    MedianElapsedSeconds: Math.Round(g.Average(c => c.Median), 1, MidpointRounding.AwayFromZero),
                    AnySelfJudged: g.Any(c => c.Run.IsSelfJudged),
                    // Mechanical-only runs had no judge, so they add no name (they used to show as "?").
                    JudgeNames: g.Where(c => c.Run.JudgeMode != BenchmarkJudgeMode.MechanicalOnly)
                        .Select(c => c.Run.IsSelfJudged ? "self" : c.Run.JudgeProfileName ?? "?")
                        .Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
                    LatestRunUtc: latest.Run.ExecutedAtUtc,
                    AverageCombined: Round1(g.Average(c => Combine(c.Quality, c.Speed))),
                    LowestCombined: Round1(g.Min(c => Combine(c.Quality, c.Speed))),
                    RejudgedCases: g.Sum(c => c.Rejudged));
            });

        var ordered = rankBy switch
        {
            BenchmarkLeaderboardMetric.Speed => entries.OrderByDescending(e => e.AverageSpeed).ThenByDescending(e => e.AverageQuality),
            BenchmarkLeaderboardMetric.Combined => entries.OrderByDescending(e => e.AverageCombined).ThenByDescending(e => e.AverageQuality),
            _ => entries.OrderByDescending(e => e.AverageQuality).ThenByDescending(e => e.AverageSpeed)
        };

        var ranked = ordered
            .ThenByDescending(e => e.AverageSpeed)
            .ThenBy(e => e.ProfileName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(e => LevelOrder(e.ReasoningEffort))
            .Select((e, i) => e with { Rank = i + 1 })
            .ToList();

        var reasons = leftOut
            .OrderByDescending(kv => kv.Value)
            .Select(kv => $"{kv.Value} {kv.Key.Replace("{s}", kv.Value == 1 ? string.Empty : "s", StringComparison.Ordinal)}")
            .ToList();

        return new BenchmarkLeaderboardResult(ranked, counted.Count, reasons);
    }

    /// <summary>The thinking level a run used in its usual spelling ("None" when it set none; unknown levels as saved).</summary>
    public static string LevelOf(BenchmarkRunRecord run)
    {
        string level = string.IsNullOrWhiteSpace(run.ReasoningEffort) ? ThinkingLevels.None : run.ReasoningEffort.Trim();
        return ThinkingLevels.Canonical(level) ?? level;
    }

    /// <summary>0 for None up to the highest level (unknown levels last), for ordering levels the way they scale.</summary>
    public static int LevelOrder(string level) => ThinkingLevels.OrderOf(level);

    private static string? LeftOutReason(
        BenchmarkRunRecord run,
        IReadOnlyDictionary<string, BenchmarkFixture> groupFixtures,
        out List<BenchmarkCaseResult> cases)
    {
        cases = run.Cases.Where(c => groupFixtures.ContainsKey(c.FixtureId)).ToList();

        // Hydration cases are never judged, so a Hydration-only group scores the same with or without a judge and
        // mechanical-only runs count there.
        if (run.JudgeMode == BenchmarkJudgeMode.MechanicalOnly && groupFixtures.Values.Any(f => f.Category != BenchmarkCategory.Hydration))
        {
            return "mechanical-only run{s}";
        }
        if (cases.Any(c => !SameGolden(c.GoldenAnswer, groupFixtures[c.FixtureId].GoldenAnswer))) return "run{s} on an older version of the cases";

        var covered = cases.Select(c => c.FixtureId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (covered.Count < groupFixtures.Count) return "run{s} missing some of these cases";
        if (cases.Any(c => !c.TransportSucceeded)) return "run{s} with provider errors";
        if (cases.Any(c => c.Judge is { Succeeded: false })) return "run{s} with judge failures";
        return null;
    }

    private static bool SameGolden(string saved, string current) =>
        string.Equals(saved.ReplaceLineEndings("\n").Trim(), current.ReplaceLineEndings("\n").Trim(), StringComparison.Ordinal);

    private static bool IsAll(string value) =>
        string.IsNullOrWhiteSpace(value) || string.Equals(value, AllGroups, StringComparison.OrdinalIgnoreCase);

    private static double Round1(double value) => Math.Round(value, 1, MidpointRounding.AwayFromZero);
}
