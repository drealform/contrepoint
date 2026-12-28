using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WonderBuild.Architecture;
using WonderBuild.Architecture.Runs;
using WonderBuild.Core.Attributes;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.History;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Llm.PromptCache;
using WonderBuild.Core.Models;
using WonderBuild.Core.Orchestration;
using WonderBuild.Core.Orchestration.Pipelines;
using WonderBuild.Core.Orchestration.Pipelines.Phases;
using WonderBuild.Core.Orchestration.Tasks;
using WonderBuild.Core.Telemetry;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.Common;
using WonderBuild.Presentation.Common.Abstractions;
using WonderBuild.Presentation.Segments;
using WonderBuild.Presentation.ViewModels.Components;

namespace WonderBuild.Presentation.Services;

/// <summary>Beginning an execution and running the task pipeline.</summary>
public sealed partial class PromptPipelineCoordinator
{
    internal ExecutionRunContext BeginExecution(
        string promptText,
        IReadOnlyList<PromptAttachment>? attachments,
        AttachmentPhases attachmentPhases,
        PlanTaskRun? planTask = null,
        PlanRevisionRun? revision = null,
        PromptType? promptType = null,
        bool? explicitUseCraftStub = null,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var typed = promptType ?? _agentConfig.SelectedPromptType;
        var resolvedType = planTask != null ? PromptType.Task : revision != null ? PromptType.Plan : typed;

        // INVARIANT: read before the run is bound to the session and clears its staging and hydration.
        var askContext = resolvedType == PromptType.Ask
            ? AskContextSelection.RequestFor(_agentConfig.SelectedAskContextMode, SelectedTaskFiles(), SelectedTaskChat())
            : null;

        // A plan task (or re-plan) runs on the profile its plan names; one naming none runs on the profile selected in the
        // UI. INVARIANT: a named profile that no longer exists (renamed or deleted) stops the run here, before anything
        // starts: running on another profile would send the workspace to a provider the user did not pick for this plan.
        string? ownProfile = planTask?.ProfileName ?? revision?.ProfileName;
        var profile = string.IsNullOrWhiteSpace(ownProfile)
            ? _agentConfig.GetActiveProfileConfig()
            : RunSettings.Capture(_settings.Current).FindProfile(ownProfile)
              ?? throw new InvalidOperationException(MissingPlanProfileReason(ownProfile));
        HasExecutedPrompt = true;
        IsGenerating = true;
        string resolvedPrompt = !string.IsNullOrWhiteSpace(promptText)
            ? promptText.Trim()
            : "Please analyze the attached image/file.";

        // The focus from Plan here / Task here is a one-shot payload of the next run of its mode: any Plan run, or a Task
        // run the user starts (a plan's own task never takes it). Other runs leave it pending.
        bool takesFocus = resolvedType == PromptType.Plan || (resolvedType == PromptType.Task && planTask == null);
        var archSelection = _agentConfig.ArchScope.BuildActiveArchSelection(
            takesFocus ? _agentConfig.ArchScope.ConsumePendingFocus(resolvedType) : null);
        // A pinned subsystem without a Level 1 map scopes the run by its folders (it has no anchors to seed). Pins scope
        // Task and Plan runs only (an Ask never reads them), so an Ask keeps the plain folder scope.
        var (scopePatterns, scopeNames) = resolvedType == PromptType.Ask
            ? (_agentConfig.GetActiveScopePatterns(), _agentConfig.GetActiveScopeNames())
            : ArchRunScopeBuilder.FolderScopeFor(archSelection, _agentConfig.GetActiveScopePatterns(), _agentConfig.GetActiveScopeNames());

        // Standalone Task Craft stub is one-shot per completed run: kept intact if the run is cancelled or fails so retry keeps the tick.
        bool standaloneTask = planTask == null && revision == null && explicitUseCraftStub == null && resolvedType == PromptType.Task;
        bool consumedStandaloneCraftStub = standaloneTask && _settings.Current.EnableCraftMode && _agentConfig.IsCraftStubEnabled;
        bool useCraftStub = resolvedType == PromptType.Task
            && _settings.Current.EnableCraftMode
            && (planTask?.UseCraftStub ?? explicitUseCraftStub ?? consumedStandaloneCraftStub);

        var context = new ExecutionRunContext(ct)
        {
            PromptText = resolvedPrompt,
            OpenEditorFile = _peripheralSync.ActiveFilePath,
            Attachments = attachments is { Count: > 0 } ? attachments : null,
            AttachmentPhases = attachmentPhases,
            Reasoning = planTask?.ReasoningLevel ?? revision?.ReasoningLevel ?? _agentConfig.SelectedReasoningLevel,
            PromptType = resolvedType,
            AskContext = askContext,
            Profile = profile,
            ProfileOverride = planTask != null || revision != null ? profile?.ProfileName : null,
            // A Plan prompt's id is chosen up front, so the planning call's history record already names its plan.
            PlanId = planTask?.PlanId ?? (planTask == null && (revision != null || typed == PromptType.Plan) ? Guid.NewGuid() : null),
            PlanRevision = revision,
            // A re-plan writes its tasks the way its plan did; a plan from before the choice existed takes the prompt bar's.
            PlanTaskPromptStyle = revision?.TaskPromptStyle ?? _agentConfig.SelectedPlanTaskPromptStyle,
            ConfirmLargeOutline = planTask?.ConfirmLargeOutline,
            PredecessorSymbols = planTask?.PredecessorSymbols,
            ActiveScopePatterns = scopePatterns,
            ActiveScopeNames = scopeNames,
            ArchSelection = archSelection,
            // Staged changes outside the scope the user set are marked (attached files excepted).
            IsOutsideScope = resolvedType == PromptType.Ask
                ? null
                : OutOfScopeFilter.Create(
                    scopePatterns, archSelection, _peripheralSync.WorkspaceRootPath, attachments?.Select(a => a.FileName)),
            IsQuickMode = _agentConfig.IsQuickMode,
            // A plan task's or revision's prompt is the plan's text, not what the user typed below the pill.
            ListsProblems = planTask == null && revision == null && _problemsTracker?.ListsProblems(resolvedPrompt) == true,
            UseCraftStub = useCraftStub,
            ConsumedStandaloneCraftStub = consumedStandaloneCraftStub
        };

        _generationCts = context.Cts;
        CurrentTaskId = context.TaskId;

        // INVARIANT: bound before the first staging call, so the session is the generating run's from its first change.
        context.Staging = _staging.BeginRun(context.TaskId, planTask?.PlannedTaskId, planTask?.InOwnSession == true);
        SetResponse(context, "Thinking...");
        context.Staging.ApplyBlockedReason = planTask?.ApplyBlockedReason;
        context.Staging.Clear();
        context.Staging.ShowLoadingGraph();
        context.Display.ResetCompositions();
        if (IsShown(context)) _diagnostics.Composition.ResetForNewRun();
        SetHydration(context, Array.Empty<string>(), reported: false);
        Volatile.Write(ref _activeRun, context);
        SetPhase(context, PromptPhaseLabels.For(context.PromptType, null, context.AskContext?.Mode) ?? string.Empty);

        _diagnostics.MarkTaskLogStart();
        LogExecutionStart(context);

        TaskStarting?.Invoke(new TaskStartInfo(
            TaskId: context.TaskId,
            UserPrompt: context.PromptText,
            ActiveFilePath: context.OpenEditorFile,
            ProfileName: profile?.ProfileName,
            ProviderId: profile?.ProviderId ?? "Unknown",
            ModelName: profile?.ModelName ?? "Unknown",
            ReasoningLevel: context.Reasoning,
            PromptType: context.PromptType,
            StartedAtUtc: DateTime.UtcNow,
            Attachments: context.Attachments,
            AttachmentPhases: context.AttachmentPhases,
            ScopeNames: context.ActiveScopeNames,
            ScopePatterns: context.ActiveScopePatterns ?? Array.Empty<string>(),
            PlanId: context.PlanId,
            UseCraftStub: context.UseCraftStub));

        return context;
    }

