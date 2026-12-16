using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.History;
using WonderBuild.Core.Ipc;
using WonderBuild.Core.Llm.Logging;
using WonderBuild.Core.Llm.PromptCache;
using WonderBuild.Core.Llm.Schemas;
using WonderBuild.Core.Orchestration.Schemas;
using WonderBuild.Core.Prompts;

using WonderBuild.Core.Orchestration.Pipelines;

namespace WonderBuild.Core.Orchestration.Pipelines.Phases;

public sealed record Phase1Result(
    TaskOutlineSchema Outline,
    IReadOnlyList<TargetChangeItem> AllTargets,
    ILlmClient Client,
    ModelProviderConfig Profile,
    bool IsFallback,
    TimeSpan Duration,

    // The model's answer as it arrived (the tool call's arguments), which Phase 2 resends when it continues Phase 1's
    // request over the API (RunChat.OverApi).
    string? Answer = null
);

public sealed class DesignPhase
{
    private readonly StageFailoverExecutor _executor;
    private readonly JsonSerializerOptions _jsonOptions;

    private readonly IPromptCatalog _prompts;

    /// <summary>
    /// The planner directive: role, the Quick delta in Quick mode, the shared planner rules followed by
    /// <paramref name="extraRulesId"/> (a Bug run's rules, after Quick so they win over it), and the terminal directive
    /// on the second (terminal) pass. With a folder scope (<paramref name="scopePatterns"/>), the scope line follows the
    /// rules: plan inside it, and a change needed outside it is planned and named in 'risks' (it is marked, never blocked).
    /// </summary>
    public static string BuildDesignDirective(
        IPromptCatalog prompts, bool isQuickMode, bool isTerminalPass = false, string? extraRulesId = null, IReadOnlyList<string>? scopePatterns = null)
    {
        ArgumentNullException.ThrowIfNull(prompts);
        string role = prompts.Get(PromptIds.TaskPlanningRole);
        string rules = TaskPromptSet.Append(prompts, prompts.Get(PromptIds.TaskPlanningRules), extraRulesId);
        var scope = (scopePatterns ?? Array.Empty<string>()).Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p.Trim()).ToList();
        if (scope.Count > 0)
        {
            rules += "\n" + prompts.Format(PromptIds.TaskPlanningScope, ("scope", string.Join(", ", scope)));
        }
        string baseRole = isQuickMode
            ? $"{role}\n{prompts.Get(PromptIds.TaskPlanningQuick)}\n\n{rules}"
            : $"{role}\n{rules}";

