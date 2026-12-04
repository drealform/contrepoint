using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using WonderBuild.Benchmarking.Execution;
using WonderBuild.Benchmarking.Fixtures;
using WonderBuild.Benchmarking.Models;
using WonderBuild.Benchmarking.Persistence;
using WonderBuild.Benchmarking.Scoring;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Orchestration.Schemas;
using WonderBuild.Core.Prompts;
using Xunit;

namespace WonderBuild.Benchmarking.Tests;

public sealed class BenchmarkRejudgeTests
{
    private static readonly ModelProviderConfig Subject = new() { ProfileName = "Neon", ProviderId = "openai", ModelName = "neon" };
    private static readonly ModelProviderConfig Judge = new() { ProfileName = "Hydrogen", ProviderId = "openai", ModelName = "hydrogen" };

    [Fact]
    public async Task Failed_judge_grades_are_redone_on_the_saved_answers_and_the_run_is_saved_again()
    {
        var fixtures = new BenchmarkFixtureLoader().LoadAll();
        bool judgeWorks = false;
        int subjectCalls = 0;
        var repo = new InMemoryBenchmarkRepository();
        var runner = new BenchmarkSuiteRunner(Transport(fixtures, () => judgeWorks, () => subjectCalls++), Catalog(), repo);

        var run = await runner.RunAsync(new BenchmarkRunRequest(Subject, "Low", BenchmarkJudgeMode.DedicatedProfile, Judge, "Medium", fixtures));
        int judged = fixtures.Count(f => f.SupportsSemanticJudge);
        Assert.Equal(judged, run.JudgeFailedCount);
        Assert.Equal("Medium", run.JudgeReasoningEffort);
        int subjectCallsAfterRun = subjectCalls;

        judgeWorks = true;
        var ids = run.Cases.Select(c => c.FixtureId).ToList();
        var result = await runner.RejudgeAsync(run, ids, fixtures, Judge, run.JudgeReasoningEffort);

        Assert.Equal(subjectCallsAfterRun, subjectCalls); // the model is not called again
        Assert.Equal(judged, result.RejudgedCaseIds.Count);
        Assert.Equal(judged, result.RecoveredJudgeFailures);
        Assert.Equal(fixtures.Count - judged, result.Skipped.Count); // hydration cases have no rubric
        Assert.All(result.Skipped, s => Assert.Contains("no rubric", s));
        Assert.Equal(0, result.Run.JudgeFailedCount);
        Assert.True(result.Run.OverallQualityScore >= run.OverallQualityScore);
        Assert.Equal(run.Id, result.Run.Id);
        Assert.Equal(run.ExecutedAtUtc, result.Run.ExecutedAtUtc);
        Assert.Equal(judged, result.Run.RejudgedCaseIds!.Count);
        Assert.DoesNotContain(result.Run.Cases, c => c.AllDriftFlags.Contains("judge_failed"));

        var saved = await repo.GetRunAsync(run.Id);
        Assert.Equal(result.Run.OverallQualityScore, saved!.OverallQualityScore);
        Assert.Single(await repo.ListRunsAsync());
    }

    [Fact]
    public async Task A_good_grade_is_kept_when_the_judge_fails_again_and_a_changed_case_is_skipped()
    {
        var fixtures = new BenchmarkFixtureLoader().LoadAll();
        bool judgeWorks = true;
        var runner = new BenchmarkSuiteRunner(Transport(fixtures, () => judgeWorks, () => { }), Catalog());
        var run = await runner.RunAsync(new BenchmarkRunRequest(Subject, "Low", BenchmarkJudgeMode.DedicatedProfile, Judge, null, fixtures, SaveToRepository: false));
        var judgedId = fixtures.First(f => f.SupportsSemanticJudge).Id;

        judgeWorks = false;
        var result = await runner.RejudgeAsync(run, new[] { judgedId }, fixtures, Judge, null);
        Assert.Empty(result.RejudgedCaseIds);
        Assert.Contains("earlier grade is kept", Assert.Single(result.Skipped));
        Assert.Same(run, result.Run);

        var changed = fixtures.Select(f => f.Id == judgedId ? f with { GoldenAnswer = "{}" } : f).ToList();
        judgeWorks = true;
        var skipped = await runner.RejudgeAsync(run, new[] { judgedId }, changed, Judge, null);
        Assert.Contains("changed since this run", Assert.Single(skipped.Skipped));
    }

