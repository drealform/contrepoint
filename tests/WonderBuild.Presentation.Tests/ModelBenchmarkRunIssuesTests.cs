using System;
using System.Linq;
using System.Threading.Tasks;
using WonderBuild.Benchmarking.Execution;
using WonderBuild.Benchmarking.Fixtures;
using WonderBuild.Benchmarking.Models;
using WonderBuild.Benchmarking.Scoring;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Orchestration.Schemas;
using WonderBuild.Core.Prompts;
using WonderBuild.Presentation.ViewModels;
using Xunit;

namespace WonderBuild.Presentation.Tests;

public sealed class ModelBenchmarkRunIssuesTests
{
    [Fact]
    public void Answers_are_indented_for_display_only_when_they_are_json()
    {
        string indented = ModelBenchmarkViewModel.IndentJsonForDisplay("{\"level\":\"Low\",\"notes\":\"a \\\"quoted\\\" <b>\",\"risks\":[]}");
        Assert.Equal("{\n  \"level\": \"Low\",\n  \"notes\": \"a \\\"quoted\\\" <b>\",\n  \"risks\": []\n}", indented.ReplaceLineEndings("\n"));

        string fenced = ModelBenchmarkViewModel.IndentJsonForDisplay("```json\n{\"a\":1}\n```");
        Assert.Equal("{\n  \"a\": 1\n}", fenced.ReplaceLineEndings("\n"));

        Assert.Equal("not json {", ModelBenchmarkViewModel.IndentJsonForDisplay("not json {"));
        Assert.Equal("{\"broken\":", ModelBenchmarkViewModel.IndentJsonForDisplay("{\"broken\":"));
        Assert.Equal(string.Empty, ModelBenchmarkViewModel.IndentJsonForDisplay(null));
    }

    [Fact]
    public void Leaderboard_rows_show_the_ranked_metric_and_the_weakest_run_only_with_several_runs()
    {
        var entry = new BenchmarkLeaderboardEntry(1, "Luna", "luna-pro", "High", 3, 7.4, 6.1, 8.2, 5.5, 4.0, 12.34, false,
            new[] { "Hydrogen" }, new DateTime(2026, 11, 29, 12, 0, 0, DateTimeKind.Utc));

        var quality = ModelBenchmarkViewModel.ToLeaderboardRow(entry, BenchmarkLeaderboardMetric.Quality);
        Assert.Equal("7.4", quality.ValueText);
        Assert.Equal(6.1, quality.Low);
        Assert.Equal(0.74, quality.ValueFraction, 3);
        Assert.Equal("High · luna-pro", quality.Detail);
        Assert.Equal("3 runs · 12.3 s", quality.Note);
        Assert.Contains("6.1–8.2 across 3 runs", quality.Tooltip);

        var speed = ModelBenchmarkViewModel.ToLeaderboardRow(entry, BenchmarkLeaderboardMetric.Speed);
        Assert.Equal("5.5", speed.ValueText);
        Assert.Equal(4.0, speed.Low);

        var combined = ModelBenchmarkViewModel.ToLeaderboardRow(entry with { AverageCombined = 6.8, LowestCombined = 5.9 }, BenchmarkLeaderboardMetric.Combined);
        Assert.Equal("6.8", combined.ValueText);
        Assert.Equal(5.9, combined.Low);
        Assert.Contains("Combined 6.8", combined.Tooltip);

        var single = ModelBenchmarkViewModel.ToLeaderboardRow(entry with { RunCount = 1, AnySelfJudged = true }, BenchmarkLeaderboardMetric.Quality);
        Assert.Null(single.Low);
        Assert.Equal(0, single.LowFraction);
        Assert.Equal("1 run · 12.3 s · self-judged", single.Note);
        Assert.EndsWith("· 2 rejudged", ModelBenchmarkViewModel.ToLeaderboardRow(entry with { RejudgedCases = 2 }, BenchmarkLeaderboardMetric.Quality).Note);

        string note = ModelBenchmarkViewModel.BuildLeaderboardNote(new BenchmarkLeaderboardResult(
            Array.Empty<BenchmarkLeaderboardEntry>(), 0, new[] { "2 runs with provider errors" }));
        Assert.StartsWith("No saved run counts yet", note);
        Assert.EndsWith("Left out: 2 runs with provider errors.", note);
    }

    [Fact]
    public async Task Provider_failures_are_explained_with_the_first_error_and_a_clean_run_has_no_issues()
    {
        var catalog = PromptCatalogService.LoadDefaults();
        OrchestrationToolInitializer.Register(catalog);
        var fixtures = new BenchmarkFixtureLoader().LoadAll().Take(3).ToList();
        var subject = new ModelProviderConfig { ProfileName = "Neon", ProviderId = "openai", ModelName = "neon" };

        int call = 0;
        BenchmarkTransportDelegate transport = (p, e, m, s, ph, ct) =>
        {
            var fixture = fixtures.First(f => ph.Contains(f.Id, StringComparison.Ordinal));
            bool fail = ++call == 2;
            return Task.FromResult(fail
                ? new BenchmarkTransportResponse(false, string.Empty, 5.6, 5.6, 0, 0, 0, 0, "Provider rejected the request (HTTP 503): Menu item 'Thinking level' not found")
                : new BenchmarkTransportResponse(true, fixture.GoldenAnswer, 3.0, 0.5, 100, 1000, 100, 0));
        };

        var runner = new BenchmarkSuiteRunner(transport, catalog);
        var run = await runner.RunAsync(new BenchmarkRunRequest(subject, "Low", BenchmarkJudgeMode.MechanicalOnly, null, null, fixtures));

        string issues = ModelBenchmarkViewModel.BuildRunIssuesText(run);
        Assert.Contains("1 of 3 case(s) got no answer from the provider", issues);
        Assert.Contains("Menu item 'Thinking level' not found", issues);

        call = 100; // nothing fails
        var clean = await runner.RunAsync(new BenchmarkRunRequest(subject, "Low", BenchmarkJudgeMode.MechanicalOnly, null, null, fixtures));
        Assert.Equal(string.Empty, ModelBenchmarkViewModel.BuildRunIssuesText(clean));
    }
}