        return isTerminalPass
            ? $"{baseRole}\n\n{prompts.Get(PromptIds.TaskPlanningTerminal)}"
            : baseRole;
    }

    /// <summary>Sends the prompt-cache warm-up on the profile Phase 1 starts on (<see cref="RunContextWarmUp"/>).</summary>
    public System.Threading.Tasks.Task WarmRunContextAsync(LlmRequest request, CancellationToken ct) => _executor.WarmAsync(request, ct);

    public DesignPhase(StageFailoverExecutor executor, IPromptCatalog prompts, JsonSerializerOptions? jsonOptions = null)
    {
        _executor = executor ?? throw new ArgumentNullException(nameof(executor));
        _prompts = prompts ?? throw new ArgumentNullException(nameof(prompts));
        _jsonOptions = jsonOptions ?? OrchestrationJsonContext.Default.Options;
    }

    /// <summary>The change-set tool with the catalog's current description.</summary>
    public StructuredOutputSpec CreateOutputSpec() => OrchestrationToolSpecs.SubmitChangeSet(_prompts);

    private static string GetTimestamp() => DateTime.Now.ToString("HH:mm:ss.fff");

    public async IAsyncEnumerable<PromptExecutionProgress> ExecuteComposedAsync(
        ComposedPrompt composed,
        string? reasoningEffort,
        string? cachedContentName,
        bool allowMissingFilesEject,
        Action<IReadOnlyList<string>>? onEjectTriggered,
        [EnumeratorCancellation] CancellationToken ct,
        Action<Phase1Result> onCompleted,
        WorkspaceSymbolMapPayload? symbolMap = null)
    {
        ArgumentNullException.ThrowIfNull(composed);
        ArgumentNullException.ThrowIfNull(onCompleted);

        var sw = Stopwatch.StartNew();
        var (client, profile, outlineResult, isFallback) = (default(ILlmClient), default(ModelProviderConfig), default(TransportAttemptResult), false);
        bool draftDispatched = false;
        bool ejectChecked = false;
        IReadOnlyList<string>? detectedMissing = null;
        var thinking = new System.Text.StringBuilder();

        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct);

        await foreach (var item in _executor.ExecuteStageWithFailoverAsync(
            "PHASE 1",
            composed.Messages,
            composed.OutputSpec ?? throw new ArgumentException("A design prompt must carry its output spec.", nameof(composed)),
            reasoningEffort,
            cachedContentName,
            linkedCts.Token,
            keepChat: true,
            phaseName: composed.Composition.PhaseName,
            phaseId: PipelinePhases.Design))
        {
            if (item.StructuredPayload is StageAttemptPackage pkg)
            {
                (client, profile, outlineResult, isFallback) = (pkg.Client, pkg.Profile, pkg.Result, pkg.IsFallback);
                if (pkg.Result.ChatHandle is { } handle)
                {
                    // Only the profile that made the chat can continue it, so the handle names the one actually used.
                    yield return new PromptExecutionProgress(string.Empty, KeptChat: new KeptChatHandle(handle, pkg.Profile.ProfileName, PipelinePhases.Design, ChangeKey: null));
                }
            }
            else
            {
                if (item.IsReasoningChunk && !string.IsNullOrEmpty(item.Chunk) && thinking.Length < TaskModelOutput.MaxThinkingChars)
                {
                    thinking.Append(item.Chunk);
                }

                if (allowMissingFilesEject && !ejectChecked && !string.IsNullOrWhiteSpace(item.ContentSnapshot))
                {
                    var status = MissingFilesStreamDetector.Inspect(item.ContentSnapshot, out var missing);
                    if (status == MissingFilesInspectionStatus.TriggerEject)
                    {
                        ejectChecked = true;
                        detectedMissing = missing;
                        onEjectTriggered?.Invoke(missing);
                        linkedCts.Cancel();
                        break;
                    }
                    else if (status == MissingFilesInspectionStatus.Empty)
                    {
                        ejectChecked = true;
                    }
                }

                if (!draftDispatched && !string.IsNullOrWhiteSpace(item.ContentSnapshot))
                {
                    if (DraftChangeSetRootExtractor.TryExtract(item.ContentSnapshot, out var draft))
                    {
                        draftDispatched = true;
                        yield return item with { StructuredPayload = draft };
                        continue;
                    }
                }
                yield return item;
            }
        }

        if (detectedMissing != null && detectedMissing.Count > 0)
        {
            sw.Stop();
            yield return new PromptExecutionProgress(
                string.Empty,
                $"Phase 1: Streaming Eject triggered on {detectedMissing.Count} missing file(s). Expanding context...",
                false,
                LogMessage: $"[{GetTimestamp()}] [PHASE 1 EJECT] Mechanically severed HTTP stream at token 20. Hydrating missing files: {string.Join(", ", detectedMissing)}");
            yield break;
        }

        sw.Stop();

        // 1. Defend against NullReferenceException if StageFailoverExecutor exhausted attempts or timed out
        if (outlineResult == null || client == null || profile == null)
        {
            Serilog.Log.Warning("[PHASE 1] Design completed with no valid result (attempts failed or timed out).");
            yield break;
        }

        // The model's own answer, kept as it arrived, before anything below parses or changes it.
        yield return new PromptExecutionProgress(string.Empty, StructuredPayload: ModelOutputEvent.Raw(
            ModelOutputRecording.PlanStage, outlineResult.Content, thinking.ToString()));

        // 2. Safely parse and log the raw content
        if (!TryParseOutline(outlineResult.Content, out var outline, out var parseError, outlineResult.CutAtOutputLimit))
        {
            string failureReason = parseError ?? "Unknown deserialization failure";

            Serilog.Log.Error("[PHASE 1 ERROR] Schema deserialization failed: {Error}\nPreview: {Preview}\n[Full raw payload preserved in prompts log]", 
                failureReason, 
                LlmPayloadCondenser.GetCondensedPreview(outlineResult.Content, 250));

            yield return new PromptExecutionProgress(
                string.Empty,
                $"Error: Phase 1 schema deserialization failed: {failureReason}",
                LogMessage: $"[{GetTimestamp()}] [PHASE 1 ERROR] Schema deserialization failed after {sw.Elapsed.TotalSeconds:0.00}s: {failureReason}");
            yield break;
        }

        var parsedOutline = outline;
        outline = GeneratedFileTargetFilter.DropGeneratedTargets(outline, symbolMap, out var droppedGenerated);
        outline = GeneratedFileTargetFilter.DropTargetsWithoutPath(outline, out var droppedWithoutPath);
        if (outline.Alternatives is { Count: > 1 } alternatives && alternatives.Any(a => string.IsNullOrWhiteSpace(a.Id)))
        {
            outline = outline with
            {
                Alternatives = alternatives.Select(a => string.IsNullOrWhiteSpace(a.Id) ? a with { Id = Guid.NewGuid().ToString("N") } : a).ToList()
            };
        }

        var planAdjustments = ModelOutputRecording.PlanAdjustments(parsedOutline, droppedGenerated)
            .Concat(ModelOutputRecording.Present(ModelOutputRecording.JsonRepair(ModelOutputRecording.PlanStage, outlineResult.Content)))
            .ToList();
        if (planAdjustments.Count > 0)
        {
            yield return new PromptExecutionProgress(string.Empty, StructuredPayload: ModelOutputEvent.Changes(planAdjustments));
        }
        if (droppedGenerated.Count > 0)
        {
            yield return new PromptExecutionProgress(
                string.Empty,
                $"Phase 1: Skipped {droppedGenerated.Count} change(s) to generated files; the build regenerates them.",
                LogMessage: $"[{GetTimestamp()}] [PHASE 1 GENERATED] Dropped change(s) to generated files: {string.Join(", ", droppedGenerated.Select(t => $"{t.Id} ({t.FilePath} :: {t.TargetSymbol})"))}");
        }

        if (droppedWithoutPath.Count > 0)
        {
            Serilog.Log.Warning("[PHASE 1] Dropped {Count} change(s) without a file path ({Ids}); the change set was malformed. Preview: {Preview}",
                droppedWithoutPath.Count, string.Join(", ", droppedWithoutPath.Select(t => t.Id)), LlmPayloadCondenser.GetCondensedPreview(outlineResult.Content, 250));
            yield return new PromptExecutionProgress(
                string.Empty,
                $"Phase 1: Dropped {droppedWithoutPath.Count} change(s) without a file path; the model's change set was malformed.",
                LogMessage: $"[{GetTimestamp()}] [PHASE 1 MALFORMED] Dropped change(s) without a file path: {string.Join(", ", droppedWithoutPath.Select(t => t.Id))}");
        }

        var allTargets = ResolveAllTargets(outline);

        if (allTargets.Count == 0)
        {
            Serilog.Log.Warning("[PHASE 1 WARN] Plan parsed successfully but returned 0 mutation targets. Preview: {Preview}\n[Full raw payload preserved in prompts log]", 
                LlmPayloadCondenser.GetCondensedPreview(outlineResult.Content, 250));
        }

        var result = new Phase1Result(outline, allTargets, client, profile, isFallback, sw.Elapsed, outlineResult.Content);
        onCompleted(result);

        yield return new PromptExecutionProgress(
            outlineResult.Content,
            $"Phase 1: Plan verified ({allTargets.Count} targets, {outline.Challenges?.Count ?? 0} challenges). Ready for synthesis.",
            isFallback,
            profile.ProfileName,
            StructuredPayload: outline,
            LogMessage: $"[{GetTimestamp()}] [PHASE 1 DONE] Design verified in {sw.Elapsed.TotalSeconds:0.00}s (Difficulty: {outline.ChallengeLevel.ToString().ToUpperInvariant()}).\n" +
                        $"[{GetTimestamp()}] [PHASE 1 SUMMARY] Identified {allTargets.Count} targets across {outline.Alternatives?.Count ?? 0} alternatives with {outline.Challenges?.Count ?? 0} challenges.");
    }    

    public static IReadOnlyList<TargetChangeItem> ResolveAllTargets(TaskOutlineSchema outline)
    {
        ArgumentNullException.ThrowIfNull(outline);

        var targetLookup = new Dictionary<string, TargetChangeItem>(StringComparer.OrdinalIgnoreCase);

        if (SelectSynthesisAlternative(outline) is { } activeAlternative)
        {
            if (activeAlternative.TargetChanges != null)
            {
                foreach (var target in activeAlternative.TargetChanges)
                {
                    targetLookup.TryAdd(target.Id, TaskOutlineNormalizer.CanonicalizeAction(target));
                }
            }
        }
        else if (outline.TargetChanges is { Count: > 0 })
        {
            foreach (var target in outline.TargetChanges)
            {
                targetLookup.TryAdd(target.Id, TaskOutlineNormalizer.CanonicalizeAction(target));
            }
        }

        return MutationDagOrderResolver.ResolveExecutionOrder(targetLookup.Values);
    }

    internal static AlternativeOption? SelectSynthesisAlternative(TaskOutlineSchema outline) =>
        outline.Alternatives is { Count: > 0 } alternatives
            ? alternatives.FirstOrDefault(a => a.IsRecommended) ?? alternatives[0]
            : null;

    /// <param name="cutAtOutputLimit">
    /// The provider said the model stopped at its output limit (<see cref="TransportAttemptResult.CutAtOutputLimit"/>):
    /// the answer is truncated whatever its JSON looks like. Providers that give no reason are judged by the JSON alone.
    /// </param>
    internal static bool TryParseOutline(string rawContent, [NotNullWhen(true)] out TaskOutlineSchema? outline, out string? error, bool cutAtOutputLimit = false)
    {
        static int ScoreOutline(TaskOutlineSchema o)
        {
            int targets = (o.Alternatives?.Sum(a => a.TargetChanges?.Count ?? 0) ?? 0) + (o.TargetChanges?.Count ?? 0);
            return targets * 100 +
                (o.Challenges?.Count ?? 0) * 5 +
                (o.Alternatives?.Count ?? 0) * 10 +
                (string.IsNullOrWhiteSpace(o.ArchitecturalNotes) ? 0 : 1);
        }

        string content = ChangeListShapeRepair.Repair(rawContent, out int repaired);
        if (repaired > 0)
        {
            Serilog.Log.Warning("[PHASE 1] Repaired {Count} option-shaped wrapper(s) in the change list (changes nested in an entry).", repaired);
        }

        // An answer cut off at the output limit (mid-string or multiple unclosed delimiters) must not be silently
        // repaired and accepted as a complete plan: Phase 2 would otherwise synthesize only a partial set of changes.
        if (cutAtOutputLimit || JsonStabilizer.AppearsTruncated(rawContent))
        {
            outline = null;
            error = "Phase 1 response was truncated before completing the JSON plan.";
            return false;
        }

        if (JsonExtraction.TryDeserializeBalancedJson(
            content,
            OrchestrationJsonContext.Default.TaskOutlineSchema,
            ScoreOutline,
            out outline,
            out error))
        {
            return true;
        }

        // A repaired answer that does not parse is parsed as it came.
        if (repaired > 0 && JsonExtraction.TryDeserializeBalancedJson(
            rawContent,
            OrchestrationJsonContext.Default.TaskOutlineSchema,
            ScoreOutline,
            out outline,
            out error))
        {
            return true;
        }

        outline = null;
        error ??= "No valid JSON object matching TaskOutlineSchema found in response.";
        return false;
    }
}
