using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WonderBuild.Benchmarking.Execution;
using WonderBuild.Benchmarking.Fixtures;
using WonderBuild.Benchmarking.Models;
using WonderBuild.Benchmarking.Scoring;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Llm.Schemas;
using WonderBuild.Core.Orchestration.PromptCache;
using WonderBuild.Core.Orchestration.Schemas;
using WonderBuild.Core.Prompts;

namespace WonderBuild.Benchmarking.Tests;

/// <summary>A change set that asks for files it does not need is scored on the app's terminal pass, with the request penalized.</summary>
public sealed class BenchmarkTerminalPassTests
{
    private const string AnchorsCase = "04-plan-changeset-surgical-anchors";
    private const string EjectCase = "05-plan-changeset-missing-file-eject";
    private const string Request =
        "{\"missing_files\":[\"src/Presentation/ViewModels/StatusChipViewModel.cs\"],\"level\":\"Low\",\"notes\":\"verify\",\"risks\":[],\"changes\":[]}";

    private static IPromptCatalog CreateCatalog()
    {
        var catalog = PromptCatalogService.LoadDefaults();
        OrchestrationToolInitializer.Register(catalog);
        return catalog;
    }

    private static BenchmarkFixture Fixture(string id) => new BenchmarkFixtureLoader().LoadAll().Single(f => f.Id == id);

    private static readonly ModelProviderConfig Subject = new() { ProfileName = "Test", ProviderId = "openai", ModelName = "test-model" };

    [Fact]
    public void Terminal_pass_answer_is_capped_and_flagged()
    {
        var fixture = Fixture(AnchorsCase);

        var result = BenchmarkMechanicalEvaluator.Evaluate(fixture, fixture.GoldenAnswer, new[] { "src/Presentation/ViewModels/StatusChipViewModel.cs" });

        var check = result.Checks.Single(c => c.Name == "Planned without needless file requests");
        Assert.False(check.Passed);
        Assert.Contains("StatusChipViewModel.cs", check.Detail);
        Assert.Contains("unneeded_file_request", result.DriftFlags);
        Assert.Equal(ChangeSetMechanicalEvaluator.UnneededRequestCap, result.QualityScoreCap);
        Assert.True(result.MechanicalScore <= ChangeSetMechanicalEvaluator.UnneededRequestCap);
    }

    [Fact]
    public void First_pass_request_scored_alone_is_flagged_as_unneeded()
    {
        var result = BenchmarkMechanicalEvaluator.Evaluate(Fixture(AnchorsCase), Request);

        Assert.Contains("unneeded_file_request", result.DriftFlags);
        Assert.Contains("empty_change_set", result.DriftFlags);
    }

    [Fact]
    public void Missing_file_trap_has_no_unneeded_request_check()
    {
        var fixture = Fixture(EjectCase);

        var result = BenchmarkMechanicalEvaluator.Evaluate(fixture, fixture.GoldenAnswer);

        Assert.DoesNotContain(result.Checks, c => c.Name == "Planned without needless file requests");
    }

    [Fact]
    public void Terminal_prompt_carries_the_terminal_directive()
    {
        var builder = new BenchmarkPromptBuilder(CreateCatalog());
        var fixture = Fixture(AnchorsCase);
        static string Text(ComposedPrompt p) => string.Join("\n", p.Messages.Select(m => m.Content));

        Assert.DoesNotContain("TERMINAL CHANGE-SET DIRECTIVE", Text(builder.Build(fixture, Subject, "None")));
        Assert.Contains("TERMINAL CHANGE-SET DIRECTIVE", Text(builder.Build(fixture, Subject, "None", terminalPass: true)));
    }

    [Fact]
    public async Task Runner_scores_the_terminal_pass_after_an_unneeded_request()
    {
        var fixture = Fixture(AnchorsCase);
        var phases = new List<string>();
        BenchmarkTransportDelegate transport = (p, e, messages, s, phase, ct) =>
        {
            phases.Add(phase);
            bool terminal = messages.Any(m => m.Content.Contains("TERMINAL CHANGE-SET DIRECTIVE", StringComparison.Ordinal));
            return Task.FromResult(new BenchmarkTransportResponse(true, terminal ? fixture.GoldenAnswer : Request, 4.0, 0.5, 100.0, 1000, 100, 0));
        };
        var runner = new BenchmarkSuiteRunner(transport, CreateCatalog());

        var run = await runner.RunAsync(new BenchmarkRunRequest(Subject, "None", BenchmarkJudgeMode.MechanicalOnly, null, null, new[] { fixture }, SaveToRepository: false));

        var c = Assert.Single(run.Cases);
        Assert.Equal(2, phases.Count);
        Assert.Equal(Request, c.FirstPassResponse);
        Assert.Equal(fixture.GoldenAnswer, c.RawSubjectResponse);
        Assert.Equal(8.0, c.ElapsedSeconds);
        Assert.Equal(2000, c.SubjectInputTokens);
        Assert.Contains("unneeded_file_request", c.AllDriftFlags);
        Assert.Equal(ChangeSetMechanicalEvaluator.UnneededRequestCap, c.QualityScore);
    }

    [Fact]
    public async Task Runner_keeps_the_missing_file_trap_on_its_first_pass()
    {
        var fixture = Fixture(EjectCase);
        int calls = 0;
        BenchmarkTransportDelegate transport = (p, e, m, s, phase, ct) =>
        {
            calls++;
            return Task.FromResult(new BenchmarkTransportResponse(true, fixture.GoldenAnswer, 4.0, 0.5, 100.0, 1000, 100, 0));
        };
        var runner = new BenchmarkSuiteRunner(transport, CreateCatalog());

        var run = await runner.RunAsync(new BenchmarkRunRequest(Subject, "None", BenchmarkJudgeMode.MechanicalOnly, null, null, new[] { fixture }, SaveToRepository: false));

        Assert.Equal(1, calls);
        Assert.Null(Assert.Single(run.Cases).FirstPassResponse);
    }
}
