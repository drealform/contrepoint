using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Llm.PromptCache;
using WonderBuild.Core.Orchestration.Schemas;
using WonderBuild.Core.Prompts;

namespace WonderBuild.Core.Orchestration.Pipelines.Phases;

/// <summary>A validated planning answer, or why there is none. Streamed as the planning call's final payload.</summary>
public sealed record PlanDraftOutcome(
    PlanDraftSchema? Draft,
    IReadOnlyList<PlanDraftIssue> Issues,
    string? Error
) : IStructuredPayload
{
    public bool Succeeded => Draft != null && Error == null;
}

/// <summary>What one planning call needs besides its context: the goal, attachments, mode and the known files.</summary>
public sealed record PlanDraftRequest(
    string Goal,
    IReadOnlyList<PromptAttachment>? Attachments,
    bool IsQuickMode,
    IReadOnlyCollection<string>? KnownFiles,
    string ProfileName,

    // Set when this call revises a plan; BuildRevisionSection turns it into the request's revision part.
    PlanRevisionRequest? Revision = null,

    // Pinned (or focused) Arch node invariants and 1-hop contracts placed in T1 ArchitecturalScope.
    string? ArchitecturalScope = null,

    // Craft radar: when true, appends plan.craft so the planner flags self-contained algorithmic slices with [Craft].
    bool EnableCraftMode = false,

    // How the planner writes each task's prompt: plan.rules.direction or plan.rules.exact after the rules.
    PlanTaskPromptStyle TaskPromptStyle = PlanTaskPromptStyle.Direction,
    // Whether a planned workspace-relative path exists on disk, so a file the outline does not show is not flagged.
    Func<string, bool>? FileExists = null);

/// <summary>What a re-plan sends: the current plan (ids by position), the pinned ids and the notes.</summary>
public sealed record PlanRevisionRequest(PlanDraftSchema Current, IReadOnlyList<string> PinnedIds, IReadOnlyList<string> Notes);

/// <summary>Sends one composed planning prompt; calls <c>onAnswer</c> with the model's answer when there is one.</summary>
public delegate IAsyncEnumerable<PromptExecutionProgress> PlanDraftTransport(
    ComposedPrompt prompt,
    Action<string> onAnswer,
    CancellationToken ct);

/// <summary>
/// The planning call (goal → tasks, docs/plan-feature.md): one structured call on the same context as Phase 0 and Ask
/// (cached prefix, journal, lean outline, editor). Pillar 3: the model slices the goal into tasks and writes no code.
/// </summary>
public static class PlanDraftingPhase
{
    public const string PhaseId = WonderBuild.Core.Telemetry.LlmDispatchPhases.Plan;
    public const string PhaseName = "Plan: Task Breakdown";

    /// <summary>One re-dispatch when the answer does not parse or fails validation, as Phase 0 does for truncated JSON.</summary>
    public const int MaxAttempts = 2;

    /// <summary>The plan tool with the catalog's current description.</summary>
    public static StructuredOutputSpec CreateOutputSpec(IPromptCatalog prompts) => OrchestrationToolSpecs.SubmitTaskPlan(prompts);

    /// <summary>
    /// The planner rules with the validator's limits filled in, then the rule on how task prompts are written
    /// (<paramref name="taskPromptStyle"/>: plan.rules.direction or plan.rules.exact).
    /// </summary>
    public static string PlannerRules(IPromptCatalog prompts, PlanTaskPromptStyle taskPromptStyle = PlanTaskPromptStyle.Direction)
    {
        ArgumentNullException.ThrowIfNull(prompts);
        string rules = prompts.Format(PromptIds.PlanRules,
            ("max_files_per_task", PlanDraftValidator.MaxFilesPerTaskText),
            ("max_tasks", PlanDraftValidator.MaxTasksText));
        return $"{rules}\n{prompts.Get(TaskPromptRuleId(taskPromptStyle))}";
    }

    /// <summary>The prompt id of the rule on how task prompts are written.</summary>
    public static string TaskPromptRuleId(PlanTaskPromptStyle style) => style switch
    {
        PlanTaskPromptStyle.Direction => PromptIds.PlanRulesDirection,
        PlanTaskPromptStyle.Exact => PromptIds.PlanRulesExact,
        _ => throw new ArgumentOutOfRangeException(nameof(style), style, "Unknown task prompt style.")
    };

