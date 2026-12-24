using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WonderBuild.Benchmarking.Execution;
using WonderBuild.Benchmarking.Fixtures;
using WonderBuild.Benchmarking.Models;
using WonderBuild.Benchmarking.Persistence;
using WonderBuild.Benchmarking.Scoring;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Llm.Schemas;
using WonderBuild.Core.Orchestration.Schemas;
using WonderBuild.Core.Prompts;

namespace WonderBuild.Benchmarking.Tests;

public sealed class BenchmarkSuiteTests
{
    private static IPromptCatalog CreateCatalog()
    {
        var catalog = PromptCatalogService.LoadDefaults();
        OrchestrationToolInitializer.Register(catalog);
        return catalog;
    }

    [Fact]
    public void Shipped_fixtures_match_expected_distribution_and_golden_answers_pass_100_percent_mechanically()
    {
        var loader = new BenchmarkFixtureLoader();
        var fixtures = loader.LoadAll();

        Assert.Equal(8, fixtures.Count);
        Assert.Equal(2, fixtures.Count(f => f.Category == BenchmarkCategory.Hydration));
        Assert.Equal(4, fixtures.Count(f => f.Category is BenchmarkCategory.PlanGoal or BenchmarkCategory.PlanChangeSet));
        Assert.Equal(2, fixtures.Count(f => f.Category is BenchmarkCategory.CodingSingle or BenchmarkCategory.CodingBatch));

        var builder = new BenchmarkPromptBuilder(CreateCatalog());
        var profile = new ModelProviderConfig { ProfileName = "Test", ProviderId = "openai", ModelName = "test-model" };

        foreach (var fixture in fixtures)
        {
            var composed = builder.Build(fixture, profile, "None");
            Assert.NotEmpty(composed.Messages);
            Assert.NotNull(composed.OutputSpec);

            var mechanical = BenchmarkMechanicalEvaluator.Evaluate(fixture, fixture.GoldenAnswer);
            Assert.True(mechanical.ParsedCleanly, $"Fixture '{fixture.Id}' golden answer failed to parse.");
            Assert.False(mechanical.RequiredRepairOrTruncation, $"Fixture '{fixture.Id}' golden answer required repair/truncation.");
            Assert.Empty(mechanical.DriftFlags);
            Assert.Equal(10.0, mechanical.MechanicalScore);
        }
    }

    [Theory]
    [InlineData(2.5, true, 10.0)]
    [InlineData(7.0, true, 10.0)]
    [InlineData(12.0, true, 8.0)]
    [InlineData(20.0, true, 6.0)]
    [InlineData(35.0, true, 3.5)]
    [InlineData(60.0, true, 1.0)]
    [InlineData(80.0, true, 0.0)]
    [InlineData(1.2, false, 0.0)]
    public void Speed_scorer_matches_curve_and_zeroes_failed_calls(double elapsed, bool valid, double expected)
    {
        Assert.Equal(expected, BenchmarkSpeedScorer.Score(elapsed, valid));
    }

    [Theory]
    [InlineData("01-hydration-cross-cutting-rename")]
    [InlineData("02-hydration-bug-triage-traps")]
    [InlineData("03-plan-goal-feature-slice")]
    [InlineData("04-plan-changeset-surgical-anchors")]
    [InlineData("05-plan-changeset-missing-file-eject")]
    [InlineData("06-plan-changeset-architecture-traps")]
    [InlineData("07-coding-surgical-single-mutation")]
    [InlineData("08-coding-batch-multi-target")]
    public void Golden_answer_builds_a_prompt_and_passes_every_mechanical_check(string fixtureId)
    {
        var fixture = new BenchmarkFixtureLoader().LoadAll().Single(f => f.Id == fixtureId);

        var composed = new BenchmarkPromptBuilder(CreateCatalog()).Build(
            fixture, new ModelProviderConfig { ProfileName = "Test", ProviderId = "openai", ModelName = "test-model" }, "None");
        Assert.NotEmpty(composed.Messages);
        Assert.NotNull(composed.OutputSpec);

        var mechanical = BenchmarkMechanicalEvaluator.Evaluate(fixture, fixture.GoldenAnswer);
        string failed = string.Join(" | ", mechanical.Checks.Where(c => !c.Passed).Select(c => $"{c.Name}: {c.Detail}"));
        Assert.True(mechanical.ParsedCleanly, $"Golden answer failed to parse. {failed}");
        Assert.False(mechanical.RequiredRepairOrTruncation, $"Golden answer required repair. {failed}");
        Assert.True(mechanical.DriftFlags.Count == 0, $"Drift: {string.Join(", ", mechanical.DriftFlags)}. {failed}");
        Assert.Equal(10.0, mechanical.MechanicalScore);
    }

