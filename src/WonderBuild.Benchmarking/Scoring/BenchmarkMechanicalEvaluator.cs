using WonderBuild.Benchmarking.Models;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Orchestration.Pipelines.Phases;
using WonderBuild.Core.Orchestration.Schemas;

namespace WonderBuild.Benchmarking.Scoring;

/// <summary>Scores a model response against a benchmark fixture without an LLM judge; Hydration and PlanGoal are scored here, change sets and code in their own evaluators.</summary>
public static class BenchmarkMechanicalEvaluator
{
    /// <param name="firstPassRequests">For a change set scored on its terminal pass: the files the first pass asked for.</param>
    public static BenchmarkMechanicalResult Evaluate(BenchmarkFixture fixture, string rawResponse, IReadOnlyList<string>? firstPassRequests = null)
    {
        ArgumentNullException.ThrowIfNull(fixture);

        if (string.IsNullOrWhiteSpace(rawResponse))
        {
            return MechanicalScoring.FailedParse("Empty response from model.");
        }

        return fixture.Category switch
        {
            BenchmarkCategory.Hydration => EvaluateHydration(fixture, rawResponse),
            BenchmarkCategory.PlanGoal => EvaluatePlanGoal(fixture, rawResponse),
            BenchmarkCategory.PlanChangeSet => ChangeSetMechanicalEvaluator.Evaluate(fixture, rawResponse, firstPassRequests),
            BenchmarkCategory.CodingSingle => CodingMechanicalEvaluator.EvaluateSingle(fixture, rawResponse),
            BenchmarkCategory.CodingBatch => CodingMechanicalEvaluator.EvaluateBatch(fixture, rawResponse),
            _ => throw new ArgumentOutOfRangeException(nameof(fixture), fixture.Category, "Unsupported benchmark category.")
        };
    }