    [Fact]
    public async Task A_good_grade_can_be_rejudged_and_keeps_the_run_grade_across_rejudges()
    {
        var fixtures = new BenchmarkFixtureLoader().LoadAll();
        var runner = new BenchmarkSuiteRunner(Transport(fixtures, () => true, () => { }), Catalog(), new InMemoryBenchmarkRepository());
        var run = await runner.RunAsync(new BenchmarkRunRequest(Subject, "Low", BenchmarkJudgeMode.DedicatedProfile, Judge, "Low", fixtures));
        var id = fixtures.First(f => f.SupportsSemanticJudge).Id;
        double original = run.Cases.Single(c => c.FixtureId == id).QualityScore;

        var once = await runner.RejudgeAsync(run, new[] { id }, fixtures, Judge, "Low");
        var twice = await runner.RejudgeAsync(once.Run, new[] { id }, fixtures, Judge, "Low");

        var rejudged = twice.Run.Cases.Single(c => c.FixtureId == id);
        Assert.Equal(original, rejudged.QualityBeforeRejudge);
        Assert.Equal(new[] { id }, twice.Run.RejudgedCaseIds);
        Assert.All(twice.Run.Cases.Where(c => c.FixtureId != id), c => Assert.Null(c.QualityBeforeRejudge));

        var board = BenchmarkLeaderboard.Build(new[] { twice.Run }, fixtures);
        Assert.Equal(1, Assert.Single(board.Entries).RejudgedCases);
    }

    [Fact]
    public void Outliers_are_grades_far_from_the_same_profile_and_level_on_the_same_case()
    {
        var fixtures = new BenchmarkFixtureLoader().LoadAll();
        var caseId = fixtures.First(f => f.SupportsSemanticJudge).Id;

        BenchmarkRunRecord Run(string profile, string level, double quality) => new(
            Guid.NewGuid().ToString("N")[..12], DateTime.UtcNow, profile, "openai", profile, level,
            BenchmarkJudgeMode.DedicatedProfile, "Hydrogen", "hydrogen", false, quality, 5, 1, 1, 1, 1, 1, 0, 0, 0, 0, string.Empty,
            new List<BenchmarkCategoryScore>(),
            new[]
            {
                new BenchmarkCaseResult(caseId, "t", BenchmarkCategory.PlanGoal, "C#", true, null, 1, 1, 1, 1, 1, 0, 5,
                    new BenchmarkMechanicalResult(true, false, 10, null, Array.Empty<BenchmarkCheckOutcome>(), Array.Empty<string>()),
                    new BenchmarkJudgeResult(true, quality, Array.Empty<BenchmarkCriterionGrade>(), Array.Empty<string>(), string.Empty, 0, 0, 0),
                    quality, Array.Empty<string>(), "{}", fixtures.First(f => f.Id == caseId).GoldenAnswer)
            });

        var history = new[] { Run("Neon", "Low", 8.0), Run("Neon", "Low", 7.6), Run("Neon", "High", 2.0), Run("Luna", "Low", 2.0) };

        var low = Run("Neon", "Low", 3.0);
        var outlier = Assert.Single(BenchmarkOutliers.Find(low, history.Append(low))).Value;
        Assert.True(outlier.IsLow);
        Assert.Equal(7.8, outlier.TypicalQuality);
        Assert.Equal(2, outlier.OtherRuns);

        Assert.Empty(BenchmarkOutliers.Find(Run("Neon", "Low", 6.5), history)); // within the gap
        Assert.Empty(BenchmarkOutliers.Find(Run("Neon", "High", 9.0), history)); // only one other High run
    }

    private static IPromptCatalog Catalog()
    {
        var catalog = PromptCatalogService.LoadDefaults();
        OrchestrationToolInitializer.Register(catalog);
        return catalog;
    }

    private static BenchmarkTransportDelegate Transport(IReadOnlyList<BenchmarkFixture> fixtures, Func<bool> judgeWorks, Action onSubjectCall) =>
        (profile, effort, messages, spec, phaseName, ct) =>
        {
            var fixture = fixtures.First(f => phaseName.Contains(f.Id, StringComparison.Ordinal));
            if (phaseName.StartsWith("Benchmark Judge", StringComparison.Ordinal))
            {
                if (!judgeWorks())
                {
                    return Task.FromResult(new BenchmarkTransportResponse(false, string.Empty, 90, 90, 0, 0, 0, 0, "Request timed out"));
                }
                string quote = Regex.Match(fixture.GoldenAnswer, "[A-Za-z]{5,}").Value;
                string criteria = string.Join(",", (fixture.Rubric ?? Array.Empty<BenchmarkRubricCriterion>())
                    .Select(r => $"{{\"id\":\"{r.Id}\",\"verdict\":\"Pass\",\"reason\":\"Has `{quote}`.\"}}"));
                return Task.FromResult(new BenchmarkTransportResponse(true, $"{{\"criteria\":[{criteria}],\"drift_flags\":[],\"summary\":\"ok\"}}", 3, 0.5, 90, 2500, 250, 0));
            }

            onSubjectCall();
            return Task.FromResult(new BenchmarkTransportResponse(true, fixture.GoldenAnswer, 5, 0.8, 110, 6000, 900, 0));
        };
}