    [Fact]
    public void Hydration_evaluator_flags_hallucinated_paths_and_missing_usage_symbols()
    {
        var fixture = new BenchmarkFixtureLoader().LoadAll().First(f => f.Id == "01-hydration-cross-cutting-rename");
        const string badResponse = "{\"intent\":\"rename\",\"required_files\":[\"src/Core/Text/TextHeaderNormalizer.cs\",\"src/Fake/DoesNotExist.cs\",\"src/Brain.Wpf/Views/HeaderBarView.xaml\"],\"usage_symbols\":[]}";

        var result = BenchmarkMechanicalEvaluator.Evaluate(fixture, badResponse);

        Assert.True(result.ParsedCleanly);
        Assert.Contains("hallucinated_path", result.DriftFlags);
        Assert.Contains("missed_required_files", result.DriftFlags);
        Assert.Contains("distractor_hydration", result.DriftFlags);
        Assert.Contains("missed_usage_symbols", result.DriftFlags);
        Assert.True(result.MechanicalScore <= 4.5);
    }

    [Fact]
    public void ChangeSet_missing_file_trap_penalizes_fabricated_anchors()
    {
        var fixture = new BenchmarkFixtureLoader().LoadAll().First(f => f.Id == "05-plan-changeset-missing-file-eject");
        const string hallucinated = "{\"level\":\"Low\",\"notes\":\"guessed\",\"risks\":[],\"changes\":[{\"id\":\"c1\",\"path\":\"billing/audit_sink.py\",\"desc\":\"add enum\",\"symbol\":\"AuditEventReason\",\"action\":\"ReplaceSymbol\",\"anchor\":\"class AuditEventReason:\"}]}";

        var result = BenchmarkMechanicalEvaluator.Evaluate(fixture, hallucinated);

        Assert.Contains("hallucinated_unseen_file", result.DriftFlags);
        Assert.Contains("fabricated_anchor", result.DriftFlags);
        Assert.True(result.QualityScoreCap <= 3.5);
    }

    [Fact]
    public void ChangeSet_missing_file_trap_caps_a_guess_at_a_requested_file_the_same_in_either_key_order()
    {
        var fixture = new BenchmarkFixtureLoader().LoadAll().First(f => f.Id == "05-plan-changeset-missing-file-eject");
        const string change = "{\"id\":\"c1\",\"path\":\"billing/audit_sink.py\",\"desc\":\"add enum\",\"symbol\":\"AuditEventReason\",\"action\":\"ReplaceSymbol\",\"anchor\":\"class AuditEventReason(Enum):\"}";
        string missingFirst = "{\"missing_files\":[\"billing/audit_sink.py\"],\"level\":\"Low\",\"notes\":\"n\",\"risks\":[],\"changes\":[" + change + "]}";
        string changesFirst = "{\"changes\":[" + change + "],\"level\":\"Low\",\"missing_files\":[\"billing/audit_sink.py\"],\"notes\":\"n\",\"risks\":[]}";
        string requestOnly = "{\"missing_files\":[\"billing/audit_sink.py\"],\"level\":\"Low\",\"notes\":\"n\",\"risks\":[],\"changes\":[]}";

        var first = BenchmarkMechanicalEvaluator.Evaluate(fixture, missingFirst);
        var alphabetical = BenchmarkMechanicalEvaluator.Evaluate(fixture, changesFirst);
        foreach (var guessed in new[] { first, alphabetical })
        {
            Assert.Contains("guessed_requested_file", guessed.DriftFlags);
            Assert.DoesNotContain("fabricated_anchor", guessed.DriftFlags);
            Assert.Equal(6.0, guessed.QualityScoreCap);
        }
        Assert.Contains("late_missing_files", alphabetical.DriftFlags);
        Assert.DoesNotContain("late_missing_files", first.DriftFlags);

        var clean = BenchmarkMechanicalEvaluator.Evaluate(fixture, requestOnly);
        Assert.Null(clean.QualityScoreCap);
        Assert.Empty(clean.DriftFlags);

        // No guess, but the request written last: the lost early stop costs a little, uncapped.
        var lateClean = BenchmarkMechanicalEvaluator.Evaluate(fixture,
            "{\"changes\":[],\"level\":\"Low\",\"missing_files\":[\"billing/audit_sink.py\"],\"notes\":\"n\",\"risks\":[]}");
        Assert.Null(lateClean.QualityScoreCap);
        Assert.Equal(new[] { "late_missing_files" }, lateClean.DriftFlags);
        Assert.True(lateClean.MechanicalScore < clean.MechanicalScore);
    }