    /// <summary>Why a plan's run did not start: the profile it names is gone.</summary>
    internal static string MissingPlanProfileReason(string profileName) =>
        $"The plan's profile '{profileName}' no longer exists (renamed or deleted), so nothing was sent. " +
        "Choose a profile for this plan or task, then run it again.";

    /// <summary>
    /// Runs the task through <see cref="TaskRunner"/>, which decides how it ended; this class only shows progress,
    /// stages the plan and raises the history events.
    /// </summary>
    private async Task RunPipelineAsync(ExecutionRunContext context)
    {
        context.Cts.Token.ThrowIfCancellationRequested();
        var throttler = new UiThrottler(50);
        PromptExecutionProgress? pendingProgress = null;

        var request = new TaskRequest(
            TaskId: context.TaskId,
            Prompt: context.PromptText,
            Settings: RunSettings.Capture(_settings.Current, context.ProfileOverride),
            Attachments: context.Attachments,
            AttachmentPhases: context.AttachmentPhases,
            ReasoningLevel: context.Reasoning,
            PromptType: context.PromptType,
            ScopePatterns: context.ActiveScopePatterns,
            IsQuickMode: context.IsQuickMode,
            ConfirmLargeOutline: context.ConfirmLargeOutline ?? (async (tokens, threshold, ct) => context.LargeOutlineConfirmed = await ConfirmLargeOutlineAsync(tokens, threshold, ct)),
            PlanId: context.PlanId,
            PlanRevision: context.PlanRevision?.Revision,
            PredecessorSymbols: context.PredecessorSymbols,
            AskContext: context.AskContext,
            ListsProblems: context.ListsProblems,
            ArchSelection: context.ArchSelection,
            UseCraftStub: context.UseCraftStub,
            ResolveUsageGap: ResolveUsageGapAsync,
            ConfirmLargeContext: ConfirmLargeContextAsync,
            ConfirmTaskSize: (changes, ct) => ConfirmTaskSizeAsync(changes, isPlanTask: context.PlanId != null, ct),
            PlanTaskPromptStyle: context.PlanTaskPromptStyle);

        var outcome = await _runner.RunAsync(request, async progress =>
        {
            if (IsImmediate(progress) || throttler.ShouldUpdate())
            {
                pendingProgress = null;
                await _dispatcher.InvokeAsync(() => ApplyProgress(progress, context));
            }
            else
            {
                pendingProgress = progress;
            }
        }, context.Cts.Token).ConfigureAwait(false);

        if (pendingProgress != null && !context.Cts.IsCancellationRequested)
        {
            await _dispatcher.InvokeAsync(() => ApplyProgress(pendingProgress, context));
        }

        context.ApplyOutcome(outcome);
        context.Outcome = outcome;
        _diagnostics.AppendLog($"[{DateTime.Now:HH:mm:ss}] === PROMPT EXECUTION COMPLETED ({context.Stopwatch.ElapsedMilliseconds} ms) ===");
    }

