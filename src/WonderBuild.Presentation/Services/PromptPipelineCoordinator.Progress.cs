using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WonderBuild.Core.Attributes;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.History;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Llm.PromptCache;
using WonderBuild.Core.Models;
using WonderBuild.Core.Orchestration;
using WonderBuild.Core.Orchestration.Pipelines;
using WonderBuild.Core.Orchestration.Tasks;
using WonderBuild.Core.Telemetry;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.Common;
using WonderBuild.Presentation.Common.Abstractions;
using WonderBuild.Presentation.Segments;
using WonderBuild.Presentation.ViewModels.Components;

namespace WonderBuild.Presentation.Services;

/// <summary>Applying progress, usage metrics, and ending an execution.</summary>
public sealed partial class PromptPipelineCoordinator
{
    /// <summary>The line that closes an Ask answer the model did not finish, as a stopped answer has its own.</summary>
    internal const string AnswerCutOffNotice = "[The answer was cut off at the model's output limit.]";

    internal void ApplyProgress(PromptExecutionProgress progress, ExecutionRunContext context)
    {
        if (context.Cts.IsCancellationRequested) return;
        if (progress.HydrationFiles != null)
        {
            SetHydration(context, progress.HydrationFiles, reported: true);

            // Reports are cumulative: files Phase 2 adds after the plan arrived belong to its change set too.
            if (progress.HydrationFiles.Count > 0 && context.Staging.CurrentChangeSet != null)
            {
                context.Staging.UpdateHydratedFiles(progress.HydrationFiles);
            }
        }

        if (progress.KeptChat != null)
        {
            KeepChat(context, progress.KeptChat);
        }

        // Before the payload: staging the finished code raises the snapshot write that keeps them.
        if (progress.FileBaselines is { Count: > 0 } baselines)
        {
            if (context.Staging.CurrentChangeSet != null) context.Staging.UpdateFileBaselines(baselines);
            else Serilog.Log.Warning("[Pipeline] {Count} change baseline(s) arrived before the change set; they are not kept.", baselines.Count);
        }

        if (!string.IsNullOrEmpty(progress.LogMessage))
        {
            _diagnostics.AppendLog(progress.LogMessage);
        }

        // Only the call that wrote the answer counts: a composition announces the next call (an Ask's file search
        // before its answer), and a call's own closing progress says whether it was cut.
        if (progress.StructuredPayload is PromptCompositionRecord) context.AnswerCutAtOutputLimit = false;
        if (progress.CutAtOutputLimit) context.AnswerCutAtOutputLimit = true;

        if (!string.IsNullOrEmpty(progress.StatusMessage))
        {
            if (progress.StatusMessage.StartsWith(TaskRunner.CancelledStatusPrefix, StringComparison.Ordinal))
            {
                SetResponse(context, progress.StatusMessage);
            }
            StatusUpdated?.Invoke(PromptStatusTextSanitizer.SanitizeStatusMessage(progress.StatusMessage));
        }

        if (progress.StructuredPayload is PromptCompositionRecord compRecord)
        {
            // Phases dispatch sequentially and emit their composition right before dispatching, so it identifies whose usage follows.
            context.ActiveCompositionPhaseId = compRecord.PhaseId;
            if (PromptPhaseLabels.For(context.PromptType, compRecord.PhaseId, context.AskContext?.Mode) is { } phaseLabel)
            {
                SetPhase(context, phaseLabel);
            }
            context.Display.UpsertComposition(compRecord);
            if (IsShown(context)) _diagnostics.UpdateComposition(compRecord);
            PushCallSummary(context, compRecord.PhaseId);
        }
        else if (progress.StructuredPayload is PlanDraftOutcome draft)
        {
            SetResponse(context, PlanDraftSummary.ToMarkdown(draft));
            if (draft.Succeeded) _cueSounds.PlayIfEnabled(_settings.Current, CueSound.DesignArrived);
            if (IsShown(context)) _diagnostics.UpdateRawPlan(context.Display.AgentResponse);
            PlanDrafted?.Invoke(new PlanDraftReceived(
                context.TaskId,
                context.PlanId ?? throw new InvalidOperationException("A planning answer arrived for a run without a plan id."),
                context.PromptText,
                context.Profile?.ProfileName,
                context.Reasoning,
                draft,
                context.LargeOutlineConfirmed,
                context.PlanRevision,
                context.PlanTaskPromptStyle));
        }
        else if (progress.StructuredPayload != null)
        {
            var plan = context.Staging.AcceptPayload(progress.StructuredPayload, context.Display.HydrationFiles, context.Display.KeptChats, context.IsOutsideScope);

            if (plan != null)
            {
                if (!context.HasLoadedChangeSet) _cueSounds.PlayIfEnabled(_settings.Current, CueSound.DesignArrived);
                context.HasLoadedChangeSet = true;
                ChangeSetMaterialized?.Invoke(plan, progress.ContentSnapshot ?? string.Empty);
            }
        }

        if (progress.Usage != null)
        {
            UpdateUsageMetrics(progress, context);
        }

        if (!string.IsNullOrEmpty(progress.ContentSnapshot))
        {
            if (PromptTypes.IsTaskLike(context.PromptType))
            {
                // Only materialized plans set HasLoadedChangeSet (AcceptPayload branch above); partial/draft snapshots must not
                var formatted = PlanFormattingHelper.FormatTaskPlanResponse(progress.ContentSnapshot);
                SetResponse(context, progress.IsFallback
                    ? $"[Fallback: {progress.ActiveProfile}]\n\n{formatted}"
                    : formatted);
            }
            else if (context.PromptType == PromptType.Plan)
            {
                // The planning answer is JSON for the plan view, not a Markdown answer for the manuscript.
                SetResponse(context, progress.ContentSnapshot);
            }
            else
            {
                SetResponse(context, progress.IsFallback
                    ? $"[Fallback: {progress.ActiveProfile}]\n\n{progress.ContentSnapshot}"
                    : progress.ContentSnapshot);

                var profile = context.Profile;
                string modelName = profile?.ModelName ?? "Assistant";
                context.Staging.StreamAskResponse(context.PromptText, context.Display.AgentResponse, modelName);
            }
            if (IsShown(context)) _diagnostics.UpdateRawPlan(context.Display.AgentResponse);
        }

        _diagnostics.AppendStreamingChunk(progress.Chunk, progress.IsReasoningChunk);
    }

