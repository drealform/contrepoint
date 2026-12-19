using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WonderBuild.Core.Attributes;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.History;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.Common;
using WonderBuild.Presentation.Services;

namespace WonderBuild.Presentation.ViewModels.Components;

/// <summary>A challenge on the plan root, shown like a task's challenge.</summary>
public sealed record PlanChallengeItemViewModel(string Category, string Description, string Severity)
{
    /// <summary>A different approach the planner suggests (decision 23); accepting one re-plans.</summary>
    public bool IsAlternative => string.Equals(Category, "Alternative", StringComparison.OrdinalIgnoreCase);

    /// <summary>The user chose to have the tasks handle it: it is added to each task's prompt when the task runs.</summary>
    public bool PassToTasks { get; set; }
}

/// <summary>
/// The plan view (docs/plan-feature.md, phase 1), shared by the WPF and Godot shells. A planning answer arrives as a
/// draft: the root (difficulty, approach, challenges) over tasks the user edits, adds, removes and reorders, each
/// with its own profile. Edits are saved on the draft as they happen (<see cref="PlanDrafts"/>). Approving hands the
/// plan to <see cref="PlanCoordinator"/>; from then on the view shows each task's run and the actions its state allows.
/// Re-planning is <see cref="Revision"/>; the order rules of the task rows are <see cref="PlanTaskList"/>.
/// </summary>
[GenViewModel]
public sealed partial class PlanViewModel : ViewModelBase, IPlanTaskItemHost, IPlanRevisionHost, IPlanGraphSource, IDisposable
{
    private static readonly TimeSpan SaveDelay = TimeSpan.FromMilliseconds(400);

    private readonly PlanCoordinator _plans;
    private readonly PlanDrafts _store;
    private readonly IPlanDraftSource _drafts;
    private readonly IUiDispatcher _dispatcher;
    private readonly IPlanHistorySource _history;
    private readonly IDiagnosticsLogSink? _log;
    private readonly IUserConfirmationService? _confirmation;
    private readonly UserSettingsManager _settingsManager;
    private readonly DebouncedSave _saver;
    private readonly PlanTaskList _taskList;

    private PlanRecord? _plan;
    private bool _isLoading;
    private bool _isCraftModeEnabled;
    private Task _takingDraft = Task.CompletedTask;
    private readonly object _inFlightGate = new();
    private readonly HashSet<Task> _inFlight = new();

    public PlanViewModel(
        PlanCoordinator plans,
        PlanDrafts store,
        IPlanDraftSource drafts,
        IUiDispatcher dispatcher,
        IPlanHistorySource history,
        ObservableCollection<string> availableProfiles,
        UserSettingsManager settingsManager,
        IDiagnosticsLogSink? log = null,
        IUserConfirmationService? confirmation = null,
        TimeSpan? saveDelay = null)
    {
        _confirmation = confirmation;
        _settingsManager = settingsManager ?? throw new ArgumentNullException(nameof(settingsManager));
        _isCraftModeEnabled = _settingsManager.Current.EnableCraftMode;
        _plans = plans ?? throw new ArgumentNullException(nameof(plans));
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _drafts = drafts ?? throw new ArgumentNullException(nameof(drafts));
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _history = history ?? throw new ArgumentNullException(nameof(history));
        AvailableProfiles = availableProfiles ?? throw new ArgumentNullException(nameof(availableProfiles));
        SyncProfileChoices();
        AvailableProfiles.CollectionChanged += (_, _) => SyncProfileChoices();
        _log = log;
        _saver = new DebouncedSave(SaveDraftAsync, saveDelay ?? SaveDelay, ex => Report("Could not save the plan draft", ex));
        _taskList = new PlanTaskList(Tasks, item =>
        {
            item.NotifyNeedsChanged();
            ((IPlanTaskItemHost)this).OnTaskEdited(item);
            StructureChanged?.Invoke(); // a need was ticked or cleared: an edge of the plan graph changed
        });
        Revision = new PlanRevisionPanelViewModel(this, drafts);
        Editor = new PlanTaskEditorViewModel(this);

        _drafts.PlanDrafted += OnPlanDrafted;
        _plans.PlanChanged += OnPlanChanged;
        _plans.Faulted += OnPlanFaulted;
        _plans.PlanDeleted += OnPlanDeleted;
        _history.ActiveSessionChanged += OnActiveSessionChanged;
        _history.PlanOpenRequested += OnPlanOpenRequested;
    }

    /// <summary>A plan was put in front of the user (a new draft, one opened from history): shells switch to it.</summary>
    public event Action? PlanOpened;

    /// <summary>The currently loaded plan record, if any (read-only snapshot for cross-tab overlays).</summary>
    public PlanRecord? CurrentPlanRecord => _plan;

