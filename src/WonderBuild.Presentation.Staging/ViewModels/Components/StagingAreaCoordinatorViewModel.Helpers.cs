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

/// <summary>Watch, redecorate and format helpers and the per-session nested types of the staging area coordinator.</summary>
public sealed partial class StagingAreaCoordinatorViewModel
{
    // ================= HELPERS =================

    /// <summary>Puts a newly built or restored graph in its session with the engine, decorations and completion up to date.</summary>
    private void Show(TaskStagingSession session, StagingGraph? graph)
    {
        session.SyncEngine();
        session.Graph = graph;
        Redecorate(session);
        session.RefreshCompletion();
        NotifyQueueChanged(session);
    }

    private void NotifyQueueChanged(TaskStagingSession session)
    {
        if (IsSelected(session)) OnMutationQueueStateChanged?.Invoke();
        RaiseSessionStateChanged(session);
    }

    private void RaiseSessionStateChanged(TaskStagingSession session)
    {
        if (SessionStateChanged is not { } handler) return;
        IStagingRunTarget target;
        lock (_watchLock)
        {
            target = _watched.TryGetValue(session, out var watch) ? watch.Target : new SessionRunTarget(this, session);
        }
        handler(target);
    }

    private void Watch(TaskStagingSession session)
    {
        SessionWatch watch;
        lock (_watchLock)
        {
            if (_watched.ContainsKey(session)) return;
            watch = new SessionWatch(new SessionRunTarget(this, session), () => OnSessionChanged(session), item => OnWorkflowItemStateChanged(session, item),
                () => OnAnySessionGraphReplaced(session));
            _watched[session] = watch;
        }
        session.Changed += watch.Changed;
        session.Engine.ItemStateChanged += watch.ItemStateChanged;
        session.GraphReplaced += watch.GraphReplaced;
    }

    private void Unwatch(TaskStagingSession session)
    {
        SessionWatch? watch;
        lock (_watchLock)
        {
            _removeWhenLeft.Remove(session);
            if (!_watched.Remove(session, out watch)) return;
        }
        session.Changed -= watch.Changed;
        session.Engine.ItemStateChanged -= watch.ItemStateChanged;
        session.GraphReplaced -= watch.GraphReplaced;
    }

    private sealed record SessionWatch(IStagingRunTarget Target, Action Changed, Action<MutationItemState> ItemStateChanged, Action GraphReplaced);

    // INVARIANT: every change of what is shown passes here, so the cards show the bookmark of what is shown.
    private void NotifyGraphChanged()
    {
        RefreshBookmarks();
        OnPropertyChanged(nameof(StagingGraph));
    }

    private void NotifyGraphChanged(TaskStagingSession session)
    {
        if (IsSelected(session)) NotifyGraphChanged();
    }

    /// <summary>Redraws every node decoration (tool-change marker, direct-apply limit, ...).</summary>
    private void Redecorate(TaskStagingSession session)
    {
        foreach (var decorator in _decorators) decorator.Decorate(session);
    }

    /// <summary>The handler of the commands on <paramref name="session"/>'s graph nodes (they act on that session, shown or not).</summary>
    private SessionGraphActions ActionsFor(TaskStagingSession session) => new(this, session);

    /// <summary>
    /// The commands on one session's graph nodes and the synthesis target they start (step 2.4: in the plan graph a node
    /// may be another live task's). A command that needs the session shown (arming and direct apply, which the editor
    /// carries out; Quick Ask and Revise, which read the shown run) shows it first.
    /// </summary>
    private sealed class SessionGraphActions : IMutationGraphActionHandler, IStagingSynthesisTarget
    {
        private readonly StagingAreaCoordinatorViewModel _owner;
        private readonly TaskStagingSession _session;

        public SessionGraphActions(StagingAreaCoordinatorViewModel owner, TaskStagingSession session)
        {
            _owner = owner;
            _session = session;
        }

        private StagingSessionServices Services => _owner._selected.ServicesFor(_session);

        public bool IsReadOnly => false;

        public Task ApplyMutationAsync(ScopedMutationId targetId) => _owner.RunShownAsync(_session, () => Services.Actions.ArmAsync(targetId));
        public Task DirectApplyMutationAsync(ScopedMutationId targetId) => _owner.RunShownAsync(_session, () => Services.Actions.DirectApplyAsync(targetId));
        public Task ArmNextAsync() => _owner.RunShownAsync(_session, () => _owner.ArmNextAsync(_session));

        public Task CopyTextAsync(string text) => _owner.CopyTextAsync(text);
        public Task DisarmMutationAsync() => Services.Actions.DisarmAsync();
        public Task DisarmMutationAsync(ScopedMutationId targetId) => Services.Actions.DisarmAsync(targetId);
        public Task MarkDoneMutationAsync(ScopedMutationId targetId) => Services.Actions.MarkDoneAsync(targetId);
        public void RejectMutation(ScopedMutationId targetId) => Services.Actions.ToggleReject(targetId, () => _owner.NotifyGraphChanged(_session));

