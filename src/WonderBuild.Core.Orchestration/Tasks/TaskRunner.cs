using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WonderBuild.Architecture;
using WonderBuild.Architecture.Runs;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Models;
using WonderBuild.Core.Orchestration.Pipelines.Phases;
using WonderBuild.Core.Orchestration.Schemas;

namespace WonderBuild.Core.Orchestration.Tasks;

/// <summary>
/// Asks whether to go on when the workspace outline is larger than the threshold (tokens, threshold, cancellation).
/// A plan answers it once for all its tasks; the UI asks the user.
/// </summary>
public delegate Task<bool> LargeOutlinePolicy(int outlineTokens, int thresholdTokens, CancellationToken ct);

/// <summary>Everything one task run needs. Built by the prompt UI for a standalone task, or by a plan for each of its tasks.</summary>
public sealed record TaskRequest(
    Guid TaskId,
    string Prompt,
    RunSettings Settings,
    IReadOnlyList<PromptAttachment>? Attachments = null,
    AttachmentPhases AttachmentPhases = AttachmentPhases.Default,
    string? ReasoningLevel = null,
    PromptType PromptType = PromptType.Task,
    IReadOnlyList<string>? ScopePatterns = null,
    bool IsQuickMode = false,

    // Null goes ahead without asking.
    LargeOutlinePolicy? ConfirmLargeOutline = null,

    // The plan this task belongs to; null for a standalone task.
    Guid? PlanId = null,

    // A Plan run that revises a plan (see PromptExecutionOptions.PlanRevision).
    PlanRevisionRequest? PlanRevision = null,

    // See PromptExecutionOptions.PredecessorSymbols.
    IReadOnlyList<string>? PredecessorSymbols = null,

    // See PromptExecutionOptions.AskContext.
    AskContextRequest? AskContext = null,

    // See PromptExecutionOptions.ListsProblems.
    bool ListsProblems = false,

    // See PromptExecutionOptions.ArchSelection.
    ArchScopeSelection? ArchSelection = null,

    // See PromptExecutionOptions.UseCraftStub.
    bool UseCraftStub = false,

    // See PromptExecutionOptions.ResolveUsageGap. Null goes on without the usages.
    UsageGapPolicy? ResolveUsageGap = null,

    // See PromptExecutionOptions.ConfirmLargeContext. Null goes on without asking.
    LargeContextPolicy? ConfirmLargeContext = null,

    // See PromptExecutionOptions.ConfirmTaskSize. Null goes on without asking.
    TaskSizePolicy? ConfirmTaskSize = null,

    // See PromptExecutionOptions.PlanTaskPromptStyle (Plan runs only).
    PlanTaskPromptStyle PlanTaskPromptStyle = PlanTaskPromptStyle.Direction);

/// <summary>
/// How a task run ended. <see cref="FinalChangeSet"/> is the generated plan; staging it is the caller's job.
/// <see cref="HydratedFiles"/> are the files the run loaded as context, <see cref="TouchedFiles"/> the files its plan
/// changes (what a plan records as the task's actual files). <see cref="Usage"/> is what all the run's model calls
/// used (every phase, batch, retry and fallback).
/// </summary>
public sealed record TaskOutcome(
    Guid TaskId,
    TaskRunStatus Status,
    string? ErrorMessage,
    TimeSpan Duration,
    TokenUsageInfo? Usage,
    SovereignFlowResponse? FinalChangeSet,
    IReadOnlyList<string> HydratedFiles,
    IReadOnlyList<string> TouchedFiles)
{
    /// <summary>
    /// The proxy chats the gateway kept for the run (docs/ask-context-modes.md): the last one per change key, so one
    /// Phase 1 (or Ask) chat with a null <see cref="KeptChatHandle.ChangeKey"/> and one Phase 2 chat per change.
    /// </summary>
    public IReadOnlyList<KeptChatHandle> KeptChats { get; init; } = Array.Empty<KeptChatHandle>();
}

/// <summary>
/// Runs one task through the pipeline and reports how it ended. It holds no state between runs, so a plan can run
/// tasks back to back (and later side by side). It touches no UI and stages nothing: callers watch progress through
/// <c>onProgress</c> and stage <see cref="TaskOutcome.FinalChangeSet"/> themselves.
/// </summary>
public sealed class TaskRunner
{
    /// <summary>Prefix of the status the engine sends when the user declines the large-outline confirmation.</summary>
    public const string CancelledStatusPrefix = "Execution cancelled";

    private readonly PromptExecutionEngine _engine;

    public TaskRunner(PromptExecutionEngine engine)
    {
        _engine = engine ?? throw new ArgumentNullException(nameof(engine));
    }

    /// <param name="onProgress">
    /// Sees every progress item, in order, before the next one is read; may be null. It is called on a thread-pool
    /// thread, as is the request's <see cref="TaskRequest.ConfirmLargeOutline"/> policy.
    /// </param>
    public Task<TaskOutcome> RunAsync(
        TaskRequest request,
        Func<PromptExecutionProgress, Task>? onProgress = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        // INVARIANT: the pipeline never runs on the caller's context (a UI thread): it parses and logs large editor
        // replies and model streams, and every await inside it would otherwise resume there.
        return Task.Run(() => RunOnPoolAsync(request, onProgress, ct));
    }

