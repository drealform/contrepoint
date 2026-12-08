using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WonderBuild.Benchmarking.Models;
using WonderBuild.Benchmarking.Persistence;
using WonderBuild.Benchmarking.Scoring;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Orchestration.Pipelines.Phases;
using WonderBuild.Core.Prompts;

namespace WonderBuild.Benchmarking.Execution;

public sealed record BenchmarkRunRequest(
    ModelProviderConfig SubjectProfile,
    string? SubjectReasoningEffort,
    BenchmarkJudgeMode JudgeMode,
    ModelProviderConfig? JudgeProfile,
    string? JudgeReasoningEffort,
    IReadOnlyList<BenchmarkFixture> Fixtures,
    bool SaveToRepository = true);

public sealed class BenchmarkSuiteRunner
{
    private readonly BenchmarkTransportDelegate _transport;
    private readonly BenchmarkPromptBuilder _promptBuilder;
    private readonly BenchmarkJudgeRunner _judgeRunner;
    private readonly IBenchmarkRepository? _repository;

    public BenchmarkSuiteRunner(
        LlmServiceFactory llmFactory,
        IPromptCatalog prompts,
        IBenchmarkRepository? repository = null)
        : this(BenchmarkTransport.CreateDefault(llmFactory), prompts, repository)
    {
    }

    public BenchmarkSuiteRunner(
        BenchmarkTransportDelegate transport,
        IPromptCatalog prompts,
        IBenchmarkRepository? repository = null)
    {
        _transport = transport ?? throw new ArgumentNullException(nameof(transport));
        ArgumentNullException.ThrowIfNull(prompts);
        _promptBuilder = new BenchmarkPromptBuilder(prompts);
        _judgeRunner = new BenchmarkJudgeRunner(transport, prompts);
        _repository = repository;
    }

    public async Task<BenchmarkRunRecord> RunAsync(
        BenchmarkRunRequest request,
        IProgress<BenchmarkProgress>? progress = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.SubjectProfile);
        if (request.Fixtures == null || request.Fixtures.Count == 0)
        {
            throw new ArgumentException("At least one benchmark fixture must be provided.", nameof(request));
        }

        ModelProviderConfig? effectiveJudge = ResolveJudgeProfile(request, out bool isSelfJudged);
        var caseResults = new List<BenchmarkCaseResult>(request.Fixtures.Count);
        bool cancelledMidRun = false;

        for (int i = 0; i < request.Fixtures.Count; i++)
        {
            if (ct.IsCancellationRequested)
            {
                cancelledMidRun = true;
                break;
            }

            var fixture = request.Fixtures[i];

            progress?.Report(new BenchmarkProgress(
                CompletedCases: i,
                TotalCases: request.Fixtures.Count,
                CurrentFixtureId: fixture.Id,
                CurrentStage: "Subject",
                StatusMessage: $"[{i + 1}/{request.Fixtures.Count}] Running '{fixture.Title}' on {request.SubjectProfile.ProfileName}..."));

            BenchmarkCaseResult caseResult;
            try
            {
                caseResult = await RunSingleCaseAsync(
                    fixture,
                    request,
                    effectiveJudge,
                    progress,
                    i,
                    request.Fixtures.Count,
                    ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                cancelledMidRun = true;
                break;
            }
            catch (Exception ex)
            {
                Serilog.Log.Warning(ex, "[Benchmark] Unexpected error executing case '{FixtureId}'.", fixture.Id);
                caseResult = BuildCaseErrorResult(fixture, ex);
            }

            caseResults.Add(caseResult);

            progress?.Report(new BenchmarkProgress(
                CompletedCases: i + 1,
                TotalCases: request.Fixtures.Count,
                CurrentFixtureId: fixture.Id,
                CurrentStage: "Done",
                StatusMessage: $"[{i + 1}/{request.Fixtures.Count}] Finished '{fixture.Title}': Quality {caseResult.QualityScore:0.0}/10, Speed {caseResult.SpeedScore:0.0}/10 ({caseResult.ElapsedSeconds:0.0}s)",
                LatestCaseResult: caseResult));
        }

        if (cancelledMidRun && caseResults.Count == 0)
        {
            throw new OperationCanceledException(ct);
        }

        string? persistenceWarning = null;
        var record = BuildRunRecord(request, effectiveJudge, isSelfJudged, caseResults, isPartial: cancelledMidRun, persistenceWarning: null);

        if (request.SaveToRepository && _repository != null)
        {
            try
            {
                // Save completed (or partial) paid results even if cancellation was requested so completed work is preserved.
                await _repository.SaveRunAsync(record, CancellationToken.None);
            }
            catch (Exception ex)
            {
                persistenceWarning = $"Results completed but could not be saved to benchmarks.db: {ex.Message}";
                Serilog.Log.Warning(ex, "[Benchmark] {Warning}", persistenceWarning);
                record = record with { PersistenceWarning = persistenceWarning };
            }
        }

        return record;
    }