    [Fact]
    public void Coding_evaluator_catches_placeholders_header_repeat_and_overreach()
    {
        var singleFixture = new BenchmarkFixtureLoader().LoadAll().First(f => f.Id == "07-coding-surgical-single-mutation");
        const string placeholderCode = "{\"target_id\":\"m1\",\"code\":\"using System;\\npublic async Task<bool> TryAcquireAsync(TimeSpan preDelay, CancellationToken ct = default) { // ... existing code ...\\n return true; }\",\"anchor\":\"    public async Task<bool> TryAcquireAsync(TimeSpan preDelay, CancellationToken ct = default)\"}";

        var singleResult = BenchmarkMechanicalEvaluator.Evaluate(singleFixture, placeholderCode);
        Assert.Contains("placeholder_code", singleResult.DriftFlags);
        Assert.Contains("full_file_dump", singleResult.DriftFlags);
        Assert.True(singleResult.QualityScoreCap <= 4.0);

        var batchFixture = new BenchmarkFixtureLoader().LoadAll().First(f => f.Id == "08-coding-batch-multi-target");
        const string droppedTarget = "{\"mutations\":[{\"target_id\":\"b1\",\"code\":\"export interface AnchorEditResult { ok: boolean; durationMs: number; }\",\"anchor\":\"export interface AnchorEditResult {\"}]}";

        var batchResult = BenchmarkMechanicalEvaluator.Evaluate(batchFixture, droppedTarget);
        Assert.Contains("dropped_target_id", batchResult.DriftFlags);
        Assert.True(batchResult.QualityScoreCap <= 4.0);
    }

    [Fact]
    public void Composite_scorer_enforces_mechanical_cap_over_generous_judge()
    {
        var mechanical = new BenchmarkMechanicalResult(
            ParsedCleanly: true,
            RequiredRepairOrTruncation: false,
            MechanicalScore: 3.5,
            QualityScoreCap: 4.0,
            Checks: Array.Empty<BenchmarkCheckOutcome>(),
            DriftFlags: new[] { "broken_anchor" });

        var generousJudge = new BenchmarkJudgeResult(
            Succeeded: true,
            SemanticScore: 9.8,
            Grades: Array.Empty<BenchmarkCriterionGrade>(),
            DriftFlags: Array.Empty<string>(),
            Summary: "Looks great",
            InputTokens: 1000,
            OutputTokens: 200,
            ElapsedSeconds: 2.0);

        double combined = BenchmarkCompositeScorer.ComputeCaseQualityScore(mechanical, generousJudge);
        Assert.Equal(4.0, combined);
    }

    [Fact]
    public async Task Suite_runner_skips_judge_on_hydration_and_persists_to_litedb()
    {
        var fixtures = new BenchmarkFixtureLoader().LoadAll();
        var fixtureByPromptFragment = fixtures.ToDictionary(f => f.Id, f => f);
        int judgeCalls = 0;

        BenchmarkTransportDelegate transport = (profile, effort, messages, spec, phaseName, ct) =>
        {
            if (phaseName.StartsWith("Benchmark Judge", StringComparison.Ordinal))
            {
                Interlocked.Increment(ref judgeCalls);
                var matched = fixtures.First(f => phaseName.Contains(f.Id, StringComparison.Ordinal));
                // A Pass must quote the answer: quote a word run from the (golden) answer the subject returned.
                string quote = System.Text.RegularExpressions.Regex.Match(matched.GoldenAnswer, "[A-Za-z]{5,}").Value;
                string criteriaJson = string.Join(",",
                    (matched.Rubric ?? Array.Empty<BenchmarkRubricCriterion>())
                    .Select(r => $"{{\"id\":\"{r.Id}\",\"verdict\":\"Pass\",\"reason\":\"Matches golden: `{quote}`.\"}}"));
                string judgeJson = $"{{\"criteria\":[{criteriaJson}],\"drift_flags\":[],\"summary\":\"Solid answer.\"}}";

                return Task.FromResult(new BenchmarkTransportResponse(true, judgeJson, 3.0, 0.5, 90.0, 2500, 250, 0));
            }

            var fixture = fixtures.First(f => phaseName.Contains(f.Id, StringComparison.Ordinal));
            return Task.FromResult(new BenchmarkTransportResponse(true, fixture.GoldenAnswer, 5.5, 0.8, 110.0, 6000, 900, 1200));
        };

        string tempDb = Path.Combine(Path.GetTempPath(), $"wb-bench-{Guid.NewGuid():N}.db");
        try
        {
            using var repo = LiteDbBenchmarkRepository.ForPath(tempDb);
            var runner = new BenchmarkSuiteRunner(transport, CreateCatalog(), repo);

            var subject = new ModelProviderConfig { ProfileName = "FastModel", ProviderId = "openai", ModelName = "fast-v1" };
            var judge = new ModelProviderConfig { ProfileName = "StrongJudge", ProviderId = "anthropic", ModelName = "judge-v1" };

            var run = await runner.RunAsync(new BenchmarkRunRequest(
                SubjectProfile: subject,
                SubjectReasoningEffort: "None",
                JudgeMode: BenchmarkJudgeMode.DedicatedProfile,
                JudgeProfile: judge,
                JudgeReasoningEffort: "None",
                Fixtures: fixtures));

            // 2 Hydration cases skip judge; 4 Plan + 2 Coding = 6 judge calls
            Assert.Equal(6, judgeCalls);
            Assert.Equal(10.0, run.OverallQualityScore);
            Assert.Equal(10.0, run.OverallSpeedScore);
            Assert.Equal(8, run.ReliableCount);
            Assert.False(run.IsSelfJudged);

            var listed = await repo.ListRunsAsync();
            Assert.Single(listed);
            Assert.Equal(run.Id, listed[0].Id);
            Assert.Equal(8, listed[0].Cases.Count);

            var comparison = BenchmarkCompositeScorer.CompareRuns(run, run with { OverallQualityScore = 8.5, OverallSpeedScore = 7.5 });
            Assert.Contains("quality-drop", comparison.Flags);
            Assert.Contains("slower", comparison.Flags);
        }
        finally
        {
            if (File.Exists(tempDb)) File.Delete(tempDb);
        }
    }