    private async Task<TaskOutcome> RunOnPoolAsync(
        TaskRequest request,
        Func<PromptExecutionProgress, Task>? onProgress,
        CancellationToken ct)
    {
        var stopwatch = Stopwatch.StartNew();
        var run = new RunState();
        // Every model call of the run adds its tokens here; the progress stream carries one call's usage at a time.
        using var calls = LlmUsageScope.Begin();
        var policy = request.ConfirmLargeOutline;
        var options = new PromptExecutionOptions(
            UserPrompt: request.Prompt,
            Attachments: request.Attachments,
            AttachmentPhases: request.AttachmentPhases,
            ReasoningEffort: request.ReasoningLevel,
            PromptType: request.PromptType,
            ConfirmLargeAst: policy == null ? null : (tokens, threshold) => policy(tokens, threshold, ct),
            ActiveScopePatterns: request.ScopePatterns,
            IsQuickMode: request.IsQuickMode,
            Settings: request.Settings,
            PlanRevision: request.PlanRevision,
            PredecessorSymbols: request.PredecessorSymbols,
            AskContext: request.AskContext,
            ListsProblems: request.ListsProblems,
            ArchSelection: request.ArchSelection,
            UseCraftStub: request.UseCraftStub,
            ResolveUsageGap: request.ResolveUsageGap,
            ConfirmLargeContext: request.ConfirmLargeContext,
            ConfirmTaskSize: request.ConfirmTaskSize,
            RunId: request.TaskId,
            PlanTaskPromptStyle: request.PlanTaskPromptStyle);

        try
        {
            await foreach (var progress in _engine.ExecuteStreamAsync(options, ct).ConfigureAwait(false))
            {
                run.Observe(progress, ct);
                if (onProgress != null)
                {
                    await onProgress(progress).ConfigureAwait(false);
                }
            }

            if (run.Status == TaskRunStatus.Running)
            {
                run.Status = TaskRunStatus.Completed;
            }
        }
        catch (Exception ex)
        {
            run.RecordFailure(ex, ct);
        }

        stopwatch.Stop();
        var usage = calls.Total;
        if (usage == null && run.LastCallUsage != null)
        {
            Serilog.Log.Warning("[TaskRunner] No model call of task {TaskId} was recorded; its usage is the last progress item's (one call only).", request.TaskId);
            usage = run.LastCallUsage;
        }

        return new TaskOutcome(
            request.TaskId,
            run.Status,
            run.ErrorMessage,
            stopwatch.Elapsed,
            usage,
            run.FinalChangeSet,
            run.HydratedFiles,
            // A file whose only changes are done by hand is not one this run changed; it may even be no file.
            run.FinalChangeSet?.FilesToCurate.Where(f => f.Mutations.Any(m => !m.Action.IsManual())).Select(f => f.FilePath).Distinct(StringComparer.OrdinalIgnoreCase).ToList()
                ?? (IReadOnlyList<string>)Array.Empty<string>())
        {
            KeptChats = run.KeptChats
        };
    }

    /// <summary>What one run has seen so far; local to the run, so concurrent runs never share it.</summary>
    private sealed class RunState
    {
        public TaskRunStatus Status { get; set; } = TaskRunStatus.Running;
        public string? ErrorMessage { get; private set; }
        // The usage the last progress item carried: one call's, the fallback when no call went through the transport.
        public TokenUsageInfo? LastCallUsage { get; private set; }
        public SovereignFlowResponse? FinalChangeSet { get; private set; }
        public IReadOnlyList<string> HydratedFiles { get; private set; } = Array.Empty<string>();
        private readonly List<KeptChatHandle> _keptChats = new();
        public IReadOnlyList<KeptChatHandle> KeptChats => _keptChats.ToArray();

        public void Observe(PromptExecutionProgress progress, CancellationToken ct)
        {
            if (progress.Usage != null) LastCallUsage = progress.Usage;
            if (progress.HydrationFiles != null) HydratedFiles = progress.HydrationFiles;
            if (progress.KeptChat != null) Keep(progress.KeptChat);
            if (progress.StructuredPayload is SovereignFlowResponse plan) FinalChangeSet = plan;

            string? status = progress.StatusMessage;
            if (string.IsNullOrEmpty(status)) return;

            if (status.StartsWith(CancelledStatusPrefix, StringComparison.Ordinal))
            {
                Status = TaskRunStatus.Cancelled;
                ErrorMessage = status;
            }
            else if (status.StartsWith("Error:", StringComparison.OrdinalIgnoreCase))
            {
                RecordFailure(new InvalidOperationException(status), ct);
            }
        }

        // A later chat for the same change (a re-plan, a regeneration) replaces the earlier one in its place.
        private void Keep(KeptChatHandle chat)
        {
            int index = _keptChats.FindIndex(chat.HasSameChange);
            if (index >= 0) _keptChats[index] = chat;
            else _keptChats.Add(chat);
        }

        public void RecordFailure(Exception ex, CancellationToken ct)
        {
            // Any failure after the user asked to stop is a consequence of stopping, not a task error.
            if (ct.IsCancellationRequested)
            {
                Status = TaskRunStatus.Cancelled;
                ErrorMessage = null;
            }
            else if (Status == TaskRunStatus.Failed && !string.IsNullOrEmpty(ErrorMessage))
            {
                // The first failure is the cause: a phase reports its own error, then the stage after it throws a
                // generic "failed to produce a valid change set" that would hide it.
            }
            else
            {
                Status = TaskRunStatus.Failed;
                ErrorMessage = ex switch
                {
                    TimeoutException => ex.Message,
                    OperationCanceledException => "Operation timed out.",
                    _ => ex.Message
                };
            }
        }
    }
}