    /// <summary>The plan shown was taken away (the session changed and the new one has no plan to show, or it was discarded or deleted).</summary>
    public event Action? PlanClosed;

    /// <summary>The plan graph's shape changed: tasks added, removed, reordered, re-linked, or a run state changed.</summary>
    public event Action? StructureChanged;

    // --- The plan graph (IPlanGraphSource) ---

    IReadOnlyList<IPlanTaskNode> IPlanGraphSource.TaskNodes => Tasks;

    IReadOnlyList<WonderBuild.Core.Models.PlanChallenge> IPlanGraphSource.RootChallenges =>
        Challenges.Select(c => new WonderBuild.Core.Models.PlanChallenge(c.Category, c.Description, c.Severity)).ToList();

    bool IPlanGraphSource.CanPassChallengesToTasks => IsEditable;

    bool IPlanGraphSource.IsPassedToTasks(WonderBuild.Core.Models.PlanChallenge challenge) =>
        FindChallenge(challenge) is { PassToTasks: true };

    /// <summary>Only while the draft is editable; an Alternative is a different plan, never passed to the tasks.</summary>
    void IPlanGraphSource.SetPassedToTasks(WonderBuild.Core.Models.PlanChallenge challenge, bool pass)
    {
        if (!IsEditable || FindChallenge(challenge) is not { IsAlternative: false } item || item.PassToTasks == pass) return;
        item.PassToTasks = pass;
        ScheduleSave();
    }

    string? IPlanGraphSource.GraphLayoutOrientation => _plan?.GraphLayoutOrientation;

    /// <summary>
    /// Any plan state: a draft carries it in its next save; an approved or corrected plan, read-only otherwise, has
    /// only this field saved (<see cref="PlanCoordinator.SetGraphLayoutOrientationAsync"/>). The graph is not rebuilt.
    /// </summary>
    void IPlanGraphSource.SetGraphLayoutOrientation(string? orientation)
    {
        if (_plan is not { } plan || plan.GraphLayoutOrientation == orientation) return;
        _plan = plan with { GraphLayoutOrientation = orientation };
        if (plan.State == PlanState.Draft) _saver.Schedule();
        else SaveGraphLayoutOrientation(plan.Id, orientation);
    }

    private void SaveGraphLayoutOrientation(Guid planId, string? orientation) =>
        Track(GuardAsync(() => _plans.SetGraphLayoutOrientationAsync(planId, orientation), "Could not save the graph direction"));

    PlanChangeBookmark? IPlanGraphSource.BookmarkedChange => _plan?.BookmarkedChange;

    /// <summary>Saved like the graph direction: a draft in its next save, any other plan state on its own.</summary>
    void IPlanGraphSource.SetBookmarkedChange(PlanChangeBookmark? bookmark)
    {
        if (_plan is not { } plan || plan.BookmarkedChange == bookmark) return;
        _plan = plan with { BookmarkedChange = bookmark };
        if (plan.State == PlanState.Draft) _saver.Schedule();
        else SaveBookmarkedChange(plan.Id, bookmark);
    }

    private void SaveBookmarkedChange(Guid planId, PlanChangeBookmark? bookmark) =>
        Track(GuardAsync(() => _plans.SetBookmarkedChangeAsync(planId, bookmark), "Could not save the bookmark"));

    private PlanChallengeItemViewModel? FindChallenge(WonderBuild.Core.Models.PlanChallenge challenge) =>
        Challenges.FirstOrDefault(c =>
            string.Equals(c.Category, challenge.Category, StringComparison.Ordinal)
            && string.Equals(c.Description, challenge.Description, StringComparison.Ordinal));

    /// <summary>An Alternative re-plans with it; any other challenge starts a re-plan note about it.</summary>
    void IPlanGraphSource.OnChallengeChosen(WonderBuild.Core.Models.PlanChallenge challenge)
    {
        var item = new PlanChallengeItemViewModel(challenge.Category, challenge.Description, challenge.Severity);
        if (item.IsAlternative)
        {
            Track(GuardAsync(() => Revision.UseAlternativeAsync(item), "The re-plan failed"));
            return;
        }

        Revision.Note = RevisionNotes.AddChallenge(Revision.Note, challenge.Description);
    }

    public ObservableCollection<PlanTaskItemViewModel> Tasks { get; } = new();
    public ObservableCollection<PlanChallengeItemViewModel> Challenges { get; } = new();

    /// <summary>The profiles a task can pick; an empty choice runs it on the plan's default.</summary>
    public ObservableCollection<string> AvailableProfiles { get; }

    /// <summary>What a task's profile picker offers: "Plan default" (no profile of its own), then every profile.</summary>
    public ObservableCollection<string> ProfileChoices { get; } = new();