    private void UpdateUsageMetrics(PromptExecutionProgress progress, ExecutionRunContext context)
    {
        var usage = progress.Usage!;
        var display = context.Display;
        display.Usage = usage;
        display.ContextLimit = context.Profile?.ContextWindow ?? 16384; // the run's own profile, not the one selected now
        display.ProfileName = context.Profile?.ProfileName;
        bool shown = IsShown(context);
        if (shown) _tokenBudget.UpdateDisplays(usage, display.ContextLimit, display.ProfileName);
        else _tokenBudget.TrackRunUsage(usage);

        // A call's final usage can be passed on more than once (by the transport, then by its phase): counted once by call id.
        if (usage.IsFinal && context.ActiveCompositionPhaseId is { } phaseId && context.CountCall(usage.CallId))
        {
            display.UpdateComposition(phaseId, record => PromptCompositionViewModel.WithCallUsage(record, usage, display.ContextLimit));
            if (shown) _diagnostics.UpdateCallUsage(phaseId, usage, display.ContextLimit);
        }
    }

    /// <summary>Under the error of a run that failed after its change set loaded: what is left and how to finish it.</summary>
    internal const string ChangeSetKeptNotice =
        "The change set and the code generated so far are kept. Changes without code can be generated from the change set's root.";

    internal void EndExecution(ExecutionRunContext context)
    {
        context.Stopwatch.Stop();
        var staging = context.Staging;
        long elapsedMs = context.Stopwatch.ElapsedMilliseconds;

        if (context.Cts.IsCancellationRequested && context.Status != TaskRunStatus.Cancelled)
        {
            context.RecordCancellation();
        }
        else if (context.Status == TaskRunStatus.Running)
        {
            context.RecordFailure(new InvalidOperationException("Prompt execution stopped unexpectedly before completing."));
        }

        if (context.Status == TaskRunStatus.Cancelled)
        {
            staging.Clear();
            // A run cancelled before it started already says why (the large-outline question declined): no second line.
            if (!(context.Display.AgentResponse ?? string.Empty).StartsWith(PromptExecutionEngine.CancelledBeforeStartPrefix, StringComparison.Ordinal))
            {
                SetResponse(context, context.Display.AgentResponse + "\n\n[Generation stopped by user]");
            }
            StatusUpdated?.Invoke("Ready");
            _diagnostics.AppendLog($"[{DateTime.Now:HH:mm:ss}] [STOPPED] Generation cancelled by user after {elapsedMs} ms.");
        }
        else if (context.Status == TaskRunStatus.Failed)
        {
            // INVARIANT: a failure after the change set loaded keeps it: the design and the code generated so far are the
            // user's to use, and "Load All Unloaded" / "Retry Failed" on its root generate the rest. Before that there is
            // only a loading or draft graph, which goes.
            bool keepChangeSet = PromptTypes.IsTaskLike(context.PromptType) && context.HasLoadedChangeSet && staging.CurrentChangeSet != null;
            if (!keepChangeSet) staging.Clear();
            if (!PromptTypes.IsTaskLike(context.PromptType))
            {
                SetResponse(context, PromptStatusTextSanitizer.FormatAskErrorMessage(context.ErrorMessage));
            }
            else
            {
                SetResponse(context, keepChangeSet
                    ? $"Execution Error: {context.ErrorMessage}\n\n{ChangeSetKeptNotice}"
                    : $"Execution Error: {context.ErrorMessage}");
            }
            StatusUpdated?.Invoke($"Error: {context.ErrorMessage}");
            _diagnostics.AppendLog($"[{DateTime.Now:HH:mm:ss}] [ERROR] Execution failed after {elapsedMs} ms: {context.ErrorMessage}");
        }
        else if (!PromptTypes.IsTaskLike(context.PromptType) && (context.Display.AgentResponse == "Thinking..." || string.IsNullOrWhiteSpace(context.Display.AgentResponse)))
        {
            context.RecordFailure(new TimeoutException("Agent didn't respond / timeout"));
            staging.Clear();
            SetResponse(context, PromptStatusTextSanitizer.FormatAskErrorMessage(context.ErrorMessage));
            StatusUpdated?.Invoke($"Error: {context.ErrorMessage}");
            _diagnostics.AppendLog($"[{DateTime.Now:HH:mm:ss}] [ERROR] Execution timed out without response after {elapsedMs} ms.");
        }

        // A free-text answer the model did not finish says so under the answer; it is kept with the answer in history.
        // A cut Task or Plan answer is rejected as truncated by its own phase instead.
        if (context.Status == TaskRunStatus.Completed && context.AnswerCutAtOutputLimit
            && !PromptTypes.IsTaskLike(context.PromptType) && context.PromptType != PromptType.Plan)
        {
            SetResponse(context, $"{context.Display.AgentResponse}\n\n{AnswerCutOffNotice}");
            _diagnostics.AppendLog($"[{DateTime.Now:HH:mm:ss}] [OUTPUT LIMIT] The answer was cut off at the model's output limit after {elapsedMs} ms.");
        }

        if (context.ConsumedStandaloneCraftStub && context.Status == TaskRunStatus.Completed)
        {
            _agentConfig.IsCraftStubEnabled = false;
        }

        staging.FinalizeExecution();

        if (staging.CurrentChangeSet != null && context.Status == TaskRunStatus.Completed)
        {
            var finalizedSnapshot = staging.CaptureGraphSnapshot(context.Display.AgentResponse);
            if (finalizedSnapshot != null)
            {
                GraphSnapshotUpdated?.Invoke(finalizedSnapshot);
            }

            if (context.HasLoadedChangeSet)
            {
                _cueSounds.PlayIfEnabled(_settings.Current, CueSound.CodingDone);
                _taskbarAttention.FlashOnTaskSynthesizedIfEnabled(_settings.Current);
                _desktopNotifications.NotifyTaskSynthesizedIfEnabled(
                    _settings.Current,
                    context.PromptText,
                    finalizedSnapshot?.Mutations?.Count ?? 0);
            }
        }
        // Non-task-like prompts and Task/Bug executions without a materialized plan mount an Ask card so the outcome stays visible on the staging graph
        else if (!PromptTypes.IsTaskLike(context.PromptType) || !context.HasLoadedChangeSet)
        {
            var profile = context.Profile;
            string modelName = profile?.ModelName ?? "Assistant";
            string latency = $"{elapsedMs:N0} ms";
            string tokens = context.RunUsage != null ? $"{context.RunUsage.TotalTokens:N0} tokens" : string.Empty;
            bool isError = context.Status == TaskRunStatus.Failed;

            var segments = ResponseTextSegmenter.Segment(
                context.Display.AgentResponse,
                _clipboard,
                _codeHighlighter,
                isError: isError);

            // A Task or Bug with no plan shows its outcome here, titled as the task's outcome, not as a consultation.
            staging.MountAskResponse(context.PromptText, segments, modelName, latency, tokens, isError: isError,
                isTaskOutcome: PromptTypes.IsTaskLike(context.PromptType));

            // A Plan answer already played its cue when the draft arrived; an Ask (or a Task answered in prose) plays it now.
            if (context.Status == TaskRunStatus.Completed && context.PromptType != PromptType.Plan)
            {
                _cueSounds.PlayIfEnabled(_settings.Current, CueSound.DesignArrived);
            }

            var askSnapshot = new TaskGraphSnapshot
            {
                RawAgentResponse = context.Display.AgentResponse ?? string.Empty
            };
            GraphSnapshotUpdated?.Invoke(askSnapshot);
        }

        _dispatcher.Invoke(_tokenBudget.CommitRunUsage);
        IsGenerating = false;
        context.Display.PhaseLabel = string.Empty;

        _generationCts?.Dispose();
        _generationCts = null;
        Volatile.Write(ref _activeRun, null);
        OnPropertyChanged(nameof(ActivePhaseLabel));

        TaskFinished?.Invoke(new TaskCompletionInfo(
            TaskId: context.TaskId,
            Status: context.Status,
            CompletedAtUtc: DateTime.UtcNow,
            Duration: context.Stopwatch.Elapsed,
            Usage: context.RunUsage,
            FinalAgentResponse: context.Display.AgentResponse ?? string.Empty,
            ErrorMessage: context.ErrorMessage,
            ChallengeLevel: staging.CurrentChangeSet?.ChallengeLevel,
            HasLoadedChangeSet: context.HasLoadedChangeSet,
            LlmCalls: context.LlmCalls.ToArray()));

        CurrentTaskId = null;
    }