    public static string BuildDirective(IPromptCatalog prompts, bool isQuickMode, bool enableCraftMode = false, PlanTaskPromptStyle taskPromptStyle = PlanTaskPromptStyle.Direction)
    {
        ArgumentNullException.ThrowIfNull(prompts);
        string role = prompts.Get(PromptIds.PlanRole);
        string rules = enableCraftMode
            ? $"{PlannerRules(prompts, taskPromptStyle)}\n\n{prompts.Get(PromptIds.PlanCraft)}"
            : PlannerRules(prompts, taskPromptStyle);
        return isQuickMode
            ? $"{role}\n{prompts.Get(PromptIds.PlanQuick)}\n\n{rules}"
            : $"{role}\n{rules}";
    }

    /// <summary>
    /// The revision part of a re-plan's request: the current plan (with the user's edits, ids by position), the pinned
    /// ids and the notes. Pinned tasks are also restored in code afterwards; telling the model only keeps the rest of
    /// its plan consistent with them.
    /// </summary>
    public static string BuildRevisionSection(IPromptCatalog prompts, PlanRevisionRequest revision)
    {
        ArgumentNullException.ThrowIfNull(prompts);
        ArgumentNullException.ThrowIfNull(revision);
        string json = System.Text.Json.JsonSerializer.Serialize(revision.Current, OrchestrationJsonContext.Default.PlanDraftSchema);
        var sb = new System.Text.StringBuilder();
        AppendLines(sb, prompts.Get(PromptIds.PlanRevisionIntro));
        if (revision.PinnedIds.Count > 0)
        {
            AppendLines(sb, prompts.Format(PromptIds.PlanRevisionPinned, ("ids", string.Join(", ", revision.PinnedIds))));
        }

        AppendLines(sb, prompts.Get(PromptIds.PlanRevisionNotes));
        foreach (string note in revision.Notes) sb.AppendLine($"- {note}");
        AppendLines(sb, prompts.Get(PromptIds.PlanRevisionCurrent));
        sb.Append(json);
        return sb.ToString();
    }

    /// <summary>The note added to a re-dispatch after a rejected answer, so the model fixes what was wrong.</summary>
    public static string RetryNote(IPromptCatalog prompts, string error)
    {
        ArgumentNullException.ThrowIfNull(prompts);
        return "\n\n" + prompts.Format(PromptIds.PlanRetry, ("error", error));
    }

    public static PhaseTail BuildTail(
        IPromptCatalog prompts,
        string goal,
        IReadOnlyList<PromptAttachment>? attachments,
        bool isQuickMode,
        string? retryError = null,
        PlanRevisionRequest? revision = null,
        string? architecturalScope = null,
        bool enableCraftMode = false,
        PlanTaskPromptStyle taskPromptStyle = PlanTaskPromptStyle.Direction) =>
        new(
            UserPrompt: (revision == null ? goal : $"{goal}\n\n{BuildRevisionSection(prompts, revision)}") + (retryError == null ? string.Empty : RetryNote(prompts, retryError)),
            TargetScope: null,
            OutputSpec: CreateOutputSpec(prompts),
            OutputDirective: BuildDirective(prompts, isQuickMode, enableCraftMode, taskPromptStyle),
            Attachments: attachments,
            ArchitecturalScope: architecturalScope);

    // Each line of a (possibly multi-line) prompt is its own line of the section, as when the text lived in code.
    private static void AppendLines(System.Text.StringBuilder sb, string text)
    {
        foreach (string line in text.Split('\n')) sb.AppendLine(line);
    }