    private void SyncProfileChoices()
    {
        var choices = new[] { PlanTaskItemViewModel.PlanDefaultProfile }
            .Concat(AvailableProfiles.Where(p => p != PlanTaskItemViewModel.PlanDefaultProfile)).ToList();
        if (ProfileChoices.SequenceEqual(choices)) return;
        ProfileChoices.Clear();
        foreach (string choice in choices) ProfileChoices.Add(choice);
    }

    /// <summary>Re-planning this plan with notes.</summary>
    public PlanRevisionPanelViewModel Revision { get; }

    /// <summary>The planned-task editor opened from a task's node in the graph.</summary>
    public PlanTaskEditorViewModel Editor { get; }

    public Guid? PlanId => _plan?.Id;

    [GenProp(isPrivateSet: true)]
    [AlsoNotify(nameof(IsDraft))]
    [AlsoNotify(nameof(IsApproved))]
    [AlsoNotify(nameof(IsReadOnly))]
    [AlsoNotify(nameof(IsEditable))]
    [AlsoNotify(nameof(StateText))]
    [AlsoNotify(nameof(IsEmpty))]
    [AlsoNotify(nameof(CanCancelPlan))]
    private bool _hasPlan;

    [GenProp(isPrivateSet: true)]
    private string _goal = string.Empty;

    [GenProp(isPrivateSet: true)]
    private string? _challengeLevel;

    /// <summary>How the goal is sliced and why; the user may edit it while the plan is a draft.</summary>
    [GenProp]
    private string _approach = string.Empty;

    [GenProp(isPrivateSet: true)]
    private string? _defaultProfileName;

    [GenProp(isPrivateSet: true)]
    [AlsoNotify(nameof(IsDraft))]
    [AlsoNotify(nameof(IsApproved))]
    [AlsoNotify(nameof(IsReadOnly))]
    [AlsoNotify(nameof(IsEditable))]
    [AlsoNotify(nameof(StateText))]
    [AlsoNotify(nameof(CanCancelPlan))]
    private PlanState _state;

    /// <summary>The running plan waits for the error check of a task it just applied: Continue is hidden meanwhile.</summary>
    [GenProp(isPrivateSet: true)]
    [AlsoNotify(nameof(StateText))]
    private bool _isCheckingForErrors;

    /// <summary>
    /// Why the running plan does not start its next task now (a change is armed in the session it would take over,
    /// decision 36); null when nothing holds it. The plan goes on by itself once the change ends.
    /// </summary>
    [GenProp(isPrivateSet: true)]
    [AlsoNotify(nameof(StateText))]
    private string? _startHeldReason;

    /// <summary>The planner returned no tasks: the goal is too big for one plan (see its Clarification challenge).</summary>
    [GenProp(isPrivateSet: true)]
    private bool _isRefused;

    [GenProp(isPrivateSet: true)]
    private string? _errorMessage;

    /// <summary>
    /// An approved plan with work left and nothing running: after a restart, or when a task could not start because a
    /// typed prompt was running. Resuming continues with the next task that can run.
    /// </summary>
    [GenProp(isPrivateSet: true)]
    private bool _canResume;

    public bool IsEmpty => !HasPlan;
    public bool IsReadOnly => !IsEditable;
    public bool IsDraft => HasPlan && State == PlanState.Draft;

    /// <summary>A draft the user can edit: not while a re-plan runs, since its answer replaces the plan as sent.</summary>
    public bool IsEditable => IsDraft && !Revision.IsRevising;
    public bool IsApproved => HasPlan && State == PlanState.Approved;

    public string StateText => !HasPlan ? string.Empty : State switch
    {
        PlanState.Draft => "Draft: edit the tasks, then approve",
        PlanState.Approved when IsCheckingForErrors => "Checking for new errors…",
        PlanState.Approved when StartHeldReason is { } held => held,
        PlanState.Approved => "Approved: tasks run one after another",
        PlanState.Corrected => "Corrected: replaced by a revision (read-only)",
        PlanState.Discarded => "Discarded: kept in history (read-only)",
        _ => State.ToString()
    };

    public bool CanApprove => IsDraft && ApproveBlockedReason == null;

    /// <summary>Why a draft cannot be approved yet, for the view to show beside Approve; null when it can, or when it is not a draft.</summary>
    public string? ApproveBlockedReason
    {
        get
        {
            if (!IsDraft || _plan == null) return null;
            if (Revision.IsRevising) return "A re-plan is running; its answer replaces this draft.";
            if (Tasks.Count == 0) return "The plan has no tasks.";
            if (Tasks.FirstOrDefault(t => string.IsNullOrWhiteSpace(t.Title) || string.IsNullOrWhiteSpace(t.Prompt)) is { } incomplete)
            {
                return $"Task {incomplete.Number} needs a title and a prompt.";
            }

            return _plans.CanStart(_plan) ? null : "Another plan still has work: finish or cancel it first.";
        }
    }

