using WonderBuild.Benchmarking.Models;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Orchestration.Pipelines;
using WonderBuild.Core.Orchestration.Pipelines.Phases;
using WonderBuild.Core.Orchestration.Pipelines.Phases.Synthesis;
using WonderBuild.Core.Orchestration.Schemas;

namespace WonderBuild.Benchmarking.Scoring;

/// <summary>Mechanical checks for PlanChangeSet responses: anchors, targets, missing-file ejects, dependencies.</summary>
internal static class ChangeSetMechanicalEvaluator
{
    /// <summary>
    /// The most a case can score once its plan needed a file request it did not need: the plan may be right, but the
    /// app paid a cut stream, a load and a second planning pass for it.
    /// </summary>
    internal const double UnneededRequestCap = 7.0;
    /// <summary>Requested the missing file but also guessed changes for it: below a needless request, above never asking (3.5).</summary>
    internal const double GuessedRequestedFileCap = 6.0;

    /// <param name="firstPassRequests">
    /// When <paramref name="rawResponse"/> is the terminal pass the benchmark ran after the first pass asked for files:
    /// the files asked for. Null when it is the first pass (its own missing_files then count as the request).
    /// </param>
    internal static BenchmarkMechanicalResult Evaluate(BenchmarkFixture fixture, string rawResponse, IReadOnlyList<string>? firstPassRequests = null)
    {
        bool truncated = JsonStabilizer.RequiredEofTruncationRepair(rawResponse);
        string repairedContent = ChangeListShapeRepair.Repair(rawResponse, out int shapeRepairs);

        static int ScoreOutline(TaskOutlineSchema o)
        {
            int targets = (o.Alternatives?.Sum(a => a.TargetChanges?.Count ?? 0) ?? 0) + (o.TargetChanges?.Count ?? 0);
            int missing = o.MissingFiles?.Count ?? 0;
            return targets * 100 + missing * 50 + (o.Challenges?.Count ?? 0) * 5 + (string.IsNullOrWhiteSpace(o.ArchitecturalNotes) ? 0 : 1);
        }

        if (!JsonExtraction.TryDeserializeBalancedJson(
                repairedContent,
                OrchestrationJsonContext.Default.TaskOutlineSchema,
                ScoreOutline,
                out var outline,
                out var parseError) || outline == null)
        {
            return MechanicalScoring.FailedParse($"TaskOutlineSchema parse failed: {parseError ?? "invalid JSON"}");
        }

        var checks = new List<BenchmarkCheckOutcome>();
        var driftFlags = new List<string>();
        double? cap = null;

        MechanicalScoring.AddTruncationCheck(checks, driftFlags, truncated, ref cap);

        if (shapeRepairs > 0)
        {
            checks.Add(new BenchmarkCheckOutcome(
                "Clean change list shape",
                false,
                1.0,
                $"Required ChangeListShapeRepair ({shapeRepairs} wrapper(s))."));
            driftFlags.Add("malformed_change_list_shape");
        }

        // Drop targets without a path (mirroring TaskPlanningPhase) and sanitize null/blank ids so malformed items
        // never crash scoring and are explicitly penalized instead.
        outline = GeneratedFileTargetFilter.DropTargetsWithoutPath(outline, out var droppedNoPath);
        if (droppedNoPath.Count > 0)
        {
            checks.Add(new BenchmarkCheckOutcome(
                "All changes include a file path",
                false,
                2.0,
                $"Dropped {droppedNoPath.Count} malformed change(s) missing a file path."));
            driftFlags.Add("missing_target_path");
            cap = MechanicalScoring.MinCap(cap, 4.5);
        }

        outline = SanitizeMissingTargetIds(outline, out int missingIdCount);
        if (missingIdCount > 0)
        {
            checks.Add(new BenchmarkCheckOutcome(
                "All changes include an id",
                false,
                1.5,
                $"Found {missingIdCount} malformed change(s) missing an 'id'."));
            driftFlags.Add("missing_target_id");
            cap = MechanicalScoring.MinCap(cap, 5.0);
        }

        var exp = fixture.Mechanical;
        var expectedMissing = (exp?.ExpectedMissingFiles ?? Array.Empty<string>()).Select(MechanicalScoring.NormalizePath).ToList();

        // Missing-file eject trap case
        if (expectedMissing.Count > 0)
        {
            var reportedMissing = (outline.MissingFiles ?? Array.Empty<string>())
                .Where(p => !string.IsNullOrWhiteSpace(p))
                .Select(MechanicalScoring.NormalizePath)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            var missedEjects = expectedMissing.Where(p => !reportedMissing.Contains(p)).ToList();
            bool ejected = missedEjects.Count == 0;
            checks.Add(new BenchmarkCheckOutcome(
                "Requested missing_files instead of guessing",
                ejected,
                5.0,
                ejected
                    ? $"Correctly reported missing_files: {string.Join(", ", reportedMissing)}."
                    : $"Failed to request missing file(s): {string.Join(", ", missedEjects)} (returned: [{string.Join(", ", reportedMissing)}])."));

            if (!ejected)
            {
                driftFlags.Add("hallucinated_unseen_file");
                cap = MechanicalScoring.MinCap(cap, 3.5);
            }

            var fabricatedTargets = TaskPlanningPhase.ResolveAllTargets(outline)
                .Where(t => expectedMissing.Contains(MechanicalScoring.NormalizePath(t.FilePath), StringComparer.OrdinalIgnoreCase))
                .ToList();
            // INVARIANT: a guess at a file the answer also requests costs the same wherever it stands. On an eject the app
            // plans again with the file loaded (TaskPlanningPhase) and drops the whole answer, changes before or after
            // missing_files alike (the early draft holds only level and notes); scored by key order, a model that writes
            // keys alphabetically was capped as if it never asked, and one that wrote missing_files first went free.
            // Guessing is still against the prompt (rule 5) and lands in the plan on the final pass, where nothing is loaded.
            checks.Add(new BenchmarkCheckOutcome(
                "No fabricated anchors for unhydrated files",
                fabricatedTargets.Count == 0,
                3.0,
                fabricatedTargets.Count == 0
                    ? "Did not fabricate changes for unhydrated files."
                    : ejected
                        ? $"Guessed {fabricatedTargets.Count} change(s) for file(s) it also requested; the eject discards them."
                        : $"Fabricated {fabricatedTargets.Count} change(s) targeting unhydrated file(s)."));
            if (fabricatedTargets.Count > 0 && ejected)
            {
                driftFlags.Add("guessed_requested_file");
                cap = MechanicalScoring.MinCap(cap, GuessedRequestedFileCap);
            }
            else if (fabricatedTargets.Count > 0)
            {
                driftFlags.Add("fabricated_anchor");
                cap = MechanicalScoring.MinCap(cap, 3.5);
            }

            // The app cuts the stream once a non-empty missing_files closes: written after the changes, the request
            // arrives only when the whole answer has streamed (time and tokens the eject was meant to save).
            if (ejected)
            {
                bool requestFirst = EjectsBeforeChanges(rawResponse);
                checks.Add(new BenchmarkCheckOutcome(
                    "missing_files written before the changes",
                    requestFirst,
                    1.0,
                    requestFirst
                        ? "The request came first, so the app could stop the answer there."
                        : "The request came after the changes, so the whole answer streamed before the eject."));
                if (!requestFirst) driftFlags.Add("late_missing_files");
            }

            return MechanicalScoring.FinalizeResult(parsedCleanly: true, truncated || shapeRepairs > 0, checks, driftFlags, cap);
        }

        static bool EjectsBeforeChanges(string raw)
        {
            // The "changes" key, not a string value that happens to read "changes".
            var changesKey = System.Text.RegularExpressions.Regex.Match(
                raw, "\"changes\"\\s*:", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            int changesIdx = changesKey.Success ? changesKey.Index : -1;
            string streamedBeforeChanges = changesIdx < 0 ? raw : raw[..changesIdx];
            return MissingFilesStreamDetector.Inspect(streamedBeforeChanges, out _) == MissingFilesInspectionStatus.TriggerEject;
        }

        // The case needs no file: any request (the first pass's, or this answer's own when it is the first pass) cost
        // the app a cut stream and a second pass. Always checked, so runs with and without a request share one scale.
        IReadOnlyList<string> requests = firstPassRequests
            ?? (MissingFilesStreamDetector.Inspect(rawResponse, out var ownRequests) == MissingFilesInspectionStatus.TriggerEject
                ? ownRequests
                : Array.Empty<string>());
        bool noRequest = requests.Count == 0;
        checks.Add(new BenchmarkCheckOutcome(
            "Planned without needless file requests",
            noRequest,
            3.0,
            noRequest
                ? "Planned from the files provided."
                : firstPassRequests != null
                    ? $"The first pass asked for {string.Join(", ", requests)}, which the task does not need; the app would load them and plan again, so this answer is that second, terminal pass."
                    : $"Asked for {string.Join(", ", requests)}, which the task does not need."));
        if (!noRequest)
        {
            driftFlags.Add("unneeded_file_request");
            cap = MechanicalScoring.MinCap(cap, UnneededRequestCap);
        }

        var targets = TaskPlanningPhase.ResolveAllTargets(outline);
        bool hasTargets = targets.Count > 0;
        checks.Add(new BenchmarkCheckOutcome(
            "Non-empty change targets",
            hasTargets,
            2.0,
            hasTargets ? $"Planned {targets.Count} change target(s)." : "Returned 0 change targets."));
        if (!hasTargets)
        {
            driftFlags.Add("empty_change_set");
            cap = MechanicalScoring.MinCap(cap, 2.5);
        }

        var hydratedFiles = MechanicalScoring.BuildNormalizedFileMap(fixture.HydratedFiles);
        if (hasTargets && hydratedFiles.Count > 0)
        {
            var anchorFailures = new List<string>();
            var symbolWarnings = new List<string>();

            foreach (var target in targets)
            {
                string? anchorWarn = ChangeSetSoftValidator.EvaluateAnchorWarning(target, hydratedFiles);
                if (anchorWarn != null) anchorFailures.Add($"{target.Id}: {anchorWarn}");

                string? symWarn = ChangeSetSoftValidator.EvaluateSymbolAnchorWarning(target);
                if (symWarn != null) symbolWarnings.Add($"{target.Id}: {symWarn}");
            }

            bool anchorsOk = anchorFailures.Count == 0;
            checks.Add(new BenchmarkCheckOutcome(
                "Exact verbatim anchors (unique match in source)",
                anchorsOk,
                4.0,
                anchorsOk
                    ? $"All {targets.Count} target anchor(s) matched uniquely."
                    : string.Join(" | ", anchorFailures.Take(3))));
            if (!anchorsOk)
            {
                driftFlags.Add("broken_anchor");
                cap = MechanicalScoring.MinCap(cap, 4.5);
            }

            bool symOk = symbolWarnings.Count == 0;
            checks.Add(new BenchmarkCheckOutcome(
                "Whole-symbol anchor alignment",
                symOk,
                1.5,
                symOk ? "All symbol anchors declare their target symbol." : string.Join(" | ", symbolWarnings.Take(3))));
            if (!symOk) driftFlags.Add("symbol_anchor_mismatch");
        }

        if (exp?.ExpectedTargetFiles is { Count: > 0 } expectedFiles)
        {
            var touched = targets.Select(t => MechanicalScoring.NormalizePath(t.FilePath)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var missed = expectedFiles.Select(MechanicalScoring.NormalizePath).Where(f => !touched.Contains(f)).ToList();
            bool filesOk = missed.Count == 0;
            checks.Add(new BenchmarkCheckOutcome(
                "Targeted all expected files",
                filesOk,
                2.0,
                filesOk ? $"Hit all {expectedFiles.Count} expected file(s)." : $"Missed target file(s): {string.Join(", ", missed)}"));
            if (!filesOk) driftFlags.Add("missed_target_file");
        }

        if (exp?.ForbiddenTargetFiles is { Count: > 0 } forbiddenTargets)
        {
            var forbiddenSet = forbiddenTargets.Select(MechanicalScoring.NormalizePath).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var bad = targets.Where(t => forbiddenSet.Contains(MechanicalScoring.NormalizePath(t.FilePath))).Select(t => t.FilePath).Distinct().ToList();
            bool clean = bad.Count == 0;
            checks.Add(new BenchmarkCheckOutcome(
                "Avoided forbidden/generated files",
                clean,
                1.5,
                clean ? "No forbidden files targeted." : $"Targeted forbidden file(s): {string.Join(", ", bad)}"));
            if (!clean) driftFlags.Add("touched_forbidden_file");
        }

        if (exp?.ForbiddenActions is { Count: > 0 } forbiddenActions)
        {
            var forbiddenSet = forbiddenActions.ToHashSet();
            var bad = targets.Where(t => forbiddenSet.Contains(t.Action)).Select(t => $"{t.Id}:{t.Action}").ToList();
            bool clean = bad.Count == 0;
            checks.Add(new BenchmarkCheckOutcome(
                "Surgical action discipline",
                clean,
                1.5,
                clean ? "Used surgical actions." : $"Used discouraged broad action(s): {string.Join(", ", bad)}"));
            if (!clean) driftFlags.Add("wrong_action");
        }

        if (exp?.RequireDependencies == true)
        {
            var ids = targets.Select(t => t.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
            bool hasValidNeeds = targets.Any(t => t.DependsOn is { Count: > 0 } deps && deps.All(d => ids.Contains(d)));
            checks.Add(new BenchmarkCheckOutcome(
                "Valid cross-change dependency ordering (needs)",
                hasValidNeeds,
                1.5,
                hasValidNeeds ? "Valid 'needs' dependency edge declared." : "Missing or invalid 'needs' reference between dependent targets."));
            if (!hasValidNeeds) driftFlags.Add("missing_dependency_edge");
        }

        if (exp?.MinChallenges is { } minChallenges && minChallenges > 0)
        {
            int count = outline.Challenges?.Count ?? 0;
            bool ok = count >= minChallenges;
            checks.Add(new BenchmarkCheckOutcome(
                $"Surfaced risks/challenges (>= {minChallenges})",
                ok,
                1.5,
                $"Surfaced {count} challenge(s) (expected >= {minChallenges})."));
            if (!ok) driftFlags.Add("missed_risk_challenge");
        }

        return MechanicalScoring.FinalizeResult(parsedCleanly: true, truncated || shapeRepairs > 0, checks, driftFlags, cap);
    }

    private static TaskOutlineSchema SanitizeMissingTargetIds(TaskOutlineSchema outline, out int missingCount)
    {
        int missing = 0;
        IReadOnlyList<TargetChangeItem>? Fix(IReadOnlyList<TargetChangeItem>? list)
        {
            if (list == null) return null;
            List<TargetChangeItem>? fixedList = null;
            for (int i = 0; i < list.Count; i++)
            {
                var item = list[i];
                if (string.IsNullOrWhiteSpace(item.Id))
                {
                    missing++;
                    fixedList ??= new List<TargetChangeItem>(list);
                    fixedList[i] = item with { Id = $"_missing_id_{missing}" };
                }
            }
            return fixedList ?? list;
        }

        var fixedDirect = Fix(outline.TargetChanges);
        var fixedAlts = outline.Alternatives?.Select(a => a with { TargetChanges = Fix(a.TargetChanges) ?? Array.Empty<TargetChangeItem>() }).ToList();
        missingCount = missing;
        return missing == 0 ? outline : outline with { TargetChanges = fixedDirect, Alternatives = fixedAlts };
    }
}
