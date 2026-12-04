using System.Text.RegularExpressions;
using WonderBuild.Benchmarking.Models;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Models;
using WonderBuild.Core.Orchestration.Pipelines.Phases.Synthesis;
using WonderBuild.Core.Orchestration.Schemas;

namespace WonderBuild.Benchmarking.Scoring;

/// <summary>Mechanical checks for CodingSingle and CodingBatch responses: guard defects, placeholders, scope, delimiters, overreach, tokens.</summary>
internal static class CodingMechanicalEvaluator
{
    internal static BenchmarkMechanicalResult EvaluateSingle(BenchmarkFixture fixture, string rawResponse)
    {
        bool truncated = SynthesizedCodeGuard.FindResponseDefect(rawResponse) != null;
        if (!JsonExtraction.TryDeserializeBalancedJson(
                rawResponse,
                OrchestrationJsonContext.Default.MutationCodeResult,
                m => string.IsNullOrEmpty(m.ReplacementCode) ? 1 : 100 + m.ReplacementCode.Length,
                out var result,
                out var parseError) || result == null)
        {
            return MechanicalScoring.FailedParse($"MutationCodeResult parse failed: {parseError ?? "invalid JSON"}");
        }

        var targetSpec = fixture.SynthesisTargets?.FirstOrDefault()
            ?? throw new InvalidOperationException($"CodingSingle fixture '{fixture.Id}' has no synthesis_targets.");

        return EvaluateSynthesizedTargets(fixture, truncated, new (BenchmarkTargetSpec, MutationCodeResult?)[] { (targetSpec, result) });
    }