    public bool CanCancelPlan => IsApproved && _plan != null && PlanRunState.CanCancel(_plan);

    partial void OnApproachChanged(string value)
    {
        if (!_isLoading && IsEditable) ScheduleSave();
    }

    // --- Showing a plan ---

    /// <summary>Shows <paramref name="plan"/>: a draft is editable, any other plan is read-only.</summary>
    public void Load(PlanRecord plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        _isLoading = true;
        try
        {
            _plan = plan;
            Goal = plan.Goal;
            ChallengeLevel = plan.ChallengeLevel;
            Approach = plan.Approach ?? string.Empty;
            DefaultProfileName = plan.DefaultProfileName;
            State = plan.State;
            IsRefused = plan.Tasks.Count == 0;
            ErrorMessage = null;
            IsCheckingForErrors = _plans.IsCheckingForErrors(plan.Id);
            StartHeldReason = _plans.StartHeldReason(plan.Id);
            CanResume = CanContinue(plan);
            Revision.Clear();

            Challenges.Clear();
            foreach (var c in plan.Challenges ?? Array.Empty<PlanRootChallenge>())
            {
                Challenges.Add(new PlanChallengeItemViewModel(c.Category, c.Description, c.Severity) { PassToTasks = c.PassToTasks });
            }

            bool editable = plan.State == PlanState.Draft && !Revision.IsRevising;
            _taskList.Reset(
                plan.Tasks.OrderBy(t => t.Order).Select(t => new PlanTaskItemViewModel(this, t, editable)),
                plan.Tasks.ToDictionary(t => t.Id, t => (IReadOnlyCollection<Guid>)(t.DependsOn ?? Array.Empty<Guid>())));

            HasPlan = true;
            OnStructureChanged();
        }
        finally
        {
            _isLoading = false;
        }

        StructureChanged?.Invoke();
    }

    /// <summary>
    /// Follows the active session: its approved plan with unfinished work is loaded, ready to resume, else its newest
    /// draft, and a plan of another session is taken away (its edits saved first). It is loaded, not put in front: the
    /// history restore opens the latest tab, and only a plan's own tab (or its task's run) brings a plan to the front.
    /// A plan of this session already loaded (its tab was opened, a draft) is never replaced.
    /// </summary>
    public async Task LoadResumableAsync(CancellationToken ct = default)
    {
        var sessionId = _history.ActiveSessionId;
        await FlushAsync();
        var plan = sessionId is { } id ? await _plans.FindPlanToShowAsync(id, ct) : null;

        await _dispatcher.InvokeAsync(() =>
        {
            // Another switch happened during the look-up: the load for the session now active decides what is shown.
            if (_history.ActiveSessionId != sessionId) return;
            if (_plan != null && _plan.SessionId == sessionId) return;
            if (plan != null)
            {
                Load(plan);
                RaiseCommandStates();
            }
            else if (_plan != null) Close();
        });
    }

    /// <summary>Shows no plan. The plan itself is untouched: it stays in history, and a running one goes on.</summary>
    private void Close()
    {
        _isLoading = true;
        try
        {
            _plan = null;
            Goal = string.Empty;
            ChallengeLevel = null;
            Approach = string.Empty;
            DefaultProfileName = null;
            State = PlanState.Draft;
            IsRefused = false;
            ErrorMessage = null;
            StartHeldReason = null;
            CanResume = false;
            Revision.Clear();
            Challenges.Clear();
            _taskList.Reset(Array.Empty<PlanTaskItemViewModel>(), new Dictionary<Guid, IReadOnlyCollection<Guid>>());
            HasPlan = false;
            OnStructureChanged();
        }
        finally
        {
            _isLoading = false;
        }

        OnPropertyChanged(nameof(CanCancelPlan));
        StructureChanged?.Invoke();
        PlanClosed?.Invoke();
    }

    /// <summary>Shows a saved plan (e.g. its Plan tab was opened from history).</summary>
    public async Task OpenPlanAsync(Guid planId, CancellationToken ct = default)
    {
        if (_plan?.Id == planId)
        {
            await _dispatcher.InvokeAsync(() => PlanOpened?.Invoke()); // already shown: bring it to the front again
            return;
        }

        await FlushAsync();
        var plan = await _store.GetAsync(planId, ct);
        if (plan != null) await _dispatcher.InvokeAsync(() => Show(plan));
    }

    /// <summary>Loads the plan and brings it to the front.</summary>
    private void Show(PlanRecord plan)
    {
        Load(plan);
        RaiseCommandStates();
        PlanOpened?.Invoke();
    }

    // --- Draft editing ---