        /// <summary>
        /// Generates the change's code again. A change in conflict is regenerated from the file as it is now, once the
        /// user has been warned that its plan was made from the old code.
        /// </summary>
        public async Task RetryMutationAsync(ScopedMutationId targetId)
        {
            // Already generating (from another entry point) or nothing to retry: no second dialog, no second call.
            if (_session.Queue.Find(targetId) is not { CanRetry: true } change) return;
            var conflicted = change.State == MutationState.Conflict ? change : null;
            if (conflicted != null && !await _owner.ConfirmRegenerateFromCurrentCodeAsync(conflicted)) return;

            await _owner._branchSynthesisService.RetryMutationSynthesisAsync(targetId, this, _owner._agentConfig,
                contextFiles: ContextFiles, readFilesAgain: conflicted != null);
        }

        public Task LoadUnloadedActiveMutationsAsync() =>
            Services.Results.GenerateMissingAsync((changes, title) => _owner._branchSynthesisService.SynthesizeMutationsBatchAsync(changes, title, this, _owner._agentConfig, contextFiles: ContextFiles));

        public Task RetryFailedMutationsAsync() =>
            Services.Results.RetryFailedAsync((changes, title) => _owner._branchSynthesisService.SynthesizeMutationsBatchAsync(changes, title, this, _owner._agentConfig, contextFiles: ContextFiles));

        /// <summary>The files the change set was planned from: code generated again reads them (SynthesizeMutationsBatchAsync).</summary>
        private IReadOnlyList<string>? ContextFiles => _session.ChangeSet?.HydratedFiles;

        public Task LoadAlternativeBranchAsync(AlternativeVertex vertex, PlanAlternative alternative)
        {
            ArgumentNullException.ThrowIfNull(alternative);
            return Services.Branches.LoadAsync(vertex, () => _owner._branchSynthesisService.SynthesizeAlternativeBranchAsync(alternative, this, _owner._agentConfig));
        }

        public void RequestRevision(string note) => _ = _owner.RunShownAsync(_session, () =>
        {
            _owner.RevisionRequested?.Invoke(note);
            return Task.CompletedTask;
        });

        public void RequestRegenerate(bool withoutEarlierChanges) => _ = _owner.RunShownAsync(_session, () =>
        {
            _owner.RegenerateRequested?.Invoke(withoutEarlierChanges);
            return Task.CompletedTask;
        });

        public void RequestQuickAsk(ScopedMutationId? change) => _ = _owner.RunShownAsync(_session, () =>
        {
            _owner.QuickAskRequested?.Invoke(change);
            return Task.CompletedTask;
        });

        public void ShowHydrationFiles(IReadOnlyList<string> files) => _owner.RequestHydrationFiles(files);
        public void ShowRawOutput(ScopedMutationId targetId) => _owner.ShowRawOutput(_session, targetId);
        public void ToggleBookmark(MutationVertex change) => _owner.ToggleBookmark(change);

        public void ToggleResumeStep(MutationVertex change, int step) => _owner._dispatcher.Invoke(() =>
        {
            if (change.ToggleResumeStep(step)) _session.NotifyChanged(); // saves the task
        });

        public void InspectMutation(MutationVertex change) => _owner.InspectMutation(change);
        public void ShowAppliedInEditor(MutationVertex change) => _ = _owner.ShowAppliedInEditorAsync(change);

        public IMutationQueueStore QueueStore => _session.Queue;
        public void UpdateMutationResult(MutationCodeResult result) => _owner.UpdateMutationResult(_session, result);
        public void MarkMutationError(ScopedMutationId scopedId, string errorMessage) => Services.Results.MarkError(scopedId, errorMessage);
        public void RecordModelOutput(ModelOutputEvent modelEvent, string? scopeId = null) => _owner.RecordModelOutput(_session, modelEvent, scopeId);
        public void StoreChangeBaseline(ScopedMutationId scopedId, string filePath, string text) => _session.Baselines.ReplaceForChange(scopedId, filePath, text);
    }

    /// <summary>The pipeline's calls bound to one session (<see cref="ForSession"/>).</summary>
    private sealed class SessionRunTarget : IStagingRunTarget, IStagingPayloadTarget
    {
        private readonly StagingAreaCoordinatorViewModel _owner;
        private readonly TaskStagingSession _session;

        public SessionRunTarget(StagingAreaCoordinatorViewModel owner, TaskStagingSession session)
        {
            _owner = owner;
            _session = session;
        }

