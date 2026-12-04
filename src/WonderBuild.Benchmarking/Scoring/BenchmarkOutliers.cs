using System;
using System.Collections.Generic;
using System.Linq;
using WonderBuild.Benchmarking.Models;

namespace WonderBuild.Benchmarking.Scoring;

/// <summary>A case whose quality is far from what the same profile and thinking level usually get on it.</summary>
public sealed record BenchmarkCaseOutlier(string FixtureId, double Quality, double TypicalQuality, int OtherRuns)
{
    public bool IsLow => Quality < TypicalQuality;
}

/// <summary>
/// Finds outlier grades in a run by comparing each judged case with the same case in the other saved runs of the same
/// profile and thinking level (same case version, answered and judged). It needs at least
/// <see cref="MinOtherRuns"/> such runs and a gap of <see cref="MinGap"/> points from their median.
/// </summary>
public static class BenchmarkOutliers
{
    public const int MinOtherRuns = 2;
    public const double MinGap = 2.5;

    public static IReadOnlyDictionary<string, BenchmarkCaseOutlier> Find(BenchmarkRunRecord run, IEnumerable<BenchmarkRunRecord> savedRuns)
    {
        ArgumentNullException.ThrowIfNull(run);
        ArgumentNullException.ThrowIfNull(savedRuns);

        var result = new Dictionary<string, BenchmarkCaseOutlier>(StringComparer.OrdinalIgnoreCase);
        if (run.JudgeMode == BenchmarkJudgeMode.MechanicalOnly) return result;

        string level = BenchmarkLeaderboard.LevelOf(run);
        var peers = savedRuns
            .Where(r => !string.Equals(r.Id, run.Id, StringComparison.OrdinalIgnoreCase)
                        && r.JudgeMode != BenchmarkJudgeMode.MechanicalOnly
                        && string.Equals(r.SubjectProfileName.Trim(), run.SubjectProfileName.Trim(), StringComparison.OrdinalIgnoreCase)
                        && string.Equals(BenchmarkLeaderboard.LevelOf(r), level, StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (peers.Count < MinOtherRuns) return result;

        foreach (var c in run.Cases.Where(IsJudged))
        {
            var others = peers
                .Select(p => p.Cases.FirstOrDefault(o => string.Equals(o.FixtureId, c.FixtureId, StringComparison.OrdinalIgnoreCase)))
                .Where(o => o != null && IsJudged(o) && SameGolden(o.GoldenAnswer, c.GoldenAnswer))
                .Select(o => o!.QualityScore)
                .ToList();
            if (others.Count < MinOtherRuns) continue;

            double typical = BenchmarkCompositeScorer.Median(others);
            if (Math.Abs(c.QualityScore - typical) >= MinGap)
            {
                result[c.FixtureId] = new BenchmarkCaseOutlier(c.FixtureId, c.QualityScore, Math.Round(typical, 1, MidpointRounding.AwayFromZero), others.Count);
            }
        }
        return result;
    }

    private static bool IsJudged(BenchmarkCaseResult c) => c.TransportSucceeded && c.Judge is { Succeeded: true };

    private static bool SameGolden(string a, string b) =>
        string.Equals(a.ReplaceLineEndings("\n").Trim(), b.ReplaceLineEndings("\n").Trim(), StringComparison.Ordinal);
}