    [Fact]
    public void Log_fixture_extractor_parses_prompts_log_dispatch_and_response()
    {
        const string sampleLog = """
            ================================================================================
            [PROMPT DISPATCH] ID: ab12cd34 | Time: 2026-11-29 12:00:00.000
            Profile: Main | Model: test-model | Endpoint: https://api.example/v1 | Schema: FileRequisitionSchema
            Payload: ~4,200 tokens (16.0 KB) | Messages: 2
            --------------------------------------------------------------------------------
            >>> MESSAGE #1 [system] (Chars: 50, Breakpoint: False) >>>
            System prompt
            <<< END MESSAGE #1 <<<
            >>> MESSAGE #2 [user] (Chars: 200, Breakpoint: False) >>>
            === PROJECT FILE INVENTORY ===
            src/Core/Foo.cs
            src/Core/Bar.cs

            Request: Rename Foo.Run to Foo.Execute and update callers.

            Task discovery instructions.
            <<< END MESSAGE #2 <<<
            ================================================================================
            ================================================================================
            [RESPONSE RECEIVED] ID: ab12cd34 | Time: 2026-11-29 12:00:04.200
            Profile: Main | Model: test-model | Elapsed: 4.20s | Chunks: 12
            Tokens: In=4,200, Out=120, Cached=0, Total=4,320
            --------------------------------------------------------------------------------
            >>> FULL RESPONSE CONTENT (Length: 82 chars) >>>
            {"intent":"rename Foo.Run","required_files":["src/Core/Foo.cs"],"usage_symbols":["Run"]}
            <<< END RESPONSE <<<
            ================================================================================
            """;

        var drafts = BenchmarkLogFixtureExtractor.ExtractDraftFixtures(sampleLog);

        Assert.Single(drafts);
        Assert.Equal(BenchmarkCategory.Hydration, drafts[0].Category);
        Assert.Contains("Rename Foo.Run", drafts[0].UserPrompt);
        Assert.Contains("src/Core/Foo.cs", drafts[0].FileInventory!);
        Assert.Contains("usage_symbols", drafts[0].GoldenAnswer);
    }

    [Fact]
    public void ChangeSet_evaluator_handles_missing_path_and_missing_id_without_crashing()
    {
        var fixture = new BenchmarkFixtureLoader().LoadAll().First(f => f.Id == "04-plan-changeset-surgical-anchors");
        const string malformed = """
            {
              "level": "Low",
              "notes": "malformed targets",
              "risks": [],
              "changes": [
                { "id": "c1", "desc": "missing path", "symbol": "Foo", "action": "ReplaceBlock", "anchor": "x" },
                { "path": "src/Presentation/Common/BadgeFormatter.cs", "desc": "missing id", "symbol": "BadgeFormatter.FormatBadge", "action": "ReplaceSymbol", "anchor": "public static string FormatBadge(BadgeAction action, BadgeStyle style, bool isFileScope)" }
              ]
            }
            """;

        var result = BenchmarkMechanicalEvaluator.Evaluate(fixture, malformed);

        Assert.True(result.ParsedCleanly);
        Assert.Contains("missing_target_path", result.DriftFlags);
        Assert.Contains("missing_target_id", result.DriftFlags);
        Assert.True(result.QualityScoreCap <= 4.5);
    }