    [GenCommand(nameof(IsEditable), Name = "AddTaskCommand")]
    public void AddTask()
    {
        if (!IsEditable) return; // a command bound before the plan was approved may still fire
        var task = new PlannedTask(Guid.NewGuid(), Tasks.Count, string.Empty, null, null, null, false, null, null, PlanTaskStatus.Pending, null,
            Title: "New task");
        _taskList.Add(new PlanTaskItemViewModel(this, task, isEditable: true));
        OnDraftChanged(structure: true);
    }

    /// <inheritdoc/>
    public event Action<Guid>? TaskRemovedByUser;

    void IPlanTaskItemHost.Remove(PlanTaskItemViewModel item)
    {
        if (!IsEditable || !Tasks.Contains(item)) return;
        TaskRemovedByUser?.Invoke(item.Id);
        if (_taskList.Remove(item)) OnDraftChanged(structure: true);
    }

    bool IPlanTaskItemHost.CanMove(PlanTaskItemViewModel item, int offset) => _taskList.CanMove(item, offset);

    string? IPlanTaskItemHost.WhyCannotMove(PlanTaskItemViewModel item, int offset) => _taskList.WhyCannotMove(item, offset);

    void IPlanTaskItemHost.Move(PlanTaskItemViewModel item, int offset)
    {
        if (IsEditable && _taskList.Move(item, offset)) OnDraftChanged(structure: true);
    }

    void IPlanTaskItemHost.OnTaskEdited(PlanTaskItemViewModel item)
    {
        if (_isLoading || !IsEditable) return;
        _taskList.RefreshLabelsOf(item);
        OnDraftChanged();
    }

    void IPlanTaskItemHost.OnNoteChanged() => Revision.Refresh();

    public bool IsCraftModeEnabled => _isCraftModeEnabled;

    bool IPlanTaskItemHost.CanToggleCraftStub(PlanTaskItemViewModel item) =>
        IsEditable || (IsApproved && item.Status == PlanTaskStatus.Pending);

    void IPlanTaskItemHost.OnCraftStubChanged(PlanTaskItemViewModel item, bool useCraftStub)
    {
        if (_isLoading || !_isCraftModeEnabled) return;
        if (IsEditable)
        {
            OnDraftChanged();
            return;
        }

        if (IsApproved && _plan is { } plan && item.Status == PlanTaskStatus.Pending)
        {
            _plan = plan with
            {
                Tasks = plan.Tasks.Select(t => t.Id == item.Id ? t with { UseCraftStub = useCraftStub } : t).ToList()
            };
            SaveTaskUseCraftStub(plan.Id, item.Id, useCraftStub);
        }
    }

    private void SaveTaskUseCraftStub(Guid planId, Guid taskId, bool useCraftStub) =>
        Track(GuardAsync(() => _plans.SetTaskUseCraftStubAsync(planId, taskId, useCraftStub), "Could not save Craft stub choice"));

    /// <summary>Updates Craft Mode visibility when General settings change.</summary>
    public void RefreshFromSettings()
    {
        bool enabled = _settingsManager.Current.EnableCraftMode;
        if (enabled == _isCraftModeEnabled) return;
        _isCraftModeEnabled = enabled;
        OnPropertyChanged(nameof(IsCraftModeEnabled));
        foreach (var task in Tasks) task.RefreshCraftMode();
        if (HasPlan) StructureChanged?.Invoke();
    }

    /// <summary>Approves the draft as edited; <see cref="PlanCoordinator"/> runs its tasks one after another.</summary>
    [GenCommand(nameof(CanApprove), Name = "ApproveCommand")]
    public async Task ApproveAsync()
    {
        if (!CanApprove) return;
        var plan = BuildRecord();
        // Locked first, as DiscardDraftAsync does: an edit made while the pending save is dropped would schedule a
        // draft save of its own, and be missing from the plan approved below.
        SetEditable(plan with { State = PlanState.Approved }, editable: false);
        await _saver.DiscardPendingAsync(); // the approved plan below carries every edit

        try
        {
            await _plans.StartAsync(plan);
        }
        catch (Exception ex)
        {
            // Not started at all (the coordinator refused it): the plan is still the user's draft.
            if (_plans.ActivePlan?.Id != plan.Id) SetEditable(plan, editable: true);
            Report("The plan could not start", ex);
        }
    }

    /// <summary>
    /// U1: the draft is kept in history as Discarded (read-only, never approved) and the view closes. Pending edits are
    /// dropped first, so the autosave cannot write the draft back.
    /// </summary>
    [GenCommand(nameof(IsEditable), Name = "DiscardDraftCommand")]
    public async Task DiscardDraftAsync()
    {
        if (!IsEditable) return;
        var draft = BuildRecord();
        SetEditable(draft with { State = PlanState.Discarded }, editable: false); // no edit schedules a draft save from here
        await _saver.DiscardPendingAsync();
        try
        {
            await _plans.DiscardDraftAsync(draft);
            await _dispatcher.InvokeAsync(() =>
            {
                if (_plan?.Id == draft.Id) Close();
            });
        }
        catch (Exception ex)
        {
            await _dispatcher.InvokeAsync(() =>
            {
                if (_plan?.Id == draft.Id) SetEditable(draft, editable: true);
            });
            Report("Could not discard the draft", ex);
        }
    }