    private void LogExecutionStart(ExecutionRunContext context)
    {
        var profile = context.Profile;
        var provider = profile?.ProviderId ?? "Unknown";
        var model = profile?.ModelName ?? "Unknown";
        var endpoint = profile != null ? LlmServiceFactory.ResolveEndpoint(profile) : "Default";

        _diagnostics.AppendLog($"[{DateTime.Now:HH:mm:ss}] === PROMPT EXECUTION STARTED ===");
        _diagnostics.AppendLog($"[{DateTime.Now:HH:mm:ss}] Active Profile: {_agentConfig.SelectedProfileName} | Provider: {provider} | Model: {model}");
        _diagnostics.AppendLog($"[{DateTime.Now:HH:mm:ss}] Endpoint: {endpoint} | Context Limit: {profile?.ContextWindow ?? 16384:N0} tokens");
        _diagnostics.AppendLog($"[{DateTime.Now:HH:mm:ss}] Scope: {TaskScopeFormatter.Describe(context.ActiveScopeNames, context.ActiveScopePatterns)}");
        _diagnostics.AppendLog($"[{DateTime.Now:HH:mm:ss}] Prompt: {context.PromptText}");
        if (context.ListsProblems) _diagnostics.AppendLog($"[{DateTime.Now:HH:mm:ss}] Lists errors-pill problems: discovery starts from the files they name.");
        if (context.Attachments is { Count: > 0 })
        {
            _diagnostics.AppendLog($"[{DateTime.Now:HH:mm:ss}] Attachments ({context.Attachments.Count}): {string.Join(", ", context.Attachments.Select(a => a.FileName))} (Phases: {context.AttachmentPhases})");
        }
    }
}