    /// <summary>
    /// Progress applied at once, never throttled: a throttled item is replaced by the next one and lost, so anything
    /// carried only once (a log line, a payload, the files, a kept chat, the final usage) must not wait.
    /// </summary>
    internal static bool IsImmediate(PromptExecutionProgress progress) =>
        !string.IsNullOrEmpty(progress.LogMessage)
        || progress.StructuredPayload != null
        || progress.HydrationFiles != null
        || progress.KeptChat != null
        || progress.Usage?.IsFinal == true;

    /// <summary>The title of the question asked when usages a task needs could not be looked up (automation answers it by title).</summary>
    public const string UsagesUnavailableTitle = "Usages Unavailable";

    /// <summary>The answers, in button order; the last one (cancel) is what closing the dialog picks.</summary>
    internal static readonly IReadOnlyList<string> UsageGapChoices = new[] { "Retry", "Run without usages", "Cancel" };

    /// <summary>
    /// Asks the user what to do when the editor could not look up usages the task needs. An unattended run cancels:
    /// nobody can answer the choice (automation answers message boxes only), and it must not plan blind.
    /// </summary>
    public async Task<UsageGapChoice> ResolveUsageGapAsync(UsageGap gap, CancellationToken ct)
    {
        if (BrainLaunchOptions.Current.IsUnattended) return UsageGapChoice.Cancel;
        if (_confirmationService == null) return UsageGapChoice.ContinueWithout;

        string? root = _peripheralSync.WorkspaceRootPath;
        if (_usageGapPreferences != null && await _usageGapPreferences.IsSkippedAsync(root, gap.UnloadedProjects, ct))
        {
            _diagnostics.AppendLog($"[{DateTime.Now:HH:mm:ss}] Usages of {string.Join(", ", gap.Symbols)} unavailable ({gap.Reason}); "
                + "run without them, as chosen for this workspace (Settings > Workspace asks again).");
            return UsageGapChoice.ContinueWithout;
        }

        // The box is offered only with named projects: they are what is remembered, so a project that breaks later asks.
        bool offer = _usageGapPreferences is { CanRemember: true } && gap.UnloadedProjects.Count > 0
            && WonderBuild.Core.Ipc.WorkspaceInfoPayload.ComputeWorkspaceKey(root) != null;
        var (choice, dontAsk) = offer
            ? await _confirmationService.ChooseWithCheckAsync(UsagesUnavailableTitle, UsageGapMessage(gap), UsageGapChoices, UsageGapDontAskLabel, ct)
            : (await _confirmationService.ChooseAsync(UsagesUnavailableTitle, UsageGapMessage(gap), UsageGapChoices, ct), false);
        var answer = choice switch
        {
            0 => UsageGapChoice.Retry,
            1 => UsageGapChoice.ContinueWithout,
            _ => UsageGapChoice.Cancel
        };
        // Remembered only with "Run without usages": that is the answer given from then on.
        if (dontAsk && answer == UsageGapChoice.ContinueWithout) await _usageGapPreferences!.SkipAsync(root, gap.UnloadedProjects, ct);
        return answer;
    }