        public Guid? RunId => _session.RunId;
        public bool IsSelected => _owner.IsSelected(_session);
        public RunDisplayState Display => _session.Display;
        public int StagedItemCount => _session.Engine.Items.Count;
        public ChangeSet? CurrentChangeSet => _session.ChangeSet;
        public IReadOnlyList<MutationItemState> Items => _session.Engine.Items;

        public string? ApplyBlockedReason
        {
            get => _session.ApplyBlockedReason;
            set => _session.ApplyBlockedReason = value;
        }

        public IReadOnlyDictionary<string, string>? ConflictHints
        {
            get => _session.ConflictHints;
            set => _session.ConflictHints = value;
        }

        public IReadOnlyList<AppliedEdit> AppliedEdits => _session.Baselines.AppliedEdits;

        public void FollowAppliedEdits(IReadOnlyList<AppliedEdit> edits)
        {
            // Moved at once, since the plan lets the task apply right after; only announcing (and saving) it waits for the UI.
            if (_session.Baselines.Follow(edits)) _ = _owner._dispatcher.InvokeAsync(_session.NotifyChanged);
        }

        public void SetEarlierTaskNotes(IReadOnlyDictionary<ScopedMutationId, string> notes) => _ = _owner._dispatcher.InvokeAsync(() =>
        {
            foreach (var change in _session.AllMutationVertices()) change.EarlierTaskNote = notes.GetValueOrDefault(change.ScopedId);
        });

        public void RejectOpen() =>
            _owner._dispatcher.Invoke(() => _owner._selected.ServicesFor(_session).Actions.RejectOpen(() => _owner.NotifyGraphChanged(_session)));

        public void RestoreRejected() =>
            _owner._dispatcher.Invoke(() => _owner._selected.ServicesFor(_session).Actions.RestoreRejected(() => _owner.NotifyGraphChanged(_session)));

        public void Clear() => _owner.Clear(_session);
        public void ShowLoadingGraph() => _owner.ShowLoadingGraph(_session);

        public ChangeSet? AcceptPayload(
            object payload,
            IReadOnlyList<string>? hydratedFiles = null,
            IReadOnlyList<KeptChatHandle>? keptChats = null,
            Func<string, bool>? isOutsideScope = null) =>
            payload is IStructuredPayload structured
                ? StagingPayloadDispatcher.Dispatch(structured, this, hydratedFiles, keptChats, isOutsideScope)
                : null;

        public void UpdateHydratedFiles(IReadOnlyList<string> files) => _owner.UpdateHydratedFiles(_session, files);

        public void UpdateKeptChats(IReadOnlyList<KeptChatHandle> chats) => _owner.UpdateKeptChats(_session, chats);

        public void UpdateFileBaselines(IReadOnlyList<FileBaseline> baselines) => _owner.UpdateFileBaselines(_session, baselines);

        public void StreamAskResponse(string userPrompt, string partialResponse, string modelName = "", IReadOnlyList<string>? attachedFiles = null) =>
            _owner._selected.ServicesFor(_session).AskAnswers.Stream(userPrompt, partialResponse, modelName, attachedFiles);

        public void MountAskResponse(string userPrompt, IReadOnlyList<IResponseSegment> segments, string modelName = "",
            string latencyDisplay = "", string tokensDisplay = "", bool isError = false, IReadOnlyList<string>? attachedFiles = null,
            bool isTaskOutcome = false) =>
            _owner._selected.ServicesFor(_session).AskAnswers.Complete(userPrompt, segments, modelName, latencyDisplay, tokensDisplay, isError, attachedFiles, isTaskOutcome);

        public void FinalizeExecution() => _owner.FinalizeExecution(_session);

        public TaskGraphSnapshot? CaptureGraphSnapshot(string? rawAgentResponse = null) =>
            StagingAreaCoordinatorViewModel.CaptureGraphSnapshot(_session, rawAgentResponse);

        public void MountDraftChangeSetRoot(DraftChangeSetRootPayload draft) => _owner.MountDraftChangeSetRoot(_session, draft);
        public void BuildInitialGraph(ChangeSet plan) => _owner.BuildInitialGraph(_session, plan);
        public void RecordModelOutput(ModelOutputEvent modelEvent, string? scopeId = null) => _owner.RecordModelOutput(_session, modelEvent, scopeId);
        public void UpdateMutationResult(MutationCodeResult result) => _owner.UpdateMutationResult(_session, result);
    }

    private static string FormatError(WorkspaceDiagnostic e) =>
        $"{Path.GetFileName(e.FilePath)}:{e.Line}  {e.Code}  {e.Message}";

    private static bool SamePath(string a, string b) =>
        string.Equals(a.Replace('\\', '/').TrimStart('/'), b.Replace('\\', '/').TrimStart('/'), StringComparison.OrdinalIgnoreCase);
}
