using System;
using System.Collections.Generic;
using System.Linq;
using WonderBuild.Benchmarking.Models;

namespace WonderBuild.Benchmarking.Scoring;

public static class BenchmarkCompositeScorer
{
    public const double MechanicalWeightWhenJudged = 0.40;
    public const double SemanticWeightWhenJudged = 0.60;
    public const double PartialCredit = 0.3;

    public static double ComputeCaseQualityScore(BenchmarkMechanicalResult mechanical, BenchmarkJudgeResult? judge)
    {
        ArgumentNullException.ThrowIfNull(mechanical);

        double raw;
        if (judge is { Succeeded: true, SemanticScore: { } semantic })
        {
            raw = mechanical.MechanicalScore * MechanicalWeightWhenJudged
                  + semantic * SemanticWeightWhenJudged;
        }
        else
        {
            raw = mechanical.MechanicalScore;
        }

        if (mechanical.QualityScoreCap.HasValue && raw > mechanical.QualityScoreCap.Value)
        {
            raw = mechanical.QualityScoreCap.Value;
        }

        return Math.Round(Math.Clamp(raw, 0.0, 10.0), 1, MidpointRounding.AwayFromZero);
    }

    public static double ComputeSemanticScoreFromGrades(IReadOnlyList<BenchmarkCriterionGrade> grades)
    {
        if (grades == null || grades.Count == 0) return 0.0;

        double totalWeight = grades.Sum(g => Math.Max(0.0, g.Weight));
        if (totalWeight <= 0) return 0.0;

        double earned = grades.Sum(g => Math.Max(0.0, g.Weight) * g.Verdict switch
        {
            RubricVerdict.Pass => 1.0,
            // Partial earns little: "mostly there" answers were scoring close to a Pass and hid real misses.
            RubricVerdict.Partial => PartialCredit,
            _ => 0.0
        });

        return Math.Round((earned / totalWeight) * 10.0, 1, MidpointRounding.AwayFromZero);
    }

    public static string CategoryGroupName(BenchmarkCategory category) => category switch
    {
        BenchmarkCategory.Hydration => "Hydration",
        BenchmarkCategory.PlanGoal or BenchmarkCategory.PlanChangeSet => "Plan",
        BenchmarkCategory.CodingSingle or BenchmarkCategory.CodingBatch => "Coding",
        _ => category.ToString()
    };

    public static IReadOnlyList<BenchmarkCategoryScore> ComputeCategoryScores(IReadOnlyList<BenchmarkCaseResult> cases)
    {
        var order = new[] { "Hydration", "Plan", "Coding" };
        var result = new List<BenchmarkCategoryScore>();

        foreach (string group in order)
        {
            var groupCases = cases.Where(c => CategoryGroupName(c.Category) == group).ToList();
            if (groupCases.Count == 0) continue;

            int cleanCount = groupCases.Count(c => c.TransportSucceeded && c.Mechanical.ParsedCleanly && !c.Mechanical.RequiredRepairOrTruncation);
            double avgQuality = Math.Round(groupCases.Average(c => c.QualityScore), 1, MidpointRounding.AwayFromZero);
            double avgSpeed = Math.Round(groupCases.Average(c => c.SpeedScore), 1, MidpointRounding.AwayFromZero);
            var validForSpeed = groupCases.Where(c => c.TransportSucceeded && c.Mechanical.ParsedCleanly).ToList();
            double medElapsed = Median(validForSpeed.Select(c => c.ElapsedSeconds));

            result.Add(new BenchmarkCategoryScore(group, groupCases.Count, cleanCount, avgQuality, avgSpeed, medElapsed));
        }

        return result;
    }

    public static string BuildRoleFitAdvisory(
        IReadOnlyList<BenchmarkCategoryScore> categoryScores,
        bool isSelfJudged,
        int judgeFailedCount = 0,
        bool isPartial = false)
    {
        if (categoryScores.Count == 0) return "No cases evaluated.";

        var byName = categoryScores.ToDictionary(c => c.GroupName, StringComparer.OrdinalIgnoreCase);
        var parts = new List<string>();

        if (byName.TryGetValue("Plan", out var plan) && plan.QualityScore >= 8.0)
        {
            parts.Add($"Strong main planner (Plan {plan.QualityScore:0.0}/10, {plan.MedianElapsedSeconds:0.0}s median).");
        }
        else if (byName.TryGetValue("Plan", out var weakPlan))
        {
            parts.Add($"Plan quality is {weakPlan.QualityScore:0.0}/10 — avoid as primary planner for complex tasks.");
        }

        if (byName.TryGetValue("Hydration", out var hyd) && hyd.QualityScore >= 8.0 && hyd.SpeedScore >= 7.5)
        {
            parts.Add($"Great Phase 0 Discovery override ({hyd.QualityScore:0.0}/10, {hyd.MedianElapsedSeconds:0.0}s).");
        }

        if (byName.TryGetValue("Coding", out var code) && code.QualityScore >= 8.0 && code.SpeedScore >= 7.5)
        {
            parts.Add($"Strong Phase 2 Synthesis override ({code.QualityScore:0.0}/10, {code.MedianElapsedSeconds:0.0}s).");
        }

        if (parts.Count == 0)
        {
            parts.Add("Mixed results across phases; inspect per-case drift flags before assigning as default profile.");
        }

        if (isSelfJudged)
        {
            parts.Add("Note: Self-judged run (lower confidence than using a dedicated judge profile).");
        }

        if (judgeFailedCount > 0)
        {
            parts.Add($"Warning: Judge failed on {judgeFailedCount} case(s); those cases used mechanical scores only.");
        }

        if (isPartial)
        {
            parts.Add("Partial run (cancelled before all cases completed).");
        }

        return string.Join(" ", parts);
    }