    internal static BenchmarkMechanicalResult EvaluateBatch(BenchmarkFixture fixture, string rawResponse)
    {
        bool truncated = SynthesizedCodeGuard.FindResponseDefect(rawResponse) != null;
        if (!JsonExtraction.TryDeserializeBalancedJson(
                rawResponse,
                OrchestrationJsonContext.Default.BatchMutationCodeResultSchema,
                b => b.Mutations?.Count ?? 0,
                out var batch,
                out var parseError) || batch == null)
        {
            return MechanicalScoring.FailedParse($"BatchMutationCodeResultSchema parse failed: {parseError ?? "invalid JSON"}");
        }

        var expectedTargets = fixture.SynthesisTargets ?? Array.Empty<BenchmarkTargetSpec>();
        var byId = (batch.Mutations ?? Array.Empty<MutationCodeResult>())
            .Where(m => !string.IsNullOrWhiteSpace(m.TargetId))
            .GroupBy(m => m.TargetId.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        var pairs = new List<(BenchmarkTargetSpec Spec, MutationCodeResult? Result)>();
        foreach (var spec in expectedTargets)
        {
            byId.TryGetValue(spec.Id, out MutationCodeResult? res);
            pairs.Add((spec, res));
        }

        return EvaluateSynthesizedTargets(fixture, truncated, pairs);
    }

    private static BenchmarkMechanicalResult EvaluateSynthesizedTargets(
        BenchmarkFixture fixture,
        bool truncated,
        IReadOnlyList<(BenchmarkTargetSpec Spec, MutationCodeResult? Result)> items)
    {
        var checks = new List<BenchmarkCheckOutcome>();
        var driftFlags = new List<string>();
        double? cap = null;

        MechanicalScoring.AddTruncationCheck(checks, driftFlags, truncated, ref cap);

        var missingIds = items.Where(i => i.Result == null).Select(i => i.Spec.Id).ToList();
        bool allReturned = missingIds.Count == 0;
        checks.Add(new BenchmarkCheckOutcome(
            "All target_ids returned",
            allReturned,
            2.5,
            allReturned ? $"Returned all {items.Count} target(s)." : $"Missing target_id(s): {string.Join(", ", missingIds)}"));
        if (!allReturned)
        {
            driftFlags.Add("dropped_target_id");
            cap = MechanicalScoring.MinCap(cap, 4.0);
        }

        var hydratedFiles = MechanicalScoring.BuildNormalizedFileMap(fixture.HydratedFiles);
        var guardDefects = new List<string>();
        var headerRepeats = new List<string>();
        var placeholderHits = new List<string>();
        var delimiterFailures = new List<string>();
        var combinedCode = new List<string>();

        var overreachInput = new List<(string Id, string FilePath, MutationAction Action, string? Anchor)>();

        foreach (var (spec, res) in items)
        {
            if (res == null) continue;

            string code = res.ReplacementCode ?? string.Empty;
            combinedCode.Add(code);

            string? defect = SynthesizedCodeGuard.FindDefect(res, code, spec.FilePath);
            if (defect != null) guardDefects.Add($"{spec.Id}: {defect}");

            if (string.IsNullOrWhiteSpace(code) && !spec.Action.NeedsNoCode())
            {
                guardDefects.Add($"{spec.Id}: empty code returned");
            }

            if (ContainsPlaceholderComment(code))
            {
                placeholderHits.Add(spec.Id);
            }

            string effectiveAnchor = string.IsNullOrWhiteSpace(res.SearchAnchor) ? spec.SearchAnchor : res.SearchAnchor;
            overreachInput.Add((spec.Id, MechanicalScoring.NormalizePath(spec.FilePath), spec.Action, effectiveAnchor));

            var targetItem = ToTargetChangeItem(spec);
            var snippetMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { [spec.Id] = code };
            string? headerWarn = ChangeSetSoftValidator.EvaluateFileHeaderRepeatWarning(targetItem, hydratedFiles, snippetMap);
            if (headerWarn != null) headerRepeats.Add($"{spec.Id}: {headerWarn}");

            if (!CodeDelimiterBalance.HasBalancedBraces(code))
            {
                delimiterFailures.Add(spec.Id);
            }
        }

        bool guardOk = guardDefects.Count == 0;
        checks.Add(new BenchmarkCheckOutcome(
            "SynthesizedCodeGuard clean",
            guardOk,
            3.0,
            guardOk ? "No synthesis guard defects." : string.Join(" | ", guardDefects.Take(3))));
        if (!guardOk)
        {
            driftFlags.Add("guard_rejected");
            cap = MechanicalScoring.MinCap(cap, 3.5);
        }

        bool noPlaceholders = placeholderHits.Count == 0;
        checks.Add(new BenchmarkCheckOutcome(
            "No placeholder/omission comments",
            noPlaceholders,
            2.0,
            noPlaceholders ? "Complete implementation without omissions." : $"Placeholder comment found in: {string.Join(", ", placeholderHits)}"));
        if (!noPlaceholders)
        {
            driftFlags.Add("placeholder_code");
            cap = MechanicalScoring.MinCap(cap, 4.0);
        }

        bool noHeaderRepeat = headerRepeats.Count == 0;
        checks.Add(new BenchmarkCheckOutcome(
            "Respects symbol/block scope (no full-file dump)",
            noHeaderRepeat,
            1.5,
            noHeaderRepeat ? "Scoped code without repeating file header." : string.Join(" | ", headerRepeats)));
        if (!noHeaderRepeat) driftFlags.Add("full_file_dump");

        bool balanced = delimiterFailures.Count == 0;
        checks.Add(new BenchmarkCheckOutcome(
            "Balanced braces/delimiters",
            balanced,
            1.5,
            balanced ? "Code delimiters are balanced." : $"Unbalanced delimiters in: {string.Join(", ", delimiterFailures)}"));
        if (!balanced)
        {
            driftFlags.Add("unbalanced_delimiters");
            cap = MechanicalScoring.MinCap(cap, 4.5);
        }

        if (items.Count > 1)
        {
            var overreach = SynthesizedCodeGuard.FindAnchorOverreach(overreachInput);
            bool noOverreach = overreach.Count == 0;
            checks.Add(new BenchmarkCheckOutcome(
                "No sibling anchor overreach",
                noOverreach,
                2.0,
                noOverreach
                    ? "Batch anchors stay disjoint."
                    : string.Join(" | ", overreach.Select(kv => $"{kv.Key} overlaps {kv.Value}"))));
            if (!noOverreach)
            {
                driftFlags.Add("anchor_overreach");
                cap = MechanicalScoring.MinCap(cap, 4.5);
            }
        }

        string allCodeText = string.Join("\n", combinedCode);
        var exp = fixture.Mechanical;
        if (exp?.RequiredCodeTokens is { Count: > 0 } reqTokens)
        {
            var missing = reqTokens.Where(t => !allCodeText.Contains(t, StringComparison.Ordinal)).ToList();
            bool ok = missing.Count == 0;
            checks.Add(new BenchmarkCheckOutcome(
                "Required contract/logic tokens present",
                ok,
                2.0,
                ok ? $"Found all {reqTokens.Count} expected code token(s)." : $"Missing expected token(s): {string.Join(", ", missing)}"));
            if (!ok) driftFlags.Add("missing_required_code_token");
        }

        if (exp?.ForbiddenCodeTokens is { Count: > 0 } forbidTokens)
        {
            var hit = forbidTokens.Where(t => allCodeText.Contains(t, StringComparison.Ordinal)).ToList();
            bool ok = hit.Count == 0;
            checks.Add(new BenchmarkCheckOutcome(
                "No forbidden/anti-pattern code tokens",
                ok,
                1.5,
                ok ? "No anti-pattern tokens detected." : $"Found forbidden token(s): {string.Join(", ", hit)}"));
            if (!ok) driftFlags.Add("forbidden_code_pattern");
        }

        return MechanicalScoring.FinalizeResult(parsedCleanly: true, truncated, checks, driftFlags, cap);
    }

    private static TargetChangeItem ToTargetChangeItem(BenchmarkTargetSpec spec) =>
        new(
            Id: spec.Id,
            FilePath: spec.FilePath,
            Description: spec.Description,
            TargetSymbol: spec.TargetSymbol,
            Action: spec.Action,
            SearchAnchor: spec.SearchAnchor,
            DependsOn: spec.DependsOn,
            Provides: spec.Provides,
            Consumes: spec.Consumes);

    private static readonly Regex PlaceholderPattern = new(
        @"//\s*\.\.\.|/\*\s*\.\.\.\s*\*/|//\s*(?:existing code|rest of|unchanged|implement logic here|todo:\s*implement)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        TimeSpan.FromMilliseconds(150));

    private static bool ContainsPlaceholderComment(string code) =>
        !string.IsNullOrEmpty(code) && PlaceholderPattern.IsMatch(code);
}
