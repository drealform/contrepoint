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

/// <summary>Starting, waiting for a session switch, cancelling, and running plan tasks.</summary>
public sealed partial class PromptPipelineCoordinator
{
    /// <returns>
    /// Whether the run started: false when it was refused or stopped while waiting for a session switch, or another run
    /// was already going, so the caller can give the prompt its attachments and draft back.
    /// </returns>
    public async Task<bool> ExecuteAsync(
        string promptText,
        IReadOnlyList<PromptAttachment>? attachments = null,
        AttachmentPhases attachmentPhases = AttachmentPhases.Default)
    {
        if (RefusedWithoutEditor(_agentConfig.SelectedPromptType)) return false;
        if (!await WaitForSessionSwitchAsync() || IsGenerating) return false;
        await RunContextAsync(BeginExecution(promptText, attachments, attachmentPhases));
        return true;
    }

    /// <summary>
    /// After a lost editor connection, or after the editor left (closed its folder or window), Task, Bug and Plan runs
    /// need an editor to stage and apply into, so they are refused (with an error status) until one is linked again;
    /// Ask still runs.
    /// </summary>
    private bool RefusedWithoutEditor(PromptType type)
    {
        if (type == PromptType.Ask || NoEditorReason() is not { } reason) return false;
        StatusUpdated?.Invoke($"Error: {reason}");
        _diagnostics.AppendLog($"[{DateTime.Now:HH:mm:ss}] [Peripheral] {type} run refused: {reason}");
        return true;
    }

    /// <summary>Why runs that need an editor are refused now; null while they may start.</summary>
    private string? NoEditorReason() =>
        _peripheralSync.IsConnectionLost ? HostAttachPolicy.NotConnectedReason
        : _peripheralSync.HasEditorLeft ? HostAttachPolicy.EditorLeftReason
        : null;

    /// <summary>
    /// A run started while the session is being switched (e.g. following the editor to another workspace) waits for the
    /// switch, so it is recorded in the session the switch lands on. It never starts during a switch: false when the
    /// switch outlasts <see cref="SessionSwitchLimit"/> (refused with an error status), when Stop cancels the wait, or
    /// when another run is already waiting.
    /// </summary>
    private async Task<bool> WaitForSessionSwitchAsync()
    {
        if (_switchState is not { IsSwitching: true } state) return true;

        var cts = new CancellationTokenSource();
        if (Interlocked.CompareExchange(ref _switchWaitCts, cts, null) != null)
        {
            cts.Dispose();
            StatusUpdated?.Invoke("A run is already waiting for the session switch.");
            return false;
        }

        OnPropertyChanged(nameof(IsWaitingForSessionSwitch));
        StatusUpdated?.Invoke("Waiting for the session switch to finish...");
        _diagnostics.AppendLog($"[{DateTime.Now:HH:mm:ss}] [Session] Switching session; the run starts when the switch ends.");
        try
        {
            await state.WhenIdleAsync().WaitAsync(SessionSwitchLimit, cts.Token);
            return true;
        }
        catch (TimeoutException)
        {
            const string message = "The session switch did not finish, so the run was not started. Send it again once the session is ready.";
            StatusUpdated?.Invoke($"Error: {message}");
            _diagnostics.AppendLog($"[{DateTime.Now:HH:mm:ss}] [Session] {message}");
            Serilog.Log.Warning("[Pipeline] The session switch did not end within {Seconds} s; the run was refused.", SessionSwitchLimit.TotalSeconds);
            return false;
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            _diagnostics.AppendLog($"[{DateTime.Now:HH:mm:ss}] [Session] The run waiting for the session switch was stopped.");
            return false;
        }
        finally
        {
            Interlocked.CompareExchange(ref _switchWaitCts, null, cts);
            cts.Dispose();
            OnPropertyChanged(nameof(IsWaitingForSessionSwitch));
        }
    }

    /// <summary>Stops a run that is waiting for a session switch; false when none is.</summary>
    private bool CancelSessionSwitchWait()
    {
        if (Volatile.Read(ref _switchWaitCts) is not { } cts) return false;
        try { cts.Cancel(); }
        catch (ObjectDisposedException) { return false; } // the wait has just ended
        return true;
    }

    async Task<bool> ICorrectionPipeline.ExecuteAsync(string promptText, PromptType promptType)
    {
        if (RefusedWithoutEditor(promptType)) return false;
        if (!await WaitForSessionSwitchAsync() || IsGenerating) return false;
        // Never a Craft run; explicit false so it does not take the prompt bar's one-shot Craft stub tick.
        await RunContextAsync(BeginExecution(promptText, null, AttachmentPhases.Default, promptType: promptType, explicitUseCraftStub: false));
        return true;
    }

