#nullable enable
using WonderBuild.Presentation.Segments;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.History;
using WonderBuild.Core.Ipc;
using WonderBuild.Core.Ipc.Contracts;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Llm.Schemas;
using WonderBuild.Core.Orchestration.Pipelines;
using WonderBuild.Core.Orchestration.Schemas;
using WonderBuild.Presentation.Common.Abstractions;
using WonderBuild.Presentation.Staging.Common;
using WonderBuild.Presentation.Staging.Coordination;
using WonderBuild.Presentation.Staging.Services;

namespace WonderBuild.Presentation.Staging.ViewModels.Components;

/// <summary>Synthesis, alternative branches, Ask answers and engine and editor events of the staging area coordinator.</summary>
public sealed partial class StagingAreaCoordinatorViewModel
{
    // ================= SYNTHESIS AND BRANCHES =================

    public void UpdateMutationResult(MutationCodeResult result) => UpdateMutationResult(Session, result);
    public void MarkMutationError(string targetId, string errorMessage) => Services.Results.MarkError(ScopedMutationId.Direct(targetId), errorMessage);
    public void MarkMutationError(ScopedMutationId scopedId, string errorMessage) => Services.Results.MarkError(scopedId, errorMessage);
    public void UpdateMutationState(string mutationId, MutationState state) => Services.Results.SetState(ScopedMutationId.Direct(mutationId), state);
    public void UpdateMutationState(ScopedMutationId scopedId, MutationState state) => Services.Results.SetState(scopedId, state);

    public Task RetryMutationAsync(ScopedMutationId targetId) => ActionsFor(Session).RetryMutationAsync(targetId);

    /// <summary>
    /// Warns before a change in conflict is regenerated: the new code is made from the file as it is now, but the
    /// task's plan, and this change's description, were made from the old code. Without a dialog (tests, headless) the
    /// user's click stands.
    /// </summary>
    private async Task<bool> ConfirmRegenerateFromCurrentCodeAsync(MutationVertex change)
    {
        if (_confirmation == null) return true;

        string target = string.IsNullOrWhiteSpace(change.TargetSymbol) ? "This change's target" : $"'{change.TargetSymbol}'";
        return await _confirmation.ConfirmAsync(
            "Regenerate from the current code?",
            $"{target} was edited after this change was generated. Regenerating asks for this one change again, made from " +
            "the code as it is now.\n\nThe task's design was made from the old code, so the new change may no longer do " +
            "what the design meant, or may undo your edits' purpose. Check it before applying. To design the task again from " +
            "the current code, use Revise on the task instead.");
    }

    public Task LoadUnloadedActiveMutationsAsync() => ActionsFor(Session).LoadUnloadedActiveMutationsAsync();

    public Task RetryFailedMutationsAsync() => ActionsFor(Session).RetryFailedMutationsAsync();

    public void SwitchAlternativeBranch(AlternativeVertex altVertex) => Services.Branches.Switch(altVertex);

    public Task LoadAlternativeBranchAsync(AlternativeVertex altVertex, PlanAlternative option) =>
        ActionsFor(Session).LoadAlternativeBranchAsync(altVertex, option);

    /// <summary>
    /// Adds a model's raw output and/or the tool's changes to it. Adjustments without a scope get <paramref name="scopeId"/>
    /// (a branch synthesized on its own); without either they belong to the active plan.
    /// </summary>
    public void RecordModelOutput(ModelOutputEvent modelEvent, string? scopeId = null) => RecordModelOutput(Session, modelEvent, scopeId);

    /// <summary>Opens what the model returned for a node, the tool's changes to it, and the plan it came from.</summary>
    public void ShowRawOutput(ScopedMutationId targetId) => ShowRawOutput(Session, targetId);

    private void ShowRawOutput(TaskStagingSession session, ScopedMutationId targetId)
    {
        if (_textViewer == null) return;

        var vertex = session.Queue.Find(targetId);
        _textViewer.Show($"Raw model output: {vertex?.TargetSymbol ?? targetId.MutationId}",
            RawOutputReport.Build(session.ModelOutput.Current, targetId, vertex?.IsBranchActive ?? targetId.IsDirect));
    }

    // ================= ASK ANSWERS =================

    public void StreamAskResponse(string userPrompt, string partialResponse, string modelName = "", IReadOnlyList<string>? attachedFiles = null) =>
        ForSession(Session).StreamAskResponse(userPrompt, partialResponse, modelName, attachedFiles);

