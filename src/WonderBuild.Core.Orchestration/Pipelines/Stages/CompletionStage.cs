using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.Ipc;
using WonderBuild.Core.Models;
using WonderBuild.Core.Orchestration.Pipelines.Phases;
using WonderBuild.Core.Orchestration.Pipelines.Phases.Synthesis;

namespace WonderBuild.Core.Orchestration.Pipelines.Stages;

/// <summary>
/// Turns the plan and the generated code into the final, staged plan: applies the synthesizer's anchors, adds soft
/// validation warnings (never blocking), logs how much of Phase 2's context was used, and reports timings and models.
/// </summary>
internal sealed class CompletionStage : IPipelineStage
{
    private readonly IEditorPeripheral? _peripheral;
    private readonly ChangeSetAssemblyService _assembly;
    private readonly ModelProviderConfig _profile;

    public CompletionStage(IEditorPeripheral? peripheral, ChangeSetAssemblyService assembly, ModelProviderConfig profile)
    {
        _peripheral = peripheral;
        _assembly = assembly;
        _profile = profile;
    }

    public async IAsyncEnumerable<PromptExecutionProgress> RunAsync(PipelineRun run, [EnumeratorCancellation] CancellationToken ct)
    {
        var plan = run.Phase1 ?? throw new InvalidOperationException("Completion needs a plan.");
        var synthesis = run.Synthesis ?? throw new InvalidOperationException("Completion needs Phase 2's results.");

        var targets = ChangeSetAssemblyService.ApplyAnchorOverrides(plan.AllTargets, synthesis.Anchors);
        var targetFiles = TargetFilePaths(plan, targets);
        var warnings = PlannedCallerCheck.Merge(
            PlannedCallerCheck.Merge(await SoftValidationWarningsAsync(run, targets, targetFiles, synthesis.Code, ct), synthesis.CallerWarnings),
            synthesis.MissingFileWarnings);
        if (warnings.Count > 0)
        {
            var flagged = string.Join(" | ", warnings.Select(w => $"{w.Key}: {w.Value}"));
            yield return PipelineLog.Log("PHASE 2 SOFT VALIDATION", $"{warnings.Count} mutation(s) flagged for review (all staged normally): {flagged}");
        }

        // Measurement only: how much of what Phase 2 was sent its output actually used.
        var usage = Phase2ContextUsageAnalyzer.Analyze(
            synthesis.Segment.R0_BaseContext, targets, synthesis.Code.Values.Concat(synthesis.Anchors.Values), run.SymbolMap);
        Serilog.Log.Information("[PHASE 2 CONTEXT] {Summary}", usage.Summary());
        yield return PipelineLog.Log("PHASE 2 CONTEXT", usage.Summary());

        var finalPlan = _assembly.AssembleChangeSet(plan.Outline, targets, synthesis.Code, warnings);
        var codegen = synthesis.SynthesisModel;
        yield return new PromptExecutionProgress(
            JsonSerializer.Serialize(finalPlan, OrchestrationJsonContext.Default.SovereignFlowResponse),
            plan.AllTargets.Count == 0 ? NoChangesStatus : CompletedStatus(plan.AllTargets.Count, WithoutCode(plan, synthesis)),
            codegen.IsFallback,
            codegen.Profile.ProfileName,
            StructuredPayload: finalPlan,
            LogMessage: CompletionReport(run, plan, synthesis),
            FileBaselines: run.FileTexts.BaselinesFor(targetFiles, run.SymbolMap));
    }

    /// <summary>The closing diagnostics: Phase 2 result, timings and each phase's model (the runner parses the last two).</summary>
    private string CompletionReport(PipelineRun run, Phase1Result plan, SynthesisOutcome synthesis)
    {
        double phase2 = synthesis.Duration.Elapsed.TotalSeconds;
        return string.Join("\n",
            PipelineLog.Line("PHASE 2 DONE", $"Code synthesis completed in {phase2:0.00}s ({synthesis.Code.Count}/{plan.AllTargets.Count} mutations processed)."),
            PipelineLog.Line("COMPLETE", "=== All Operations Finished Successfully ==="),
            PipelineLog.Line("TIMING", $"Total Response Time: {run.Total.Elapsed.TotalSeconds:0.00}s (Phase 0: {run.Phase0Duration.TotalSeconds:0.00}s | Phase 1: {plan.Duration.TotalSeconds:0.00}s | Phase 2: {phase2:0.00}s)."),
            PipelineLog.Line("MODELS", $"Phase 0: {ModelLabel(PhaseProfileResolver.ResolveDiscoveryProfile(_profile, run.Settings.AgentProfiles))} | Phase 1: {ModelLabel(plan.Profile)} | Phase 2: {ModelLabel(synthesis.SynthesisModel.Profile)}"),
            plan.AllTargets.Count == 0
                ? PipelineLog.Line("STAGING", "No changes: the plan has no targets, so nothing was staged.")
                : WithoutCode(plan, synthesis) is var failed and > 0
                    ? PipelineLog.Line("STAGING", $"{plan.AllTargets.Count - failed} of {plan.AllTargets.Count} mutations staged in Visual Staging Area; {failed} have no code (Retry Failed generates them again).")
                    : PipelineLog.Line("STAGING", $"All {plan.AllTargets.Count} mutations staged in Visual Staging Area. Ready for review."));
    }