    private async Task<BenchmarkCaseResult> RunSingleCaseAsync(
        BenchmarkFixture fixture,
        BenchmarkRunRequest request,
        ModelProviderConfig? effectiveJudge,
        IProgress<BenchmarkProgress>? progress,
        int index,
        int total,
        CancellationToken ct)
    {
        var composed = _promptBuilder.Build(fixture, request.SubjectProfile, request.SubjectReasoningEffort);
        string phaseName = $"Benchmark {fixture.Category} ({fixture.Id})";

        var response = await _transport(
            request.SubjectProfile,
            request.SubjectReasoningEffort,
            composed.Messages,
            composed.OutputSpec,
            phaseName,
            ct);

        // A change set that asks for files the case does not need: the app would cut the stream, load them and plan
        // again in a terminal pass, so that pass is the plan scored (with the request penalized), not the request.
        string? firstPassResponse = null;
        IReadOnlyList<string>? firstPassRequests = null;
        if (RequestsUnneededFiles(fixture, response, out var requested))
        {
            var terminal = _promptBuilder.Build(fixture, request.SubjectProfile, request.SubjectReasoningEffort, terminalPass: true);
            var second = await _transport(
                request.SubjectProfile,
                request.SubjectReasoningEffort,
                terminal.Messages,
                terminal.OutputSpec,
                $"{phaseName} terminal pass",
                ct);
            firstPassResponse = response.Content;
            firstPassRequests = requested;
            response = second.Succeeded ? CombinePasses(response, second) : response with { Succeeded = false, Error = second.Error ?? "Terminal pass failed." };
        }

        BenchmarkMechanicalResult mechanical = response.Succeeded
            ? BenchmarkMechanicalEvaluator.Evaluate(fixture, response.Content, firstPassRequests)
            : new BenchmarkMechanicalResult(
                ParsedCleanly: false,
                RequiredRepairOrTruncation: false,
                MechanicalScore: 0.0,
                QualityScoreCap: 0.0,
                Checks: new[] { new BenchmarkCheckOutcome("Transport call", false, 10.0, response.Error ?? "Provider request failed.") },
                DriftFlags: new[] { "transport_failure" });

        bool validCall = response.Succeeded && mechanical.ParsedCleanly;
        double speedScore = BenchmarkSpeedScorer.Score(response.ElapsedSeconds, validCall);

        BenchmarkJudgeResult? judgeResult = null;
        if (effectiveJudge != null && validCall && fixture.SupportsSemanticJudge)
        {
            progress?.Report(new BenchmarkProgress(
                CompletedCases: index,
                TotalCases: total,
                CurrentFixtureId: fixture.Id,
                CurrentStage: "Judge",
                StatusMessage: $"[{index + 1}/{total}] Judging '{fixture.Title}' with {effectiveJudge.ProfileName}..."));

            try
            {
                judgeResult = await _judgeRunner.EvaluateAsync(
                    fixture,
                    response.Content,
                    mechanical,
                    effectiveJudge,
                    request.JudgeReasoningEffort,
                    ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                // The subject's answer is already paid for: keep the case on its mechanical score and let the
                // suite loop stop before the next case.
                judgeResult = new BenchmarkJudgeResult(
                    Succeeded: false,
                    SemanticScore: null,
                    Grades: Array.Empty<BenchmarkCriterionGrade>(),
                    DriftFlags: Array.Empty<string>(),
                    Summary: string.Empty,
                    InputTokens: 0,
                    OutputTokens: 0,
                    ElapsedSeconds: 0,
                    Error: "Judge cancelled.");
            }
        }

        double qualityScore = BenchmarkCompositeScorer.ComputeCaseQualityScore(mechanical, judgeResult);

        var allFlags = mechanical.DriftFlags
            .Concat(judgeResult?.DriftFlags ?? Array.Empty<string>())
            .Concat(judgeResult is { Succeeded: false } ? new[] { "judge_failed" } : Array.Empty<string>())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        return new BenchmarkCaseResult(
            FixtureId: fixture.Id,
            FixtureTitle: fixture.Title,
            Category: fixture.Category,
            Language: fixture.Language,
            TransportSucceeded: response.Succeeded,
            TransportError: response.Error,
            ElapsedSeconds: response.ElapsedSeconds,
            TtftSeconds: response.TtftSeconds,
            GenerationTokensPerSec: response.GenerationTokensPerSec,
            SubjectInputTokens: response.InputTokens,
            SubjectOutputTokens: response.OutputTokens,
            SubjectCachedTokens: response.CachedTokens,
            SpeedScore: speedScore,
            Mechanical: mechanical,
            Judge: judgeResult,
            QualityScore: qualityScore,
            AllDriftFlags: allFlags,
            RawSubjectResponse: response.Content,
            GoldenAnswer: fixture.GoldenAnswer,
            FirstPassResponse: firstPassResponse);
    }

    /// <summary>
    /// A change set whose answer asks for files (as the app's stream detector reads it) when the case expects no request.
    /// A case that expects one (the missing-file trap) is scored on the request itself, as before.
    /// </summary>
    internal static bool RequestsUnneededFiles(BenchmarkFixture fixture, BenchmarkTransportResponse response, out IReadOnlyList<string> requested)
    {
        requested = Array.Empty<string>();
        if (fixture.Category != BenchmarkCategory.PlanChangeSet || !response.Succeeded) return false;
        if (fixture.Mechanical?.ExpectedMissingFiles is { Count: > 0 }) return false;
        return MissingFilesStreamDetector.Inspect(response.Content, out requested) == MissingFilesInspectionStatus.TriggerEject;
    }

    /// <summary>Both passes as one answer: the terminal pass's content, the time and tokens of both, the first byte of the first.</summary>
    private static BenchmarkTransportResponse CombinePasses(BenchmarkTransportResponse first, BenchmarkTransportResponse second) =>
        second with
        {
            ElapsedSeconds = first.ElapsedSeconds + second.ElapsedSeconds,
            TtftSeconds = first.TtftSeconds,
            InputTokens = first.InputTokens + second.InputTokens,
            OutputTokens = first.OutputTokens + second.OutputTokens,
            CachedTokens = first.CachedTokens + second.CachedTokens
        };

    private static ModelProviderConfig? ResolveJudgeProfile(BenchmarkRunRequest request, out bool isSelfJudged)
    {
        isSelfJudged = false;
        switch (request.JudgeMode)
        {
            case BenchmarkJudgeMode.MechanicalOnly:
                return null;
            case BenchmarkJudgeMode.SelfJudge:
                isSelfJudged = true;
                return request.SubjectProfile;
            case BenchmarkJudgeMode.DedicatedProfile:
                if (request.JudgeProfile == null)
                {
                    throw new InvalidOperationException("DedicatedProfile judge mode requires a JudgeProfile.");
                }
                isSelfJudged = string.Equals(
                    request.JudgeProfile.ProfileName,
                    request.SubjectProfile.ProfileName,
                    StringComparison.OrdinalIgnoreCase);
                return request.JudgeProfile;
            default:
                throw new ArgumentOutOfRangeException(nameof(request), request.JudgeMode, "Unknown judge mode.");
        }
    }

    private static BenchmarkCaseResult BuildCaseErrorResult(BenchmarkFixture fixture, Exception ex)
    {
        var mechanical = new BenchmarkMechanicalResult(
            ParsedCleanly: false,
            RequiredRepairOrTruncation: false,
            MechanicalScore: 0.0,
            QualityScoreCap: 0.0,
            Checks: new[] { new BenchmarkCheckOutcome("Case execution", false, 10.0, $"Error: {ex.Message}") },
            DriftFlags: new[] { "evaluator_error" });

        return new BenchmarkCaseResult(
            FixtureId: fixture.Id,
            FixtureTitle: fixture.Title,
            Category: fixture.Category,
            Language: fixture.Language,
            TransportSucceeded: false,
            TransportError: ex.Message,
            ElapsedSeconds: 0.0,
            TtftSeconds: 0.0,
            GenerationTokensPerSec: 0.0,
            SubjectInputTokens: 0,
            SubjectOutputTokens: 0,
            SubjectCachedTokens: 0,
            SpeedScore: 0.0,
            Mechanical: mechanical,
            Judge: null,
            QualityScore: 0.0,
            AllDriftFlags: mechanical.DriftFlags,
            RawSubjectResponse: string.Empty,
            GoldenAnswer: fixture.GoldenAnswer);
    }

    private static BenchmarkRunRecord BuildRunRecord(
        BenchmarkRunRequest request,
        ModelProviderConfig? effectiveJudge,
        bool isSelfJudged,
        IReadOnlyList<BenchmarkCaseResult> cases,
        bool isPartial,
        string? persistenceWarning)
    {
        var categoryScores = BenchmarkCompositeScorer.ComputeCategoryScores(cases);
        double overallQuality = cases.Count > 0
            ? Math.Round(cases.Average(c => c.QualityScore), 1, MidpointRounding.AwayFromZero)
            : 0.0;
        double overallSpeed = cases.Count > 0
            ? Math.Round(cases.Average(c => c.SpeedScore), 1, MidpointRounding.AwayFromZero)
            : 0.0;

        int reliableCount = cases.Count(c => c.TransportSucceeded && c.Mechanical.ParsedCleanly && !c.Mechanical.RequiredRepairOrTruncation);
        int judgeFailedCount = cases.Count(c => c.Judge is { Succeeded: false });
        // Speed medians include only valid parsed calls so fast errors never distort speed telemetry.
        var validCases = cases.Where(c => c.TransportSucceeded && c.Mechanical.ParsedCleanly).ToList();
        double medianElapsed = BenchmarkCompositeScorer.Median(validCases.Select(c => c.ElapsedSeconds));
        double medianTtft = BenchmarkCompositeScorer.Median(validCases.Select(c => c.TtftSeconds));
        double medianTokSec = BenchmarkCompositeScorer.Median(validCases.Where(c => c.GenerationTokensPerSec > 0).Select(c => c.GenerationTokensPerSec));

        string advisory = BenchmarkCompositeScorer.BuildRoleFitAdvisory(categoryScores, isSelfJudged, judgeFailedCount, isPartial);

        return new BenchmarkRunRecord(
            Id: Guid.NewGuid().ToString("N")[..12],
            ExecutedAtUtc: DateTime.UtcNow,
            SubjectProfileName: request.SubjectProfile.ProfileName,
            SubjectProviderId: request.SubjectProfile.ProviderId,
            SubjectModelName: request.SubjectProfile.ModelName,
            ReasoningEffort: request.SubjectReasoningEffort,
            JudgeMode: request.JudgeMode,
            JudgeProfileName: effectiveJudge?.ProfileName,
            JudgeModelName: effectiveJudge?.ModelName,
            IsSelfJudged: isSelfJudged,
            OverallQualityScore: overallQuality,
            OverallSpeedScore: overallSpeed,
            ReliableCount: reliableCount,
            TotalCount: cases.Count,
            MedianElapsedSeconds: medianElapsed,
            MedianTtftSeconds: medianTtft,
            MedianTokensPerSec: medianTokSec,
            TotalSubjectInputTokens: cases.Sum(c => c.SubjectInputTokens),
            TotalSubjectOutputTokens: cases.Sum(c => c.SubjectOutputTokens),
            TotalJudgeInputTokens: cases.Sum(c => c.Judge?.InputTokens ?? 0),
            TotalJudgeOutputTokens: cases.Sum(c => c.Judge?.OutputTokens ?? 0),
            RoleFitAdvisory: advisory,
            CategoryScores: categoryScores,
            Cases: cases,
            IsPartial: isPartial,
            JudgeFailedCount: judgeFailedCount,
            PersistenceWarning: persistenceWarning,
            JudgeReasoningEffort: effectiveJudge == null ? null : request.JudgeReasoningEffort);
    }

    /// <summary>
    /// Grades the saved answers of some cases again (a judge that timed out or failed, or a grade far from the usual)
    /// and saves the run with the new grades. The model is not called again. A case is skipped when it has no answer
    /// to grade, its fixture is gone or changed since the run (a newer rubric would mix two suites), or the fixture
    /// has no rubric. A new grade replaces the old one only when the judge succeeds; a failed retry keeps the earlier
    /// grade and is listed as skipped, never as graded again. Cancelling keeps the cases already graded; cancelling
    /// before any case was graded throws <see cref="OperationCanceledException"/>.
    /// </summary>
    public async Task<BenchmarkRejudgeResult> RejudgeAsync(
        BenchmarkRunRecord run,
        IReadOnlyCollection<string> fixtureIds,
        IReadOnlyList<BenchmarkFixture> currentFixtures,
        ModelProviderConfig judge,
        string? judgeReasoningEffort,
        IProgress<BenchmarkProgress>? progress = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(run);
        ArgumentNullException.ThrowIfNull(fixtureIds);
        ArgumentNullException.ThrowIfNull(currentFixtures);
        ArgumentNullException.ThrowIfNull(judge);
        if (run.JudgeMode == BenchmarkJudgeMode.MechanicalOnly)
        {
            throw new InvalidOperationException("A mechanical-only run has no judge to repeat.");
        }

        var wanted = fixtureIds.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var fixturesById = currentFixtures
            .GroupBy(f => f.Id, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        var targets = run.Cases.Where(c => wanted.Contains(c.FixtureId)).ToList();
        var cases = run.Cases.ToList();
        var skipped = new List<string>();
        var rejudged = new List<string>();
        int improvedFailures = 0;

        for (int t = 0; t < targets.Count; t++)
        {
            if (ct.IsCancellationRequested) break;
            var old = targets[t];
            string? skip = RejudgeSkipReason(old, fixturesById);
            if (skip != null)
            {
                skipped.Add($"{old.FixtureTitle}: {skip}");
                continue;
            }

            var fixture = fixturesById[old.FixtureId];
            progress?.Report(new BenchmarkProgress(
                CompletedCases: t,
                TotalCases: targets.Count,
                CurrentFixtureId: old.FixtureId,
                CurrentStage: "Judge",
                StatusMessage: $"[{t + 1}/{targets.Count}] Judging '{old.FixtureTitle}' again with {judge.ProfileName}..."));

            BenchmarkJudgeResult fresh;
            try
            {
                fresh = await _judgeRunner.EvaluateAsync(fixture, old.RawSubjectResponse, old.Mechanical, judge, judgeReasoningEffort, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }

            bool oldFailed = old.Judge is not { Succeeded: true };
            if (!fresh.Succeeded)
            {
                // A failed retry grades nothing: the case keeps its earlier grade and is not marked as rejudged.
                skipped.Add(oldFailed
                    ? $"{old.FixtureTitle}: the judge failed again ({fresh.Error})"
                    : $"{old.FixtureTitle}: the judge failed, the earlier grade is kept ({fresh.Error})");
                continue;
            }
            if (oldFailed) improvedFailures++;

            var updated = WithJudge(old, fresh);
            cases[cases.FindIndex(c => ReferenceEquals(c, old))] = updated;
            rejudged.Add(old.FixtureId);

            progress?.Report(new BenchmarkProgress(
                CompletedCases: t + 1,
                TotalCases: targets.Count,
                CurrentFixtureId: old.FixtureId,
                CurrentStage: "Done",
                StatusMessage: $"[{t + 1}/{targets.Count}] '{old.FixtureTitle}': Quality {old.QualityScore:0.0} -> {updated.QualityScore:0.0}",
                LatestCaseResult: updated));
        }

        if (rejudged.Count == 0)
        {
            // Cancelled before any case was graded: report the cancel, not "no case was graded again".
            ct.ThrowIfCancellationRequested();
            return new BenchmarkRejudgeResult(run, rejudged, skipped, improvedFailures, PersistenceWarning: null);
        }

        var record = WithRecomputedTotals(run, cases) with
        {
            JudgeReasoningEffort = judgeReasoningEffort,
            RejudgedCaseIds = (run.RejudgedCaseIds ?? Array.Empty<string>())
                .Concat(rejudged)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList(),
            PersistenceWarning = null
        };

        string? warning = null;
        if (_repository != null)
        {
            try
            {
                await _repository.SaveRunAsync(record, CancellationToken.None);
            }
            catch (Exception ex)
            {
                warning = $"New grades could not be saved to benchmarks.db: {ex.Message}";
                Serilog.Log.Warning(ex, "[Benchmark] {Warning}", warning);
                record = record with { PersistenceWarning = warning };
            }
        }

        return new BenchmarkRejudgeResult(record, rejudged, skipped, improvedFailures, warning);
    }

    /// <summary>Why a saved case cannot be graded again, or null when it can.</summary>
    public static string? RejudgeSkipReason(BenchmarkCaseResult c, IReadOnlyDictionary<string, BenchmarkFixture> fixturesById)
    {
        if (!c.TransportSucceeded || !c.Mechanical.ParsedCleanly) return "no usable answer to grade";
        if (!fixturesById.TryGetValue(c.FixtureId, out var fixture)) return "the case is no longer in the suite";
        if (!fixture.SupportsSemanticJudge) return "the case has no rubric";
        if (!string.Equals(c.GoldenAnswer.ReplaceLineEndings("\n").Trim(), fixture.GoldenAnswer.ReplaceLineEndings("\n").Trim(), StringComparison.Ordinal))
        {
            return "the case changed since this run";
        }
        return null;
    }

    private static BenchmarkCaseResult WithJudge(BenchmarkCaseResult c, BenchmarkJudgeResult judge)
    {
        var flags = c.Mechanical.DriftFlags
            .Concat(judge.DriftFlags)
            .Concat(judge.Succeeded ? Array.Empty<string>() : new[] { "judge_failed" })
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        return c with
        {
            Judge = judge,
            QualityScore = BenchmarkCompositeScorer.ComputeCaseQualityScore(c.Mechanical, judge),
            AllDriftFlags = flags,
            // The grade from the run itself, kept across several rejudges.
            QualityBeforeRejudge = c.QualityBeforeRejudge ?? c.QualityScore
        };
    }

    /// <summary>The run's totals, group scores and advisory computed again from its cases (id, date and setup kept).</summary>
    public static BenchmarkRunRecord WithRecomputedTotals(BenchmarkRunRecord run, IReadOnlyList<BenchmarkCaseResult> cases)
    {
        var categoryScores = BenchmarkCompositeScorer.ComputeCategoryScores(cases);
        int judgeFailedCount = cases.Count(c => c.Judge is { Succeeded: false });
        return run with
        {
            Cases = cases,
            CategoryScores = categoryScores,
            OverallQualityScore = cases.Count > 0 ? Math.Round(cases.Average(c => c.QualityScore), 1, MidpointRounding.AwayFromZero) : 0.0,
            JudgeFailedCount = judgeFailedCount,
            TotalJudgeInputTokens = cases.Sum(c => c.Judge?.InputTokens ?? 0),
            TotalJudgeOutputTokens = cases.Sum(c => c.Judge?.OutputTokens ?? 0),
            RoleFitAdvisory = BenchmarkCompositeScorer.BuildRoleFitAdvisory(categoryScores, run.IsSelfJudged, judgeFailedCount, run.IsPartial)
        };
    }
}

/// <summary>The run with its new grades, which cases were graded again, and which were skipped (with why).</summary>
public sealed record BenchmarkRejudgeResult(
    BenchmarkRunRecord Run,
    IReadOnlyList<string> RejudgedCaseIds,
    IReadOnlyList<string> Skipped,
    int RecoveredJudgeFailures,
    string? PersistenceWarning);