    public void MountAskResponse(string userPrompt, IReadOnlyList<IResponseSegment> segments, string modelName = "",
        string latencyDisplay = "", string tokensDisplay = "", bool isError = false, IReadOnlyList<string>? attachedFiles = null,
        bool isTaskOutcome = false) =>
        ForSession(Session).MountAskResponse(userPrompt, segments, modelName, latencyDisplay, tokensDisplay, isError, attachedFiles, isTaskOutcome);

    // ================= ENGINE AND EDITOR EVENTS =================

    public void HandleMutationStatusEvent(MutationStatusEventPayload statusEvent) => Session.Engine.HandleStatusEvent(statusEvent);
    public void HandleMutationDisarmedEvent(MutationDisarmedEventPayload disarmEvent) => Session.Engine.HandleDisarmEvent(disarmEvent);
    public void SyncWorkflowEngineFromQueue() => Session.SyncEngine();
    public void RefreshCompletionState() => Session.RefreshCompletion();
    public void RefreshPrerequisiteLocks() => StagingGraphEvaluator.RefreshPrerequisiteLocks(OrderedMutationQueue);
    public void RequestHydrationFiles(IReadOnlyList<string> files) => HydrationFilesRequested?.Invoke(files);
    public void ShowHydrationFiles(IReadOnlyList<string> files) => RequestHydrationFiles(files);

    public void Unbind()
    {
        _sessions.Created -= Watch;
        _sessions.Removed -= OnSessionRemoved;
        _sessions.SelectedChanged -= OnSelectionLeft;
        foreach (var session in _sessions.All) Unwatch(session);
        _selected.Dispose();
        _settings.SettingsChanged -= OnSettingsChanged;
        _directApplyLimit.Dispose();
    }

    private void OnWorkflowItemStateChanged(TaskStagingSession session, MutationItemState item) =>
        _dispatcher.Invoke(() =>
        {
            if (session.Queue.Find(item.Id) is not { } vertex) return;

            bool newlyApplied = item.State == MutationLifecycleState.Applied && vertex.State != MutationState.Applied;
            vertex.State = item.State.ToPresentationState(vertex.IsLoaded, vertex.State);

            // Applied by hand (Mark Done) rather than through the editor: the engine's manual override on an applied item.
            vertex.IsMarkedDone = item.State == MutationLifecycleState.Applied && item.IsManuallyOverridden;
            if (newlyApplied)
            {
                _directApplyLimit.RecordApplied(session);
                _directApplyLimit.Decorate(session);
            }

            vertex.IsBlockedByDiscardedPrerequisite = item.IsBlockedByDiscardedPrerequisite;
            if (item.ReplacedText != null) vertex.ReplacedText = item.ReplacedText;
            vertex.DiscardedPrerequisiteWarning = item.StateReason;
            vertex.ErrorMessage = item.State == MutationLifecycleState.Conflict ? item.StateReason : null;

            if (item.State is MutationLifecycleState.Armed or MutationLifecycleState.Applied) session.NoteHandled(item.Id);
            session.RefreshCompletion();
            if (IsSelected(session))
            {
                OnMutationQueueStateChanged?.Invoke();
                ItemStateChanged?.Invoke(item);
            }
            RaiseSessionStateChanged(session);
        });

    private void OnWorkflowArmedItemChanged(MutationItemState? armedItem) =>
        _dispatcher.Invoke(() =>
        {
            var armedVertex = armedItem == null ? null : Session.Queue.Find(armedItem.Id);
            if (armedItem == null || armedVertex != null)
            {
                foreach (var vertex in OrderedMutationQueue.Where(m => m.State == MutationState.Active && !ReferenceEquals(m, armedVertex)))
                {
                    vertex.State = MutationState.Pending;
                }
                if (armedVertex != null) armedVertex.State = MutationState.Active;
            }

            Session.RefreshCompletion();
            OnMutationQueueStateChanged?.Invoke();
            RaiseSessionStateChanged(Session);
            ArmedItemChanged?.Invoke(armedItem);
        });

    // Every live session: the plan graph shows other tasks' nodes too, and a setting such as the Direct Apply limit
    // must change their [Hold] at once, not when each is next selected.
    private void OnSettingsChanged(UserSettings settings) => _dispatcher.Invoke(() =>
    {
        foreach (var session in _sessions.All.ToList()) Redecorate(session);
    });
}