    private void SetEditable(PlanRecord plan, bool editable)
    {
        _plan = plan;
        State = plan.State;
        foreach (var task in Tasks)
        {
            task.IsEditable = editable;
            task.RefreshCraftMode();
        }
        OnStructureChanged();
    }

    // --- Running ---

    [GenCommand(nameof(CanResume), Name = "ResumeCommand")]
    public async Task ResumeAsync()
    {
        if (_plan == null || !CanResume) return;
        CanResume = false;
        RaiseCommandStates();
        await GuardAsync(() => _plans.ResumeAsync(_plan.Id));
    }

    [GenCommand(nameof(CanCancelPlan), Name = "CancelPlanCommand")]
    public Task CancelPlanAsync() => GuardAsync(_plans.CancelPlanAsync);

    Task IPlanTaskItemHost.RetryAsync(PlanTaskItemViewModel item) => OnActivePlanAsync(() => _plans.RetryTaskAsync(item.Id));

    /// <summary>
    /// Continue on the task that holds the plan does what Continue on the plan does. When the plan itself has nothing
    /// to continue now (another task is staged, or every pending task waits for the user), only the hold is released:
    /// the button is offered for as long as the task holds the plan, so it must always act.
    /// </summary>
    Task IPlanTaskItemHost.ContinuePastErrorsAsync(PlanTaskItemViewModel item) =>
        CanResume || _plan is not { } plan || item.TaskRecordId is not { } run
            ? ResumeAsync()
            : OnActivePlanAsync(() => _plans.ReleaseErrorHoldAsync(plan.Id, run));

    Task IPlanTaskItemHost.SettleAsync(PlanTaskItemViewModel item, bool applied) => OnActivePlanAsync(() => _plans.SettleTaskAsync(item.Id, applied));

    Task IPlanTaskItemHost.CompleteAsync(PlanTaskItemViewModel item) => OnActivePlanAsync(() => _plans.CompleteTaskAsync(item.Id));

    /// <summary>Asked first: rejecting is the whole task's changes at once (applied ones stay, and then it counts as applied).</summary>
    async Task IPlanTaskItemHost.RejectTaskAsync(PlanTaskItemViewModel item)
    {
        if (_confirmation != null && !await _confirmation.ConfirmAsync(
                $"Reject task {item.Number}?",
                "Every change of this task not applied yet is rejected. Changes you already applied stay in your files, " +
                "and then the task counts as applied. A rejected task can be reopened while no other task is staged."))
        {
            return;
        }

        await OnActivePlanAsync(() => _plans.RejectTaskAsync(item.Id));
    }

    Task IPlanTaskItemHost.ReopenAsync(PlanTaskItemViewModel item) => OnActivePlanAsync(() => _plans.ReopenTaskAsync(item.Id));

    Task IPlanTaskItemHost.ResolvePausedAsync(PlanTaskItemViewModel item, bool regenerate) =>
        OnActivePlanAsync(() => _plans.ResolvePausedAsync(item.Id, regenerate));

    Task IPlanTaskItemHost.RegenerateRunAsync(PlanTaskItemViewModel item, bool withoutEarlierChanges) =>
        OnActivePlanAsync(() => _plans.RegenerateRunAsync(item.Id, withoutEarlierChanges));

    /// <summary>
    /// The coordinator acts on its active plan only. A plan shown after a restart (or opened from history) is made
    /// active first, without running anything, so the action applies before any other task starts. Only Continue goes
    /// on past new errors, so a hold on them stays.
    /// </summary>
    private Task OnActivePlanAsync(Func<Task> action) => GuardAsync(async () =>
    {
        if (_plan is { } plan && _plans.ActivePlan?.Id != plan.Id) await _plans.ActivateAsync(plan.Id);
        await action();
    });

    bool IPlanTaskItemHost.IsRunning(PlanTaskItemViewModel item) => _plan is { } plan && _plans.IsRunning(plan.Id, item.Id);

    bool IPlanTaskItemHost.IsCheckingForErrors => IsCheckingForErrors;

    void IPlanTaskItemHost.CancelRunningTask(PlanTaskItemViewModel item)
    {
        if (_plan is { } plan) _plans.CancelRunningTask(plan.Id, item.Id);
    }