    public static BenchmarkRunComparison CompareRuns(BenchmarkRunRecord baseline, BenchmarkRunRecord current)
    {
        ArgumentNullException.ThrowIfNull(baseline);
        ArgumentNullException.ThrowIfNull(current);

        double qualityDelta = Math.Round(current.OverallQualityScore - baseline.OverallQualityScore, 1, MidpointRounding.AwayFromZero);
        double speedDelta = Math.Round(current.OverallSpeedScore - baseline.OverallSpeedScore, 1, MidpointRounding.AwayFromZero);
        double latencyDelta = Math.Round(current.MedianElapsedSeconds - baseline.MedianElapsedSeconds, 2, MidpointRounding.AwayFromZero);

        var flags = new List<string>();
        if (qualityDelta <= -0.5) flags.Add("quality-drop");
        else if (qualityDelta >= 0.5) flags.Add("quality-gain");

        if (speedDelta <= -1.0) flags.Add("slower");
        else if (speedDelta >= 1.0) flags.Add("faster");

        if (current.ReliableCount < baseline.ReliableCount) flags.Add("reliability-drop");
        if (baseline.JudgeFailedCount > 0 || current.JudgeFailedCount > 0 || baseline.JudgeMode != current.JudgeMode)
        {
            flags.Add("judge-mismatch");
        }

        var baselineCases = baseline.Cases.ToDictionary(c => c.FixtureId, StringComparer.OrdinalIgnoreCase);
        var currentIds = current.Cases.Select(c => c.FixtureId).ToHashSet(StringComparer.OrdinalIgnoreCase);

        var onlyInBaseline = baseline.Cases.Where(c => !currentIds.Contains(c.FixtureId)).Select(c => c.FixtureId).ToList();
        var onlyInCurrent = current.Cases.Where(c => !baselineCases.ContainsKey(c.FixtureId)).Select(c => c.FixtureId).ToList();
        if (onlyInBaseline.Count > 0 || onlyInCurrent.Count > 0)
        {
            flags.Add("different-case-set");
        }

        var caseDeltas = new List<BenchmarkCaseDelta>();

        foreach (var cur in current.Cases)
        {
            if (!baselineCases.TryGetValue(cur.FixtureId, out var prev)) continue;

            var prevFlags = prev.AllDriftFlags.ToHashSet(StringComparer.OrdinalIgnoreCase);
            var newFlags = cur.AllDriftFlags.Where(f => !prevFlags.Contains(f)).ToList();
            if (newFlags.Count > 0 && !flags.Contains("new-drift-flags"))
            {
                flags.Add("new-drift-flags");
            }

            caseDeltas.Add(new BenchmarkCaseDelta(
                cur.FixtureId,
                cur.FixtureTitle,
                prev.QualityScore,
                cur.QualityScore,
                Math.Round(cur.QualityScore - prev.QualityScore, 1, MidpointRounding.AwayFromZero),
                prev.ElapsedSeconds,
                cur.ElapsedSeconds,
                newFlags));
        }

        return new BenchmarkRunComparison(
            baseline,
            current,
            qualityDelta,
            speedDelta,
            latencyDelta,
            flags,
            caseDeltas,
            onlyInBaseline,
            onlyInCurrent);
    }

    public static double Median(IEnumerable<double> values)
    {
        var sorted = values.Where(v => !double.IsNaN(v) && !double.IsInfinity(v)).OrderBy(v => v).ToList();
        if (sorted.Count == 0) return 0.0;
        int mid = sorted.Count / 2;
        double median = sorted.Count % 2 == 1 ? sorted[mid] : (sorted[mid - 1] + sorted[mid]) / 2.0;
        return Math.Round(median, 2, MidpointRounding.AwayFromZero);
    }
}