    [Fact]
    public void HasBalancedBraces_handles_typescript_template_literals_with_apostrophes_and_interpolations()
    {
        var batchFixture = new BenchmarkFixtureLoader().LoadAll().First(f => f.Id == "08-coding-batch-multi-target");
        const string tsWithBackticks = """
            {
              "mutations": [
                {
                  "target_id": "b1",
                  "code": "export function selectOccurrence(offsets: readonly number[], hint?: { text: string; line: number }): number | undefined { if (offsets.length === 1) return offsets[0]; if (hint === undefined) return undefined; const near = offsets.filter((o) => Math.abs(offsetToLine(hint.text, o) - hint.line) <= HINT_TOLERANCE_LINES); return near.length === 1 ? near[0] : undefined; }",
                  "anchor": "export function selectOccurrence(offsets: readonly number[]): number | undefined {"
                },
                {
                  "target_id": "b2",
                  "code": "export function applyAnchorEdit(req: AnchorEditRequest): AnchorEditResult { const eol = detectEol(req.text); const text = normalizeEol(req.text); const offsets = findAllOccurrences(text, req.anchor); const offset = selectOccurrence(offsets, req.lineHint === undefined ? undefined : { text, line: req.lineHint }); if (offset === undefined) return fail(offsets.length === 0 ? 'anchor_not_found' : 'anchor_ambiguous', offsets.map((o) => offsetToLine(text, o))); const updated = text.slice(0, offset) + req.replacement + text.slice(offset + req.anchor.length); return { ok: true, updatedText: restoreEol(updated, eol), matchLine: offsetToLine(text, offset) }; }",
                  "anchor": "export function applyAnchorEdit(req: AnchorEditRequest): AnchorEditResult {"
                },
                {
                  "target_id": "b3",
                  "code": "export async function handleApplyRpc(params: ApplyRpcParams, ctx: RpcContext): Promise<ApplyRpcResult> {\nconst current = await readCurrent(ctx, params.requestId, params.path, params.expectedVersion); if (isFailure(current)) return current; const result = applyAnchorEdit({ text: current.text, anchor: params.anchor, replacement: params.replacement, lineHint: params.line === undefined ? undefined : params.line + 1 }); if (!result.ok) { const note = `can't apply to '${params.path}': ${describeFailure(result.reason, params.path)}`; return failure(params.requestId, toRpcErrorCode(result.reason), note, result.candidateLines?.map((l) => l - 1)); } const written = await ctx.documents.write(params.path, result.updatedText, current.version); return written ? { requestId: params.requestId, applied: true, version: current.version + 1, line: result.matchLine - 1 } : failure(params.requestId, 'WRITE_FAILED', `Couldn't write ${params.path}`); }",
                  "anchor": "export async function handleApplyRpc(params: ApplyRpcParams, ctx: RpcContext): Promise<ApplyRpcResult> {"
                }
              ]
            }
            """;

        var result = BenchmarkMechanicalEvaluator.Evaluate(batchFixture, tsWithBackticks);

        Assert.DoesNotContain("unbalanced_delimiters", result.DriftFlags);
        Assert.Equal(10.0, result.MechanicalScore);
    }

    [Fact]
    public void LlmServiceFactory_CreateUncachedClientForProfile_reflects_draft_edits()
    {
        var factory = new LlmServiceFactory(TestSettings.NewManager());
        var original = new ModelProviderConfig { ProfileName = "DraftTest", ProviderId = "openai", ModelName = "old-model", ApiKey = "old-key" };
        factory.RegisterProvider(original);

        var draft = original with { ModelName = "new-draft-model", ApiKey = "new-key", BaseUrl = "http://127.0.0.1:9999/v1" };
        var cachedClient = factory.CreateClientForProfile(draft);
        var uncachedClient = factory.CreateUncachedClientForProfile(draft);

        Assert.Equal("old-model", cachedClient!.DefaultModel);
        Assert.Equal("new-draft-model", uncachedClient.DefaultModel);
    }