    /// <summary>
    /// The graph direction and the bookmark are only ever picked here, so the shown plan's picks win over the
    /// coordinator's copy: a change saved before a pick may be announced after it, and a pick made while the plan was
    /// being approved may have missed the approved record; that one is saved again.
    /// </summary>
    private void ApplyRun(PlanRecord plan)
    {
        string? picked = _plan?.GraphLayoutOrientation;
        var bookmark = _plan?.BookmarkedChange;
        var localPendingCraft = _plan?.Tasks
            .Where(t => t.Status == PlanTaskStatus.Pending)
            .ToDictionary(t => t.Id, t => t.UseCraftStub);
        var mergedTasks = plan.Tasks.Select(t =>
            t.Status == PlanTaskStatus.Pending && localPendingCraft != null && localPendingCraft.TryGetValue(t.Id, out bool localCraft)
                ? t with { UseCraftStub = localCraft }
                : t).ToList();
        _plan = plan with { GraphLayoutOrientation = picked, BookmarkedChange = bookmark, Tasks = mergedTasks };
        if (plan.GraphLayoutOrientation != picked) SaveGraphLayoutOrientation(plan.Id, picked);
        if (plan.BookmarkedChange != bookmark) SaveBookmarkedChange(plan.Id, bookmark);
        foreach (var task in mergedTasks)
        {
            if (task.Status == PlanTaskStatus.Pending && plan.Tasks.FirstOrDefault(p => p.Id == task.Id) is { } incoming && incoming.UseCraftStub != task.UseCraftStub)
            {
                SaveTaskUseCraftStub(plan.Id, task.Id, task.UseCraftStub);
            }
        }
        State = plan.State;
        IsCheckingForErrors = _plans.IsCheckingForErrors(plan.Id);
        StartHeldReason = _plans.StartHeldReason(plan.Id);
        foreach (var task in mergedTasks)
        {
            Tasks.FirstOrDefault(t => t.Id == task.Id)?.ApplyRun(task);
        }

        CanResume = CanContinue(plan);
        OnPropertyChanged(nameof(CanCancelPlan));
        OnStructureChanged();
        StructureChanged?.Invoke(); // run states decide which task's changes are nested
    }

    /// <summary>Whether Continue is offered (<see cref="PlanRunState.CanContinue"/>); the coordinator knows which plan runs.</summary>
    private bool CanContinue(PlanRecord plan) =>
        PlanRunState.CanContinue(plan, isActivePlan: _plans.ActivePlan?.Id == plan.Id, checkingForErrors: IsCheckingForErrors);

    // --- Re-planning (IPlanRevisionHost) ---

    /// <summary>A draft, or an approved plan with nothing running; a corrected plan was already replaced.</summary>
    PlanRecord? IPlanRevisionHost.RevisablePlan =>
        _plan == null || !PlanRunState.CanRevise(_plan) ? null : IsDraft ? BuildRecord() : _plan;

    IReadOnlyDictionary<Guid, string> IPlanRevisionHost.TaskNotes =>
        Tasks.Where(t => !string.IsNullOrWhiteSpace(t.Note)).ToDictionary(t => t.Id, t => t.Note);

    bool IPlanRevisionHost.HasTaskNotes => Tasks.Any(t => !string.IsNullOrWhiteSpace(t.Note));

    void IPlanRevisionHost.ShowError(string? message) => ErrorMessage = message;

    Task IPlanRevisionHost.WhenDraftTakenAsync() => _takingDraft;

    void IPlanRevisionHost.OnRevisingChanged()
    {
        bool editable = IsEditable;
        foreach (var task in Tasks) task.IsEditable = editable;
        OnPropertyChanged(nameof(IsEditable));
        OnPropertyChanged(nameof(IsReadOnly));
        OnStructureChanged();
        StructureChanged?.Invoke(); // the graph's cards switch between editable and read-only
    }

    void IPlanRevisionHost.Report(string what, Exception ex) => Report(what, ex);

    /// <summary>Saves a pending draft edit now (the view saves edits shortly after they happen).</summary>
    public Task FlushAsync() => _saver.FlushAsync();

    public void Dispose()
    {
        _drafts.PlanDrafted -= OnPlanDrafted;
        _plans.PlanChanged -= OnPlanChanged;
        _plans.Faulted -= OnPlanFaulted;
        _plans.PlanDeleted -= OnPlanDeleted;
        _history.ActiveSessionChanged -= OnActiveSessionChanged;
        _history.PlanOpenRequested -= OnPlanOpenRequested;
        _saver.Dispose();
    }

    // --- Events ---

    private void OnPlanDrafted(PlanDraftReceived received)
    {
        _takingDraft = GuardAsync(() => TakeDraftAsync(received), "Could not open the plan");
        Track(_takingDraft);
    }