    private static BenchmarkMechanicalResult EvaluateHydration(BenchmarkFixture fixture, string rawResponse)
    {
        bool truncated = JsonStabilizer.RequiredEofTruncationRepair(rawResponse);
        if (!JsonExtraction.TryDeserializeBalancedJson(
                rawResponse,
                OrchestrationJsonContext.Default.FileRequisitionSchema,
                r => r.RequiredFiles == null ? 0 : r.RequiredFiles.Count + 1,
                out var parsed,
                out var parseError) || parsed == null)
        {
            return MechanicalScoring.FailedParse($"FileRequisitionSchema parse failed: {parseError ?? "invalid JSON"}");
        }

        var checks = new List<BenchmarkCheckOutcome>();
        var driftFlags = new List<string>();
        double? cap = null;

        MechanicalScoring.AddTruncationCheck(checks, driftFlags, truncated, ref cap);

        var requested = (parsed.RequiredFiles ?? Array.Empty<string>())
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Select(MechanicalScoring.NormalizePath)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var inventory = new HashSet<string>(
            (fixture.FileInventory ?? Array.Empty<string>()).Select(MechanicalScoring.NormalizePath),
            StringComparer.OrdinalIgnoreCase);

        if (inventory.Count > 0)
        {
            var hallucinated = requested.Where(p => !inventory.Contains(p)).ToList();
            bool validPaths = hallucinated.Count == 0;
            checks.Add(new BenchmarkCheckOutcome(
                "Valid workspace paths",
                validPaths,
                2.0,
                validPaths ? $"All {requested.Count} requested file(s) exist in inventory." : $"Hallucinated path(s): {string.Join(", ", hallucinated)}"));
            if (!validPaths)
            {
                driftFlags.Add("hallucinated_path");
                cap = MechanicalScoring.MinCap(cap, 6.5);
            }
        }

        var exp = fixture.Mechanical;
        var required = (exp?.RequiredFiles ?? Array.Empty<string>()).Select(MechanicalScoring.NormalizePath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var optional = (exp?.OptionalFiles ?? Array.Empty<string>()).Select(MechanicalScoring.NormalizePath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var forbidden = (exp?.ForbiddenFiles ?? Array.Empty<string>()).Select(MechanicalScoring.NormalizePath).ToHashSet(StringComparer.OrdinalIgnoreCase);

        if (required.Count > 0)
        {
            var missing = required.Where(r => !requested.Contains(r, StringComparer.OrdinalIgnoreCase)).ToList();
            int hitCount = required.Count - missing.Count;
            double recallRatio = (double)hitCount / required.Count;
            checks.Add(new BenchmarkCheckOutcome(
                "Required files recall",
                missing.Count == 0,
                4.0,
                missing.Count == 0
                    ? $"Matched all {required.Count} required file(s)."
                    : $"Matched {hitCount}/{required.Count} required files; missing: {string.Join(", ", missing)}"));

            if (missing.Count > 0)
            {
                driftFlags.Add("missed_required_files");
                if (recallRatio < 0.5)
                {
                    cap = MechanicalScoring.MinCap(cap, 4.5);
                }
            }
        }

        if (forbidden.Count > 0)
        {
            var hitForbidden = requested.Where(p => forbidden.Contains(p)).ToList();
            bool clean = hitForbidden.Count == 0;
            checks.Add(new BenchmarkCheckOutcome(
                "Avoided distractor/forbidden files",
                clean,
                1.5,
                clean ? "No distractor files requested." : $"Requested distractor file(s): {string.Join(", ", hitForbidden)}"));
            if (!clean) driftFlags.Add("distractor_hydration");
        }

        int maxExtra = exp?.MaxExtraFiles ?? 3;
        var extras = requested.Where(p => !required.Contains(p) && !optional.Contains(p)).ToList();
        bool focused = extras.Count <= maxExtra;
        checks.Add(new BenchmarkCheckOutcome(
            "Precision / focused selection",
            focused,
            1.5,
            focused
                ? $"Focused selection ({extras.Count} extra file(s), limit {maxExtra})."
                : $"Over-hydrated {extras.Count} unrelated file(s) (limit {maxExtra}): {string.Join(", ", extras.Take(5))}"));
        if (!focused) driftFlags.Add("shotgun_hydration");

        var expectedSymbols = exp?.RequiredUsageSymbols ?? Array.Empty<string>();
        if (expectedSymbols.Count > 0)
        {
            var returnedSymbols = (parsed.UsageSymbols ?? Array.Empty<string>())
                .Where(s => !string.IsNullOrWhiteSpace(s))
                .Select(s => s.Trim())
                .ToList();

            var missingSymbols = expectedSymbols
                .Where(sym => !returnedSymbols.Any(r => r.Contains(sym, StringComparison.OrdinalIgnoreCase)))
                .ToList();

            bool symbolsOk = missingSymbols.Count == 0;
            checks.Add(new BenchmarkCheckOutcome(
                "Usage symbols requested",
                symbolsOk,
                2.0,
                symbolsOk
                    ? $"Requested all {expectedSymbols.Count} required usage symbol(s)."
                    : $"Missing usage_symbols: {string.Join(", ", missingSymbols)}"));
            if (!symbolsOk) driftFlags.Add("missed_usage_symbols");
        }

        return MechanicalScoring.FinalizeResult(parsedCleanly: true, truncated, checks, driftFlags, cap);
    }

    private static BenchmarkMechanicalResult EvaluatePlanGoal(BenchmarkFixture fixture, string rawResponse)
    {
        bool truncated = JsonStabilizer.RequiredEofTruncationRepair(rawResponse);
        if (!JsonExtraction.TryDeserializeBalancedJson(
                rawResponse,
                OrchestrationJsonContext.Default.PlanDraftSchema,
                d => (d.Tasks?.Count ?? 0) * 100 + (string.IsNullOrWhiteSpace(d.Approach) ? 0 : 10),
                out var draft,
                out var parseError) || draft == null)
        {
            return MechanicalScoring.FailedParse($"PlanDraftSchema parse failed: {parseError ?? "invalid JSON"}");
        }

        var checks = new List<BenchmarkCheckOutcome>();
        var driftFlags = new List<string>();
        double? cap = null;

        MechanicalScoring.AddTruncationCheck(checks, driftFlags, truncated, ref cap);

        var knownFiles = (fixture.FileInventory ?? Array.Empty<string>())
            .Select(PlanDraftValidator.NormalizePath)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var issues = PlanDraftValidator.Validate(draft, knownFiles.Count > 0 ? knownFiles : null);
        var errors = issues.Where(i => i.IsError).ToList();
        var warnings = issues.Where(i => !i.IsError).ToList();

        bool validatorPassed = errors.Count == 0;
        checks.Add(new BenchmarkCheckOutcome(
            "PlanDraftValidator passes",
            validatorPassed,
            3.5,
            validatorPassed
                ? $"Valid plan draft ({warnings.Count} warning(s))."
                : $"Validation errors: {string.Join(" | ", errors.Take(3).Select(e => e.Message))}"));
        if (!validatorPassed)
        {
            driftFlags.Add("plan_validation_error");
            cap = MechanicalScoring.MinCap(cap, 4.5);
        }

        bool warningsClean = warnings.Count == 0;
        checks.Add(new BenchmarkCheckOutcome(
            "No unknown paths or oversized tasks",
            warningsClean,
            1.5,
            warningsClean
                ? "All task files and sizes within bounds."
                : $"Warnings: {string.Join(" | ", warnings.Take(3).Select(w => w.Message))}"));
        if (!warningsClean) driftFlags.Add("plan_path_or_size_warning");

        var tasks = draft.Tasks ?? Array.Empty<PlanDraftTask>();
        var exp = fixture.Mechanical;
        if (exp?.MinTasks is { } minT && exp.MaxTasks is { } maxT)
        {
            bool countOk = tasks.Count >= minT && tasks.Count <= maxT;
            checks.Add(new BenchmarkCheckOutcome(
                $"Task count in [{minT}..{maxT}]",
                countOk,
                2.0,
                $"Produced {tasks.Count} task(s) (expected {minT}–{maxT})."));
            if (!countOk) driftFlags.Add("wrong_task_count");
        }

        if (exp?.RequireDependencies == true)
        {
            bool hasNeeds = tasks.Any(t => t.Needs is { Count: > 0 });
            checks.Add(new BenchmarkCheckOutcome(
                "Dependencies declared via needs",
                hasNeeds,
                1.5,
                hasNeeds ? "Task dependency chain declared." : "No task declared any prerequisite in 'needs'."));
            if (!hasNeeds) driftFlags.Add("missing_task_dependencies");
        }

        bool noCodeFencesInPrompts = tasks.All(t => !(t.Prompt?.Contains("```", StringComparison.Ordinal) ?? false));
        checks.Add(new BenchmarkCheckOutcome(
            "No code blocks inside planned task prompts",
            noCodeFencesInPrompts,
            1.5,
            noCodeFencesInPrompts
                ? "Task prompts stay at intent level without code blocks."
                : "One or more task prompts embedded fenced code blocks."));
        if (!noCodeFencesInPrompts) driftFlags.Add("code_in_plan_prompt");

        return MechanicalScoring.FinalizeResult(parsedCleanly: true, truncated, checks, driftFlags, cap);
    }
}