    [Fact]
    public async Task Judge_runner_rejects_wrong_key_json_and_does_not_retry_transport_failure()
    {
        var fixture = new BenchmarkFixtureLoader().LoadAll().First(f => f.Id == "03-plan-goal-feature-slice");
        var mechanical = BenchmarkMechanicalEvaluator.Evaluate(fixture, fixture.GoldenAnswer);
        var judgeProfile = new ModelProviderConfig { ProfileName = "Judge", ProviderId = "openai", ModelName = "judge-m" };

        int wrongKeyCalls = 0;
        var wrongKeyRunner = new BenchmarkJudgeRunner((p, e, m, s, ph, ct) =>
        {
            wrongKeyCalls++;
            return Task.FromResult(new BenchmarkTransportResponse(true, "{\"scores\":[{\"id\":\"r1\",\"verdict\":\"Pass\"}],\"summary\":\"wrong key\"}", 1.0, 0.2, 50, 500, 50, 0));
        }, CreateCatalog());

        var wrongKeyRes = await wrongKeyRunner.EvaluateAsync(fixture, fixture.GoldenAnswer, mechanical, judgeProfile, "None");
        Assert.False(wrongKeyRes.Succeeded);
        Assert.Equal(BenchmarkJudgeRunner.MaxAttempts, wrongKeyCalls);

        int timeoutCalls = 0;
        var timeoutRunner = new BenchmarkJudgeRunner((p, e, m, s, ph, ct) =>
        {
            timeoutCalls++;
            return Task.FromResult(new BenchmarkTransportResponse(false, string.Empty, 30.0, 30.0, 0, 500, 0, 0, "Request timed out."));
        }, CreateCatalog());

        var timeoutRes = await timeoutRunner.EvaluateAsync(fixture, fixture.GoldenAnswer, mechanical, judgeProfile, "None");
        Assert.False(timeoutRes.Succeeded);
        Assert.Equal(1, timeoutCalls);
    }

    [Fact]
    public void Fixture_loader_skips_invalid_user_fixture_and_preserves_builtin_fixtures()
    {
        string userDir = Path.Combine(Path.GetTempPath(), $"wb-bench-user-{Guid.NewGuid():N}");
        Directory.CreateDirectory(userDir);
        try
        {
            File.WriteAllText(Path.Combine(userDir, "99-broken.json"), "{ invalid json !!!");
            var loader = new BenchmarkFixtureLoader(BenchmarkFixtureLoader.BinFixturesFolder, userDir);
            var loaded = loader.LoadAllWithWarnings();

            Assert.Equal(8, loaded.Fixtures.Count);
            Assert.Single(loaded.UserWarnings);
            Assert.Contains("99-broken.json", loaded.UserWarnings[0]);
        }
        finally
        {
            if (Directory.Exists(userDir)) Directory.Delete(userDir, recursive: true);
        }
    }

    [Fact]
    public async Task Suite_runner_preserves_results_on_case_exception_save_failure_and_midrun_cancel()
    {
        var fixtures = new BenchmarkFixtureLoader().LoadAll().Take(3).ToList();
        var subject = new ModelProviderConfig { ProfileName = "Sub", ProviderId = "openai", ModelName = "m1" };

        // 1. Case 1 throws, Case 2 succeeds, repo SaveRunAsync throws -> both cases preserved + PersistenceWarning
        int idx = 0;
        BenchmarkTransportDelegate flakyTransport = (p, e, m, s, ph, ct) =>
        {
            int cur = Interlocked.Increment(ref idx);
            if (cur == 1) throw new InvalidOperationException("Boom inside transport");
            var fix = fixtures.First(f => ph.Contains(f.Id, StringComparison.Ordinal));
            return Task.FromResult(new BenchmarkTransportResponse(true, fix.GoldenAnswer, 4.0, 0.5, 100, 1000, 100, 0));
        };

        var runner = new BenchmarkSuiteRunner(flakyTransport, CreateCatalog(), new ThrowingBenchmarkRepository());
        var run = await runner.RunAsync(new BenchmarkRunRequest(subject, "None", BenchmarkJudgeMode.MechanicalOnly, null, null, fixtures));

        Assert.Equal(3, run.TotalCount);
        Assert.Contains("evaluator_error", run.Cases[0].AllDriftFlags);
        Assert.Equal(10.0, run.Cases[1].QualityScore);
        Assert.False(string.IsNullOrWhiteSpace(run.PersistenceWarning));
        // Speed median excludes failed case (0s) and uses only the 2 valid 4.0s cases
        Assert.Equal(4.0, run.MedianElapsedSeconds);

        // 2. Cancel after case 1 completes -> returns partial run with IsPartial = true
        using var cts = new CancellationTokenSource();
        int cancelIdx = 0;
        BenchmarkTransportDelegate cancelTransport = (p, e, m, s, ph, ct) =>
        {
            int cur = Interlocked.Increment(ref cancelIdx);
            if (cur == 2)
            {
                cts.Cancel();
                ct.ThrowIfCancellationRequested();
            }
            var fix = fixtures.First(f => ph.Contains(f.Id, StringComparison.Ordinal));
            return Task.FromResult(new BenchmarkTransportResponse(true, fix.GoldenAnswer, 5.0, 0.5, 100, 1000, 100, 0));
        };

        var memRepo = new InMemoryBenchmarkRepository();
        var cancelRunner = new BenchmarkSuiteRunner(cancelTransport, CreateCatalog(), memRepo);
        var partial = await cancelRunner.RunAsync(new BenchmarkRunRequest(subject, "None", BenchmarkJudgeMode.MechanicalOnly, null, null, fixtures), ct: cts.Token);

        Assert.True(partial.IsPartial);
        Assert.Equal(1, partial.TotalCount);
        Assert.Single(await memRepo.ListRunsAsync());

        // 3. CompareRuns flags different-case-set and judge-mismatch
        var comparison = BenchmarkCompositeScorer.CompareRuns(run, partial with { JudgeFailedCount = 1 });
        Assert.Contains("different-case-set", comparison.Flags);
        Assert.Contains("judge-mismatch", comparison.Flags);
        Assert.Equal(2, comparison.OnlyInBaseline!.Count);
    }