    /// <summary>The changes Phase 2 produced no code for (a deletion needs none and counts as done).</summary>
    private static int WithoutCode(Phase1Result plan, SynthesisOutcome synthesis) =>
        plan.AllTargets.Count(t => !synthesis.Code.ContainsKey(t.Id));

    /// <summary>The run's closing status: how many changes are staged, and how many came out without code.</summary>
    internal static string CompletedStatus(int total, int withoutCode) => withoutCode == 0
        ? $"Completed: {total} mutations staged."
        : $"Completed: {total - withoutCode} of {total} mutations staged, {withoutCode} failed (Retry Failed generates them again).";

    /// <summary>The status of a run whose plan has no changes: it can be right, so it is not a failure, but it is said plainly.</summary>
    public const string NoChangesStatus = "Completed: no changes. The plan has no targets.";

    /// <summary>The model a phase actually ran on, with its profile (after any fallback).</summary>
    private static string ModelLabel(ModelProviderConfig profile) => $"{profile.ModelName} ({profile.ProfileName})";

    /// <summary>
    /// Builds TargetId → warning text for the soft validator. Reads every target file the symbol map resolves (of the
    /// plan and of every alternative) once through the editor and records it as a change baseline source (an earlier read
    /// wins); anchor counts and consumed names the lean outline leaves out (private `_` fields) are checked against the
    /// checkable targets' files only. Files that cannot be resolved or read are not checked. A failed read never stops
    /// the pipeline: anchor checks are skipped while the consumes check still runs against the outline.
    /// </summary>
    private async Task<IReadOnlyDictionary<string, string>> SoftValidationWarningsAsync(
        PipelineRun run,
        IReadOnlyList<TargetChangeItem> targets,
        IReadOnlyList<string> baselinePaths,
        IReadOnlyDictionary<string, string> code,
        CancellationToken ct)
    {
        var fileContents = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (_peripheral is { IsConnected: true })
        {
            var checkablePaths = targets
                .Where(t => ChangeSetSoftValidator.IsAnchorCheckable(t) || ChangeSetSoftValidator.IsConsumesCheckable(t))
                .Select(t => t.FilePath)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            var outlinePathByTarget = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var path in baselinePaths)
            {
                if (outlinePathByTarget.ContainsKey(path) || fileContents.ContainsKey(path)) continue;

                if (ChangeSetSoftValidator.ResolveOutlinePath(path, run.SymbolMap) is { } outlinePath) outlinePathByTarget[path] = outlinePath;
                else if (checkablePaths.Contains(path)) fileContents[path] = string.Empty; // unresolvable: the anchor check is skipped
            }

            var contentByPath = await ReadTargetFilesAsync(run, outlinePathByTarget.Values, ct);
            foreach (var (targetPath, outlinePath) in outlinePathByTarget)
            {
                if (checkablePaths.Contains(targetPath) && contentByPath.TryGetValue(outlinePath, out var content)) fileContents[targetPath] = content;
            }
        }

        return ChangeSetSoftValidator.Evaluate(
            targets, fileContents, ChangeSetSoftValidator.CollectSymbolNames(run.SymbolMap), code, run.SymbolMap, run.PredecessorSymbols);
    }

    /// <summary>Reads the files and records them in the run (an earlier read of a file wins); empty when the read fails.</summary>
    private async Task<IReadOnlyDictionary<string, string>> ReadTargetFilesAsync(PipelineRun run, IEnumerable<string> paths, CancellationToken ct)
    {
        var contentByPath = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var distinct = paths.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (distinct.Count == 0) return contentByPath;

        try
        {
            var read = await _peripheral!.ReadFilesBatchAsync(distinct, ct);
            run.FileTexts.RecordAll(read);
            foreach (var (filePath, content) in read) contentByPath[filePath] = content;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            Serilog.Log.Warning(ex, "[PHASE 2 SOFT VALIDATION] File content read failed; anchor checks skipped for this run.");
        }
        return contentByPath;
    }

    /// <summary>Every target file of the plan: the direct targets, every alternative's and the active ones.</summary>
    private static IReadOnlyList<string> TargetFilePaths(Phase1Result plan, IReadOnlyList<TargetChangeItem> targets)
    {
        var outline = plan.Outline;
        return (outline.TargetChanges ?? Enumerable.Empty<TargetChangeItem>())
            .Concat(outline.Alternatives?.SelectMany(a => a.TargetChanges ?? Enumerable.Empty<TargetChangeItem>()) ?? Enumerable.Empty<TargetChangeItem>())
            .Concat(targets)
            .Select(t => t.FilePath)
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }
}