    /// <summary>An accepted answer is saved (a re-plan's as the revision of its plan) and shown; a rejected one says why.</summary>
    private async Task TakeDraftAsync(PlanDraftReceived received)
    {
        if (!received.Outcome.Succeeded)
        {
            await _dispatcher.InvokeAsync(() => ErrorMessage = received.Outcome.Error);
            return;
        }

        var sessionId = _history.ActiveSessionId
            ?? throw new InvalidOperationException("A plan arrived but no history session is active.");
        await FlushAsync(); // the draft on screen is about to be replaced: its last edits are saved first
        var draft = await _store.CreateAsync(received, sessionId);
        await _dispatcher.InvokeAsync(() => Show(draft));
    }

    private void OnPlanChanged(PlanRecord plan)
    {
        Track(_dispatcher.InvokeAsync(() =>
        {
            if (plan.Id == _plan?.Id) ApplyRun(plan);
            else OnStructureChanged(); // another plan's progress decides whether this draft may start
        }));
    }

    private void OnPlanFaulted(Exception ex) => Report("The plan stopped on an error", ex);

    /// <summary>The shown plan was deleted with its Plan tab: its pending edits are dropped and the view closes.</summary>
    private void OnPlanDeleted(Guid planId) => Track(GuardAsync(async () =>
    {
        if (await _dispatcher.InvokeAsync(() => _plan?.Id != planId)) return;
        await _saver.DiscardPendingAsync();
        await _dispatcher.InvokeAsync(() =>
        {
            if (_plan?.Id == planId) Close();
        });
    }, "Could not close the deleted plan"));

    private void OnActiveSessionChanged() => Track(GuardAsync(() => LoadResumableAsync(), "Could not look for a plan to resume"));

    private void OnPlanOpenRequested(Guid planId) => Track(GuardAsync(() => OpenPlanAsync(planId), "Could not open the plan"));

    /// <summary>
    /// Work an event handler started and nobody awaits (a session switch, an open request, a deletion, a drafted plan,
    /// a run update, a lone field save) is kept until it ends, so <see cref="WhenSettledAsync"/> can wait for it.
    /// </summary>
    private void Track(Task work)
    {
        if (work.IsCompleted) return;
        lock (_inFlightGate) _inFlight.Add(work);
        _ = work.ContinueWith(done =>
        {
            lock (_inFlightGate) _inFlight.Remove(done);
        }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    /// <summary>
    /// Completes once no handler-started work is in flight, including work started by the work it waited for (a run
    /// update that saves a pick). Tests await it instead of polling for the handler's effect.
    /// </summary>
    internal async Task WhenSettledAsync()
    {
        while (true)
        {
            Task[] pending;
            lock (_inFlightGate) pending = _inFlight.Where(t => !t.IsCompleted).ToArray();
            if (pending.Length == 0) return;
            try
            {
                await Task.WhenAll(pending);
            }
            catch
            {
                // a dispatcher call that failed: its fault is the handler's to report, settling only waits
            }
        }
    }

    // --- Helpers ---

    /// <summary>A draft edit: the approve and re-plan states may change, and the draft is saved shortly.</summary>
    private void OnDraftChanged(bool structure = false)
    {
        OnStructureChanged();
        ScheduleSave();
        if (structure) StructureChanged?.Invoke();
    }

    private void OnStructureChanged()
    {
        OnPropertyChanged(nameof(CanApprove));
        OnPropertyChanged(nameof(ApproveBlockedReason));
        RaiseCommandStates();
        Revision.Refresh();
        Editor.Revalidate();
    }

    private PlanRecord BuildRecord()
    {
        var plan = _plan ?? throw new InvalidOperationException("No plan is loaded.");
        return plan with
        {
            Approach = Approach.Trim(),
            Challenges = Challenges.Select(c => new PlanRootChallenge(c.Category, c.Description, c.Severity, c.PassToTasks)).ToList(),
            Tasks = Tasks.Select((t, i) => t.ToPlannedTask(i)).ToList(),
            UpdatedAtUtc = DateTime.UtcNow
        };
    }

    private void ScheduleSave()
    {
        if (IsDraft) _saver.Schedule();
    }

    /// <summary>Reads the draft on the UI thread, then saves it; a plan approved meanwhile is not saved as a draft.</summary>
    private async Task SaveDraftAsync()
    {
        var record = await _dispatcher.InvokeAsync(() => IsDraft ? _plan = BuildRecord() : null);
        if (record != null) await _store.SaveAsync(record);
    }

    private async Task GuardAsync(Func<Task> action, string what = "The plan action failed")
    {
        try
        {
            await action();
        }
        catch (Exception ex)
        {
            Report(what, ex);
        }
    }

    private void Report(string what, Exception ex)
    {
        _log?.AppendLog($"[{DateTime.Now:HH:mm:ss}] [PLAN ERROR] {what}: {ex.Message}");
        _ = _dispatcher.InvokeAsync(() => ErrorMessage = $"{what}: {ex.Message}");
    }
}