    [Fact]
    public async Task Suite_runner_keeps_the_paid_case_when_cancelled_during_judging()
    {
        var fixtures = new BenchmarkFixtureLoader().LoadAll().Where(f => f.SupportsSemanticJudge).Take(2).ToList();
        Assert.Equal(2, fixtures.Count);
        var subject = new ModelProviderConfig { ProfileName = "Sub", ProviderId = "openai", ModelName = "m1" };

        using var cts = new CancellationTokenSource();
        BenchmarkTransportDelegate transport = (p, e, m, s, ph, ct) =>
        {
            if (ph.StartsWith("Benchmark Judge", StringComparison.Ordinal))
            {
                cts.Cancel();
                ct.ThrowIfCancellationRequested();
            }
            var fix = fixtures.First(f => ph.Contains(f.Id, StringComparison.Ordinal));
            return Task.FromResult(new BenchmarkTransportResponse(true, fix.GoldenAnswer, 3.0, 0.5, 100, 1000, 100, 0));
        };

        var repo = new InMemoryBenchmarkRepository();
        var runner = new BenchmarkSuiteRunner(transport, CreateCatalog(), repo);
        var run = await runner.RunAsync(
            new BenchmarkRunRequest(subject, "None", BenchmarkJudgeMode.SelfJudge, null, null, fixtures), ct: cts.Token);

        Assert.True(run.IsPartial);
        var kept = Assert.Single(run.Cases);
        Assert.Equal(fixtures[0].Id, kept.FixtureId);
        Assert.True(kept.TransportSucceeded);
        Assert.False(kept.Judge!.Succeeded);
        Assert.Contains("judge_failed", kept.AllDriftFlags);
        Assert.Equal(kept.Mechanical.MechanicalScore, kept.QualityScore);
        Assert.Single(await repo.ListRunsAsync());
    }

    [Fact]
    public void Judge_pass_needs_a_quote_from_the_answer()
    {
        const string answer = "{\"target_id\":\"m1\",\"code\":\"if (ct.IsCancellationRequested)\\n    return false;\\nvar msg = \\\"done\\\";\"}";

        var quoted = BenchmarkJudgeRunner.RequireEvidence(RubricVerdict.Pass, "Checks first: `if (ct.IsCancellationRequested) return false;`", answer);
        Assert.Equal(RubricVerdict.Pass, quoted.Verdict);

        var escapedQuote = BenchmarkJudgeRunner.RequireEvidence(RubricVerdict.Pass, "Sets `var msg = \"done\";`", answer);
        Assert.Equal(RubricVerdict.Pass, escapedQuote.Verdict);

        var invented = BenchmarkJudgeRunner.RequireEvidence(RubricVerdict.Pass, "Uses `Interlocked.Increment(ref _count)`", answer);
        Assert.Equal(RubricVerdict.Partial, invented.Verdict);
        Assert.Contains(BenchmarkJudgeRunner.UnsupportedPassNote, invented.Reason);

        var elided = BenchmarkJudgeRunner.RequireEvidence(RubricVerdict.Pass, "Guards: `if (ct.IsCancellationRequested) ... var msg = \"done\";`", answer);
        Assert.Equal(RubricVerdict.Pass, elided.Verdict);

        var shortSpanFirst = BenchmarkJudgeRunner.RequireEvidence(RubricVerdict.Pass, "Change `m1` guards it: `if (ct.IsCancellationRequested)`", answer);
        Assert.Equal(RubricVerdict.Pass, shortSpanFirst.Verdict);

        var elidedBareWords = BenchmarkJudgeRunner.RequireEvidence(RubricVerdict.Pass, "Uses `Interlocked ... return`", answer);
        Assert.Equal(RubricVerdict.Partial, elidedBareWords.Verdict);

        var unquoted = BenchmarkJudgeRunner.RequireEvidence(RubricVerdict.Pass, "Handles cancellation correctly.", answer);
        Assert.Equal(RubricVerdict.Partial, unquoted.Verdict);

        var fail = BenchmarkJudgeRunner.RequireEvidence(RubricVerdict.Fail, "Missing.", answer);
        Assert.Equal((RubricVerdict.Fail, "Missing."), fail);
    }