    /// <summary>
    /// Runs the planning call: compose, send, parse and validate. An answer that does not parse or fails validation is
    /// sent back once with the reason. Ends with a <see cref="PlanDraftOutcome"/> payload; a rejected or missing answer
    /// also carries an "Error:" status, so the run counts as failed.
    /// </summary>
    public static async IAsyncEnumerable<PromptExecutionProgress> RunAsync(
        IPromptCatalog prompts,
        PlanDraftRequest request,
        Func<PhaseTail, ComposedPrompt> compose,
        PlanDraftTransport send,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(prompts);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(compose);
        ArgumentNullException.ThrowIfNull(send);
        string? retryError = null;

        for (int attempt = 1; attempt <= MaxAttempts; attempt++)
        {
            var composed = compose(BuildTail(prompts, request.Goal, request.Attachments, request.IsQuickMode, retryError, request.Revision, request.ArchitecturalScope, request.EnableCraftMode, request.TaskPromptStyle));
            yield return new PromptExecutionProgress(string.Empty, StructuredPayload: composed.Composition);

            string? answer = null;
            bool cutAtOutputLimit = false;
            await foreach (var progress in send(composed, content => answer = content, ct).WithCancellation(ct))
            {
                cutAtOutputLimit |= progress.CutAtOutputLimit;
                yield return progress;
            }

            if (answer == null)
            {
                yield return new PromptExecutionProgress(string.Empty, StatusMessage: $"Error: the planning call failed ({request.ProfileName}).");
                yield break;
            }

            var outcome = Parse(answer, request.KnownFiles, cutAtOutputLimit, request.FileExists);
            if (outcome.Succeeded || attempt == MaxAttempts)
            {
                yield return Result(outcome);
                yield break;
            }

            retryError = outcome.Error;
            yield return new PromptExecutionProgress(
                string.Empty,
                LogMessage: $"[{DateTime.Now:HH:mm:ss.fff}] [PLAN] Answer rejected on attempt {attempt}/{MaxAttempts}: {retryError} Re-dispatching.");
        }
    }

    private static PromptExecutionProgress Result(PlanDraftOutcome outcome)
    {
        if (!outcome.Succeeded)
        {
            return new PromptExecutionProgress(string.Empty, StatusMessage: $"Error: {outcome.Error}", StructuredPayload: outcome);
        }

        int tasks = outcome.Draft!.Tasks?.Count ?? 0;
        string status = tasks == 0 ? "Plan: the goal is too big for one plan." : $"Plan drafted: {tasks} task(s).";
        return new PromptExecutionProgress(
            string.Empty,
            StatusMessage: status,
            StructuredPayload: outcome,
            LogMessage: $"[{DateTime.Now:HH:mm:ss.fff}] [PLAN] {status} {outcome.Issues.Count} warning(s).");
    }

    /// <summary>Parses and validates the model's answer. Unknown levels or categories fail the parse (no silent defaults).</summary>
    /// <param name="cutAtOutputLimit">
    /// The call's progress said the model stopped at its output limit (<see cref="PromptExecutionProgress.CutAtOutputLimit"/>):
    /// the answer is truncated whatever its JSON looks like.
    /// </param>
    /// <param name="fileExists">Whether a planned path exists on disk (<see cref="PlanDraftValidator.Validate"/>).</param>
    public static PlanDraftOutcome Parse(string? content, IReadOnlyCollection<string>? knownFiles, bool cutAtOutputLimit = false, Func<string, bool>? fileExists = null)
    {
        if (cutAtOutputLimit || JsonStabilizer.AppearsTruncated(content))
        {
            return new PlanDraftOutcome(null, [], "The plan could not be read: response was truncated before completing the JSON plan.");
        }

        if (!JsonExtraction.TryDeserializeBalancedJson(
                content ?? string.Empty,
                OrchestrationJsonContext.Default.PlanDraftSchema,
                ScoreDraft,
                out var draft,
                out string? parseError))
        {
            return new PlanDraftOutcome(null, [], $"The plan could not be read: {parseError ?? "no plan JSON in the answer"}.");
        }

        var issues = PlanDraftValidator.Validate(draft, knownFiles, fileExists);
        string? errors = issues.ErrorSummary();
        return errors == null
            ? new PlanDraftOutcome(draft, issues, null)
            : new PlanDraftOutcome(null, issues, errors);
    }

    /// <summary>
    /// A fragment without a task list scores 0 and is rejected; a full plan outscores a stray task object. Missing notes
    /// are left to the validator, so the model is told what is wrong.
    /// </summary>
    internal static int ScoreDraft(PlanDraftSchema draft) => draft.Tasks == null ? 0 : draft.Tasks.Count + 1;
}