    /// <summary>
    /// Runs <paramref name="prompt"/> as a <paramref name="promptType"/> run (Task or Bug) whatever the prompt toggle shows
    /// (e.g. a change set revised with a note).
    /// </summary>
    public async Task RunTaskAsync(string prompt, PromptType promptType, bool useCraftStub = false)
    {
        if (!PromptTypes.IsTaskLike(promptType))
        {
            throw new ArgumentOutOfRangeException(nameof(promptType), promptType, "Only Task and Bug runs produce a change set.");
        }

        if (RefusedWithoutEditor(promptType)) return;
        if (!await WaitForSessionSwitchAsync() || IsGenerating) return;
        await RunContextAsync(BeginExecution(prompt, null, AttachmentPhases.Default, promptType: promptType, explicitUseCraftStub: useCraftStub));
    }

    /// <summary>Runs a begun execution to its end; a failure is recorded on the run, never thrown to the caller.</summary>
    private async Task RunContextAsync(ExecutionRunContext context)
    {
        try
        {
            await RunPipelineAsync(context);
        }
        catch (Exception ex)
        {
            context.RecordFailure(ex);
        }
        finally
        {
            EndExecution(context);
        }
    }

    public void Cancel()
    {
        // A run still waiting for a session switch has nothing staged yet: stopping it leaves the session as it is.
        if (CancelSessionSwitchWait() && Volatile.Read(ref _activeRun) == null)
        {
            StatusUpdated?.Invoke("Ready");
            return;
        }

        _generationCts?.Cancel();

        // The running run's own session; with nothing running, the selected one.
        if (Volatile.Read(ref _activeRun) is { } run) run.Staging.Clear();
        else _staging.Clear();
        StatusUpdated?.Invoke("Ready");
    }

    public int StagedItemCount(Guid runId) => _staging.ForRun(runId)?.StagedItemCount ?? 0;

    /// <summary>
    /// Runs one task of a plan like a typed prompt (progress, staging, history), on the plan's profile and reasoning
    /// level, and returns how it ended. Null when another task is already running.
    /// </summary>
    public async Task<TaskOutcome?> RunPlanTaskAsync(PlanTaskRun run, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(run);
        ct.ThrowIfCancellationRequested();
        // The plan records the task as failed with this reason; it can be retried once an editor is linked.
        if (RefusedWithoutEditor(PromptType.Task)) throw new InvalidOperationException(NoEditorReason() ?? HostAttachPolicy.NotConnectedReason);
        if (IsGenerating) return null;
        // Decision 36: armed after the plan decided to start it. Not run (the plan asks why and holds) rather than
        // clearing the selected session from under the armed change.
        if (await HeldReasonAsync(run.InOwnSession) != null) return null;
        // The hold check yields to the UI thread: a prompt the user started meanwhile is running now.
        if (IsGenerating) return null;

        var context = BeginExecution(run.Prompt, null, AttachmentPhases.Default, run, ct: ct);
        await RunContextAsync(context);

        // EndExecution may still change the status (e.g. a run that stopped without finishing), so report its view.
        var outcome = context.Outcome ?? new TaskOutcome(
            context.TaskId, context.Status, context.ErrorMessage, context.Stopwatch.Elapsed, context.RunUsage, null,
            Array.Empty<string>(), Array.Empty<string>());
        return outcome with { Status = context.Status, ErrorMessage = context.ErrorMessage };
    }

    // 1 while a plan task was held by an armed change and the release is not announced yet.
    private int _planTaskHeld;

    private event Action? PlanTaskHoldReleased;

    event Action? IPlanTaskExecutor.HoldReleased
    {
        add => PlanTaskHoldReleased += value;
        remove => PlanTaskHoldReleased -= value;
    }

    /// <summary>
    /// A plan task that would take the selected session over waits while a change is armed there (decision 36); one
    /// in its own session never does. The staging state is read on the UI thread, which changes it.
    /// </summary>
    public async Task<string?> HeldReasonAsync(bool inOwnSession)
    {
        if (inOwnSession) return null;
        // INVARIANT: marked before the read, so a disarm right after the read still announces the release.
        Volatile.Write(ref _planTaskHeld, 1);
        if (await _dispatcher.InvokeAsync(() => _staging.HasArmedMutations)) return PlanCoordinator.ArmedChangeHoldReason;
        Volatile.Write(ref _planTaskHeld, 0);
        return null;
    }

    /// <summary>
    /// Re-plans with the user's notes: a Plan run whose tail carries the current plan, the pinned tasks and the notes.
    /// False when another task is already running. The answer arrives through <see cref="PlanDrafted"/> with the run.
    /// </summary>
    public async Task<bool> RunRevisionAsync(PlanRevisionRun run)
    {
        ArgumentNullException.ThrowIfNull(run);
        if (RefusedWithoutEditor(PromptType.Plan)) return false;
        if (IsGenerating) return false;

        await RunContextAsync(BeginExecution(run.Goal, null, AttachmentPhases.Default, revision: run));
        return true;
    }
}