    /// <summary>The checkbox on Usages Unavailable; it takes effect with "Run without usages".</summary>
    public const string UsageGapDontAskLabel = "Don't ask again for this workspace (with Run without usages)";

    internal static string UsageGapMessage(UsageGap gap)
    {
        const int shown = 5;
        string projects = gap.UnloadedProjects.Count == 0
            ? string.Empty
            : "\n\nNot loaded: " + string.Join(", ", gap.UnloadedProjects.Take(shown).Select(Path.GetFileNameWithoutExtension))
              + (gap.UnloadedProjects.Count > shown ? $" and {gap.UnloadedProjects.Count - shown} more" : string.Empty) + ".";
        return $"This task needs the usages of {string.Join(", ", gap.Symbols)}, but {gap.Reason}, so they could not be looked up.{projects}\n\n"
            + "Planned without them, the change can miss callers and tests and break the build.\n\n"
            + "Retry once the editor has loaded the projects (VS Code: the C# output and C# Doctor, an outdated .NET SDK is a common "
            + "cause; Visual Studio: unloaded projects in Solution Explorer, often a missing workload such as .NET MAUI or Android), "
            + "run without the usages, or cancel.";
    }

    // The sessions whose large contexts were accepted, since the app started.
    private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, byte> _largeContextSessions = new();

    /// <summary>Asks before a very large context is sent, until the first Yes in the session.</summary>
    public async Task<bool> ConfirmLargeContextAsync(int tokens, CancellationToken ct)
    {
        var session = _history?.ActiveSession?.Id ?? Guid.Empty;
        if (_confirmationService == null || _largeContextSessions.ContainsKey(session)) return true;

        bool goOn = await _confirmationService.ConfirmAsync(
            "Large context",
            $"This request sends about {tokens:N0} tokens, so it can be slow and costly. Scopes and shorter knowledge files make it smaller.\n\n" +
            "Continue? If you do, this session won't ask again.",
            ct);
        if (goOn) _largeContextSessions.TryAdd(session, 0);
        return goOn;
    }

    /// <summary>The title of the question asked when a task's design has many changes.</summary>
    public const string TaskTooBigTitle = "This task is too big";

    /// <summary>The answers, in button order; the last one is what closing the dialog picks.</summary>
    internal static readonly IReadOnlyList<string> TaskSizeChoices = new[] { "Generate anyway", "Stop" };

    /// <summary>Asks before the code of a task with many changes is generated. An unattended run goes on: nobody is there to split it.</summary>
    public async Task<bool> ConfirmTaskSizeAsync(int changes, bool isPlanTask, CancellationToken ct)
    {
        if (_confirmationService == null || BrainLaunchOptions.Current.IsUnattended) return true;

        string advice = isPlanTask
            ? "Better: stop, then Re-plan with a note to split this task into smaller ones."
            : "Better: stop, then run it in Plan mode, which splits it into small tasks, or ask for one part of it at a time.";
        return await _confirmationService.ChooseAsync(
            TaskTooBigTitle,
            $"Its design has {changes} changes. Above {TaskSizeCheck.AskAboveChanges}, a task is hard to follow and slow to apply.\n\n" +
            $"{advice}\n\nNo code has been generated yet.",
            TaskSizeChoices,
            ct) == 0;
    }

    public async Task<bool> ConfirmLargeOutlineAsync(int tokens, int threshold, CancellationToken ct)
    {
        if (_confirmationService == null) return true;
        return await _confirmationService.ConfirmAsync(
            "Large Workspace AST Warning",
            $"The workspace symbol outline is {tokens:N0} tokens, exceeding the configured {threshold:N0} token limit for this workspace.\n\n" +
            "Sending a very large AST outline adds latency and cost. " +
            "Use Scopes to send only the parts you are working on: the Scope chip under the prompt, or Pin as scope on the Architecture map.\n\n" +
            "Do you want to proceed with prompt execution?",
            ct);
    }
}