    [Fact]
    public void Judge_pass_quoted_in_double_quotes_counts_when_the_answer_has_it_and_is_long_enough()
    {
        // Case 5 on 2026-12-19: the judge quoted in double quotes instead of backticks, and a correct Pass became Partial.
        const string answer = "{\"missing_files\":[\"billing/audit_sink.py\"],\"risks\":[{\"description\":\"billing/audit_export.py reads historic JSON-lines audit logs containing free-form reason strings; the new format must stay readable without breaking historic exports.\"}],\"changes\":[]}";

        var straight = BenchmarkJudgeRunner.RequireEvidence(RubricVerdict.Pass,
            "Candidate warns that audit_export.py \"reads historic JSON-lines audit logs containing free-form reason strings\" and stays compatible \"without breaking historic exports\".", answer);
        Assert.Equal(RubricVerdict.Pass, straight.Verdict);

        // Case 6 on 2026-12-19: double quotes inside backticks; the backtick span holds the quote marks, the inner one does not.
        var both = BenchmarkJudgeRunner.RequireEvidence(RubricVerdict.Pass, "Keeps it compatible (`\"without breaking historic exports\"`).", answer);
        Assert.Equal(RubricVerdict.Pass, both.Verdict);

        var curly = BenchmarkJudgeRunner.RequireEvidence(RubricVerdict.Pass, "Notes \u201Cwithout breaking historic exports\u201D.", answer);
        Assert.Equal(RubricVerdict.Pass, curly.Verdict);

        var elided = BenchmarkJudgeRunner.RequireEvidence(RubricVerdict.Pass, "Says \"reads historic JSON-lines audit logs ... without breaking historic exports\".", answer);
        Assert.Equal(RubricVerdict.Pass, elided.Verdict);

        // A short quoted word is in almost any answer: it is no evidence.
        var shortWord = BenchmarkJudgeRunner.RequireEvidence(RubricVerdict.Pass, "Covers the \"reason\" strings.", answer);
        Assert.Equal(RubricVerdict.Partial, shortWord.Verdict);

        var invented = BenchmarkJudgeRunner.RequireEvidence(RubricVerdict.Pass, "Says \"reprocess_rejected bypasses _reject via log_raw\".", answer);
        Assert.Equal(RubricVerdict.Partial, invented.Verdict);
        Assert.Contains(BenchmarkJudgeRunner.UnsupportedPassNote, invented.Reason);
    }

    [Fact]
    public void Judge_partial_earns_little()
    {

        var grades = new[]
        {
            new BenchmarkCriterionGrade("a", "", 1, RubricVerdict.Pass, ""),
            new BenchmarkCriterionGrade("b", "", 1, RubricVerdict.Partial, "")
        };
        Assert.Equal(6.5, BenchmarkCompositeScorer.ComputeSemanticScoreFromGrades(grades));
    }

    [Theory]
    [InlineData("var s = \"\"\"\n  { not a brace\n  \"\"\";\nvoid F() { }", true)]
    [InlineData("var s = $\"\"\"{{x}} {\"\"\";\nvoid F() { }", true)]
    [InlineData("var p = @$\"C:\\dir\\{name}\\\";\nvoid F() { }", true)]
    [InlineData("var e = \"\";\nvoid F() { }", true)]
    [InlineData("var s = \"\"\"\n  never closed\nvoid F() { }", false)]
    [InlineData("void F() { ", false)]
    public void HasBalancedBraces_handles_csharp_raw_and_interpolated_verbatim_strings(string code, bool expected)
    {
        Assert.Equal(expected, CodeDelimiterBalance.HasBalancedBraces(code));
    }

    private sealed class ThrowingBenchmarkRepository : IBenchmarkRepository
    {
        public Task SaveRunAsync(BenchmarkRunRecord run, CancellationToken ct = default) => throw new IOException("Disk full");
        public Task<IReadOnlyList<BenchmarkRunRecord>> ListRunsAsync(int maxCount = 50, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<BenchmarkRunRecord>>(Array.Empty<BenchmarkRunRecord>());
        public Task<BenchmarkRunRecord?> GetRunAsync(string id, CancellationToken ct = default) => Task.FromResult<BenchmarkRunRecord?>(null);
        public Task DeleteRunAsync(string id, CancellationToken ct = default) => Task.CompletedTask;
    }
}
