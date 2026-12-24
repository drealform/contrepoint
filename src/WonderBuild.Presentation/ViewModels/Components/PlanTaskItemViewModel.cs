using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using WonderBuild.Core.Attributes;
using WonderBuild.Core.History;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.Common;

namespace WonderBuild.Presentation.ViewModels.Components;

/// <summary>What a task row asks of the plan it belongs to.</summary>
internal interface IPlanTaskItemHost
{
    void OnTaskEdited(PlanTaskItemViewModel item);
    void Remove(PlanTaskItemViewModel item);
    void Move(PlanTaskItemViewModel item, int offset);
    bool CanMove(PlanTaskItemViewModel item, int offset);

    /// <summary>Why the task cannot move by <paramref name="offset"/> ("Task 2 depends on this task"); null when it can.</summary>
    string? WhyCannotMove(PlanTaskItemViewModel item, int offset);
    Task RetryAsync(PlanTaskItemViewModel item);
    Task SettleAsync(PlanTaskItemViewModel item, bool applied);
    Task CompleteAsync(PlanTaskItemViewModel item);
    Task RejectTaskAsync(PlanTaskItemViewModel item);
    Task ReopenAsync(PlanTaskItemViewModel item);
    Task ResolvePausedAsync(PlanTaskItemViewModel item, bool regenerate);
    /// <summary>
    /// Runs a stale or staged task again from the start (its change set is made anew); <paramref name="withoutEarlierChanges"/>
    /// leaves out the changes of the tasks it depends on that are not on disk yet.
    /// </summary>
    Task RegenerateRunAsync(PlanTaskItemViewModel item, bool withoutEarlierChanges = false);
    Task ContinuePastErrorsAsync(PlanTaskItemViewModel item);
    bool IsRunning(PlanTaskItemViewModel item);

    /// <summary>The plan waits for the error check of a task it just applied: no task offers Continue meanwhile.</summary>
    bool IsCheckingForErrors { get; }
    void CancelRunningTask(PlanTaskItemViewModel item);
    void OnNoteChanged();
    bool IsCraftModeEnabled { get; }
    bool CanToggleCraftStub(PlanTaskItemViewModel item);
    void OnCraftStubChanged(PlanTaskItemViewModel item, bool useCraftStub);
}

/// <summary>One button a task offers: its text and what it runs. Every view draws a task's actions from these.</summary>
public sealed record PlanTaskAction(string Label, System.Windows.Input.ICommand Command, string? Hint = null)
{
    /// <summary>
    /// The label. A list item's automation name is its data's text: a record's generated ToString gave screen readers
    /// "PlanTaskAction { Label = ▲ Run earlier, … }".
    /// </summary>
    public override string ToString() => Label;
}

/// <summary>An earlier task this task may build on; selected means it is in the task's <c>needs</c>.</summary>
[GenViewModel]
public sealed partial class PlanNeedOptionViewModel : ViewModelBase
{
    private readonly Action _changed;

    public PlanNeedOptionViewModel(Guid taskId, int number, string label, bool isSelected, Action changed)
    {
        TaskId = taskId;
        Number = number;
        _label = label;
        _isSelected = isSelected;
        _changed = changed ?? throw new ArgumentNullException(nameof(changed));
    }

    public Guid TaskId { get; }

    public int Number { get; }

    /// <summary>The earlier task's number and title; follows that task's title as it is edited.</summary>
    [GenProp]
    private string _label;

    [GenProp]
    private bool _isSelected;

    partial void OnIsSelectedChanged(bool value) => _changed();
}

/// <summary>
/// One task of the plan view: editable while the plan is a draft (title, prompt, files, needs, profile), then a row
/// that shows its run and offers what the user can do in its state.
/// </summary>
[GenViewModel]
public sealed partial class PlanTaskItemViewModel : ViewModelBase, IPlanTaskNode
{
    private readonly IPlanTaskItemHost _host;
    private PlannedTask _task;
    private bool _suppressCraftStubCallback;

    internal PlanTaskItemViewModel(IPlanTaskItemHost host, PlannedTask task, bool isEditable)
    {
        _host = host ?? throw new ArgumentNullException(nameof(host));
        _task = task ?? throw new ArgumentNullException(nameof(task));
        _title = task.Title ?? string.Empty;
        _prompt = task.Prompt;
        _check = task.Check ?? string.Empty;
        _filesText = string.Join(Environment.NewLine, task.ExpectedFiles ?? Array.Empty<string>());
        _profileName = task.ProfileName;
        _status = task.Status;
        _isEditable = isEditable;
        _isPinned = task.IsPinned;
        _useCraftStub = task.UseCraftStub;
    }

    public Guid Id => _task.Id;
    public string? DraftId => _task.DraftId;
    public Guid? TaskRecordId => _task.TaskRecordId;
    public bool CanRunInParallel => _task.CanRunInParallel;
    public string? ChallengeLevel => _task.ChallengeLevel;
    public bool IsCraftCandidate => _task.IsCraftCandidate;
    public bool IsCraftModeEnabled => _host.IsCraftModeEnabled;
    public bool ShowCraftBadge => IsCraftModeEnabled && IsCraftCandidate;
    public bool CanToggleCraftStub => IsCraftModeEnabled && _host.CanToggleCraftStub(this);
    public bool ShowCraftStubToggle => IsCraftModeEnabled && (CanToggleCraftStub || UseCraftStub);
    public IReadOnlyList<string> Warnings => _task.Warnings ?? Array.Empty<string>();
    public bool HasWarnings => Warnings.Count > 0;
    public IReadOnlyList<string> ActualFiles => _task.ActualFiles ?? Array.Empty<string>();

    /// <summary>A hint only (decision 24): the user picks the profile, nothing switches automatically.</summary>
    public bool SuggestsStrongerProfile => ChallengeLevel is "High" or "Complex";

    /// <summary>The earlier tasks, each selectable as one this task needs.</summary>
    public ObservableCollection<PlanNeedOptionViewModel> Needs { get; } = new();

    public bool HasSelectedNeeds => Needs.Any(n => n.IsSelected);

    /// <summary>One-line summary of the earlier tasks this task builds on (e.g. "After: 1, 2"); empty when none.</summary>
    public string NeedsSummary
    {
        get
        {
            var numbers = Needs.Where(n => n.IsSelected).Select(n => n.Number).ToList();
            return numbers.Count == 0 ? string.Empty : $"After: {string.Join(", ", numbers)}";
        }
    }

    internal void NotifyNeedsChanged()
    {
        OnPropertyChanged(nameof(HasSelectedNeeds));
        OnPropertyChanged(nameof(NeedsSummary));
    }

    [GenProp]
    private int _number;

    [GenProp]
    private string _title;

    [GenProp]
    private string _prompt;

    /// <summary>
    /// What to try once the task is applied (one sentence from the planner, editable). Shown on its card, in its editor
    /// and on Inspection Focus's completion card; never sent to the task's run (<see cref="Core.Plans.PlanTaskPrompt"/>).
    /// </summary>
    [GenProp]
    [AlsoNotify(nameof(HasCheck))]
    [AlsoNotify(nameof(CheckText))]
    private string _check;

    public bool HasCheck => !string.IsNullOrWhiteSpace(Check);

    /// <summary>The check as a card shows it ("Check: …"); empty when there is none.</summary>
    public string CheckText => HasCheck ? $"Check: {Check.Trim()}" : string.Empty;

    string? IPlanTaskNode.Check => HasCheck ? Check.Trim() : null;

    /// <summary>The expected files, one path per line (an estimate; the run finds the real ones).</summary>
    [GenProp]
    [AlsoNotify(nameof(NewFiles))]
    [AlsoNotify(nameof(HasNewFiles))]
    [AlsoNotify(nameof(NewFilesText))]
    private string _filesText;

    /// <summary>The expected files the planner said the task creates, as long as they are still listed.</summary>
    public IReadOnlyList<string> NewFiles
    {
        get
        {
            var expected = ExpectedFiles;
            return (_task.NewFiles ?? Array.Empty<string>()).Where(n => expected.Contains(n, StringComparer.OrdinalIgnoreCase)).ToList();
        }
    }

    public bool HasNewFiles => NewFiles.Count > 0;

    /// <summary>The new files in one line for the task editor, e.g. "New (the task creates them): a.cs, b.cs".</summary>
    public string NewFilesText => HasNewFiles ? $"New (the task creates them): {string.Join(", ", NewFiles.Select(System.IO.Path.GetFileName))}" : string.Empty;

    /// <summary>What a re-plan should change about this task (sent with its id; not saved on the plan).</summary>
    [GenProp]
    [AlsoNotify(nameof(KeptHint))]
    private string _note = string.Empty;

    /// <summary>Kept exactly as it is by a re-plan (restored in code). A task that already ran is always kept.</summary>
    [GenProp]
    [AlsoNotify(nameof(IsKept))]
    [AlsoNotify(nameof(IsKeptByUser))]
    [AlsoNotify(nameof(KeptHint))]
    private bool _isPinned;

    /// <summary>When enabled, this task runs with Craftsman's Stub (scaffold types and wiring; stub the core algorithm).</summary>
    [GenProp]
    [AlsoNotify(nameof(ShowCraftStubToggle))]
    private bool _useCraftStub;

    /// <summary>
    /// The user chose to keep this pending task through a re-plan. Cards show it as a note; a task that ran is always
    /// kept, so saying so would only repeat its status.
    /// </summary>
    public bool IsKeptByUser => IsPinned && !HasRun;

    /// <summary>Whether a re-plan keeps this task: pinned by the user, or already run (then always kept).</summary>
    public bool IsKept
    {
        get => IsPinned || HasRun;
        set
        {
            if (CanChangeKept) IsPinned = value;
        }
    }

    /// <summary>The user decides only for a pending task of a draft; a task that ran is always kept.</summary>
    public bool CanChangeKept => IsEditable && !HasRun;

    private bool HasRun => Status != PlanTaskStatus.Pending;

    /// <summary>
    /// What Keep as is does for this task, shown under it in the task editor. It only matters to a re-plan, which restores
    /// a kept task in code (<see cref="Services.PlanRevision.Apply"/>): its title, prompt, files and profile come back as
    /// they were, while its place and needs follow the new plan. A note on a kept task cannot change it, so that is said.
    /// </summary>
    public string KeptHint
    {
        get
        {
            const string Restores = "a re-plan restores its title, prompt, files and profile exactly; only its place and what it depends on may change";
            bool hasNote = !string.IsNullOrWhiteSpace(Note);
            if (HasRun) return hasNote ? "It already ran, so a re-plan keeps it as is: the note can't change it." : $"It already ran, so {Restores}.";
            if (IsPinned) return hasNote ? "Kept as is, so the note can't change it: untick Keep as is to let the re-plan act on the note." : $"Kept as is: {Restores}.";
            return CanChangeKept ? "A re-plan may rewrite or remove this task. Tick Keep as is to have it restored exactly." : string.Empty;
        }
    }

    /// <summary>The task's own profile; null runs it on the plan's default.</summary>
    [GenProp]
    [AlsoNotify(nameof(ProfileLabel))]
    [AlsoNotify(nameof(ProfileChoice))]
    private string? _profileName;

    /// <summary>The picker's entry for "no profile of its own": the task runs on the plan's default.</summary>
    public const string PlanDefaultProfile = "Plan default";

    /// <summary>The profile as one of <see cref="PlanViewModel.ProfileChoices"/>: its own, or "Plan default".</summary>
    public string ProfileChoice
    {
        get => ProfileLabel;
        set
        {
            if (value == null) return; // a picker clearing its selection while its items change
            ProfileName = value == PlanDefaultProfile ? null : value;
        }
    }

    [GenProp]
    [AlsoNotify(nameof(StatusText))]
    [AlsoNotify(nameof(RanWithoutChanges))]
    [AlsoNotify(nameof(IsActive))]
    [AlsoNotify(nameof(HasSettledRun))]
    [AlsoNotify(nameof(IsKept))]
    [AlsoNotify(nameof(IsKeptByUser))]
    [AlsoNotify(nameof(CanChangeKept))]
    [AlsoNotify(nameof(StatusColorHex))]
    [AlsoNotify(nameof(StatusColorLightHex))]
    [AlsoNotify(nameof(KeptHint))]
    [AlsoNotify(nameof(IsGenerating))]
    [AlsoNotify(nameof(CanStop))]
    [AlsoNotify(nameof(IsStaged))]
    [AlsoNotify(nameof(IsGeneratedNotSettled))]
    [AlsoNotify(nameof(IsPaused))]
    [AlsoNotify(nameof(CanRetry))]
    [AlsoNotify(nameof(CanReopen))]
    [AlsoNotify(nameof(CanToggleCraftStub))]
    [AlsoNotify(nameof(ShowCraftStubToggle))]
    [AlsoNotify(nameof(RunActions))]
    [AlsoNotify(nameof(PrimaryRunAction))]
    [AlsoNotify(nameof(MoreRunActions))]
    [AlsoNotify(nameof(HasMoreRunActions))]
    [AlsoNotify(nameof(HasRunActions))]
    private PlanTaskStatus _status;

    [GenProp]
    [AlsoNotify(nameof(IsReadOnly))]
    [AlsoNotify(nameof(CanChangeKept))]
    [AlsoNotify(nameof(CanToggleCraftStub))]
    [AlsoNotify(nameof(ShowCraftStubToggle))]
    [AlsoNotify(nameof(KeptHint))]
    [AlsoNotify(nameof(DraftActions))]
    private bool _isEditable;

    public bool IsReadOnly => !IsEditable;

    /// <summary>The profile the task runs on, as shown: its own, or the plan's default.</summary>
    public string ProfileLabel => string.IsNullOrWhiteSpace(ProfileName) ? PlanDefaultProfile : ProfileName!;

    /// <summary>Applied, but its changes left new errors: the plan waits (fix them, or Continue on this task or the plan).</summary>
    public bool HoldsPlan => _task.HoldsForErrors;

    /// <summary>
    /// Decision 43: a task it depends on changed after this task used its changes. It may still be applied; Regenerate runs it
    /// again on the current changes, and no task builds on it meanwhile.
    /// </summary>
    public bool IsStale => Core.Plans.PlanRunState.IsStale(_task);

    /// <summary>Why it is stale, one cause per line (each names the task and change); empty when it is not.</summary>
    public IReadOnlyList<string> StaleCauses => IsStale ? _task.StaleReason!.Split('\n') : Array.Empty<string>();

    /// <summary>
    /// Settled as Applied, but its run changed no file (its plan had no targets, or nothing was staged): the plan goes on,
    /// as it would after a real apply, and the row says so instead of a plain "Applied". Read from the saved files;
    /// a task saved before they were recorded (null) shows as Applied.
    /// </summary>
    public bool RanWithoutChanges => Status == PlanTaskStatus.Applied && TaskRecordId != null && _task.ActualFiles is { Count: 0 };

    public const string RanWithoutChangesText = "Done: no changes. Its run changed no file; check that this is expected";

    public string StatusText => HoldsPlan ? "Applied, with new errors: the plan waits (fix them, or Continue)"
        : IsStale ? "Stale: a task it depends on changed after it ran; Regenerate, or apply its changes from its tab anyway"
        : RanWithoutChanges ? RanWithoutChangesText
        : Status switch
    {
        PlanTaskStatus.Pending => "Pending",
        PlanTaskStatus.Generating => "Generating…",
        PlanTaskStatus.Staged => "Staged: its changes are in its tab; apply or discard them",
        PlanTaskStatus.Completed => "Completed: its change set is final and in its tab; apply or discard its changes",
        PlanTaskStatus.Applied => "Applied",
        PlanTaskStatus.Rejected => "Rejected",
        PlanTaskStatus.Failed => "Failed",
        PlanTaskStatus.Cancelled => "Cancelled",
        PlanTaskStatus.Dropped => "Dropped",
        PlanTaskStatus.Paused => "Paused: a task it depends on was rejected or dropped",
        _ => Status.ToString()
    };

    /// <summary>The colour of <see cref="StatusText"/> (applied green, failed red, waiting amber); every view uses it.</summary>
    public string StatusColorHex => PlanColors.StatusText(Status, HoldsPlan, IsStale, RanWithoutChanges);

    /// <summary><see cref="StatusColorHex"/> on a light theme: the same hue, darkened to read on its pale panels.</summary>
    public string StatusColorLightHex => PlanColors.StatusTextOnLight(Status, HoldsPlan, IsStale, RanWithoutChanges);

    /// <summary>The status colour for the active theme, for a shell that knows it (Godot).</summary>
    public string StatusColorHexFor(bool lightTheme) => lightTheme ? StatusColorLightHex : StatusColorHex;

    /// <summary>Generating, staged or completed: its change set is live in a staging session.</summary>
    public bool IsActive => Status == PlanTaskStatus.Generating || IsGeneratedNotSettled;

    /// <summary>It ran and was settled, so its saved change set can be shown read-only.</summary>
    public bool HasSettledRun => TaskRecordId != null && Status is PlanTaskStatus.Applied or PlanTaskStatus.Rejected;

    IReadOnlyList<Guid> IPlanTaskNode.NeedIds => SelectedNeeds;

    public bool IsGenerating => Status == PlanTaskStatus.Generating;

    /// <summary>Generating, and the run is really going on: a task left Generating by a crash, on a plan not running, cannot be stopped.</summary>
    public bool CanStop => IsGenerating && _host.IsRunning(this);
    public bool IsStaged => Status == PlanTaskStatus.Staged;

    /// <summary>Staged or completed: its changes wait to be applied or discarded (Mark applied, Reject task).</summary>
    public bool IsGeneratedNotSettled => Core.Plans.PlanRunState.IsGeneratedNotSettled(Status);
    public bool IsPaused => Status == PlanTaskStatus.Paused;
    public bool CanRetry => Status is PlanTaskStatus.Failed or PlanTaskStatus.Cancelled or PlanTaskStatus.Dropped;

    /// <summary>Rejected after it ran: its changes can be taken up again (the plan refuses while another task is staged).</summary>
    public bool CanReopen => Status == PlanTaskStatus.Rejected && TaskRecordId != null;
    /// <summary>
    /// What the user can do with the task in its run state, in the order shown. The one list every view draws (graph
    /// card and task editor, in both shells): a new state or action is added here only.
    /// </summary>
    public IReadOnlyList<PlanTaskAction> RunActions => HoldsPlan ? (CanContinue ? new[] { new PlanTaskAction("Continue", ContinueCommand) } : Array.Empty<PlanTaskAction>())
        : IsStale ? new[] { new PlanTaskAction("Regenerate", RegenerateCommand, "Run it again on the current changes of the tasks it depends on; its own changes are dropped") }
            .Concat(StatusActions.Where(a => a.Command != RegenerateCommand)).ToList()
        : StatusActions;

    /// <summary>The graph card's button: the first run action, the one the task's state leads to (Complete, Retry…).</summary>
    public PlanTaskAction? PrimaryRunAction => RunActions.FirstOrDefault();

    /// <summary>The graph card's "⋯" menu: the run actions after the first.</summary>
    public IReadOnlyList<PlanTaskAction> MoreRunActions => RunActions.Skip(1).ToList();

    public bool HasMoreRunActions => RunActions.Count > 1;

    public bool HasRunActions => RunActions.Count > 0;

    public const string RegenerateWithoutEarlierChangesLabel = "Regenerate without earlier changes";

    public const string RegenerateWithoutEarlierChangesToolTip =
        "Run it again from the start against the files as they are, without the changes of the tasks it depends on that are not applied yet; its code may clash with them when they are applied";

    private const string RegenerateStagedToolTip =
        "Run it again from the start on the current files: a new change set replaces this one (changes you already applied stay on disk)";

    private IReadOnlyList<PlanTaskAction> StatusActions => Status switch
    {
        PlanTaskStatus.Staged => new[] { CompleteAction, new PlanTaskAction("Mark applied", MarkAppliedCommand), new PlanTaskAction("Regenerate", RegenerateCommand, RegenerateStagedToolTip) }
            .Concat(HasSelectedNeeds ? new[] { new PlanTaskAction(RegenerateWithoutEarlierChangesLabel, RegenerateWithoutEarlierChangesCommand, RegenerateWithoutEarlierChangesToolTip) } : Array.Empty<PlanTaskAction>())
            .Append(new PlanTaskAction("Reject task", RejectTaskCommand)).ToArray(),
        PlanTaskStatus.Completed => new[] { new PlanTaskAction("Mark applied", MarkAppliedCommand), new PlanTaskAction("Reject task", RejectTaskCommand) },
        PlanTaskStatus.Rejected => new[] { new PlanTaskAction("Reopen", ReopenCommand) },
        PlanTaskStatus.Paused => new[] { new PlanTaskAction("Regenerate", RegenerateCommand), new PlanTaskAction("Drop", DropCommand) },
        PlanTaskStatus.Failed or PlanTaskStatus.Cancelled or PlanTaskStatus.Dropped => new[] { new PlanTaskAction("Retry", RetryCommand) },
        PlanTaskStatus.Generating when CanStop => new[] { new PlanTaskAction("Stop", StopCommand) },
        _ => Array.Empty<PlanTaskAction>()
    };

    public const string RunEarlierLabel = "▲ Run earlier";
    public const string RunLaterLabel = "▼ Run later";

    private (bool Editable, string Up, string Down)? _draftActionsKey;
    private IReadOnlyList<PlanTaskAction> _draftActions = Array.Empty<PlanTaskAction>();

    /// <summary>
    /// What the user can do with the task's place in a draft; shown in the task editor. The same list is returned while
    /// nothing it shows changed, so a view does not redraw its buttons (and lose focus) for nothing.
    /// </summary>
    public IReadOnlyList<PlanTaskAction> DraftActions
    {
        get
        {
            var key = DraftActionsKey;
            if (_draftActionsKey != key)
            {
                _draftActionsKey = key;
                _draftActions = !IsEditable
                    ? Array.Empty<PlanTaskAction>()
                    : new[]
                    {
                        new PlanTaskAction(RunEarlierLabel, MoveUpCommand, key.Up),
                        new PlanTaskAction(RunLaterLabel, MoveDownCommand, key.Down),
                        new PlanTaskAction("✕ Remove task", RemoveCommand, "Removes this task from the draft; the tasks that needed it no longer do")
                    };
            }
            return _draftActions;
        }
    }

    private (bool Editable, string Up, string Down) DraftActionsKey => (IsEditable, MoveUpHint, MoveDownHint);

    public bool CanMoveUp => IsEditable && _host.CanMove(this, -1);
    public bool CanMoveDown => IsEditable && _host.CanMove(this, 1);

    /// <summary>What Run earlier does and, when it cannot, why ("Not now: it depends on task 1", "… it is the first task").</summary>
    public string MoveUpHint => MoveHint("Runs this task earlier in the plan", -1);

    /// <summary>What Run later does and, when it cannot, why ("Not now: task 3 depends on this task", "… it is the last task").</summary>
    public string MoveDownHint => MoveHint("Runs this task later in the plan", 1);

    private string MoveHint(string what, int offset) =>
        IsEditable && _host.WhyCannotMove(this, offset) is { } why ? $"{what}.\nNot now: {LowerFirst(why)}." : $"{what}.";

    private static string LowerFirst(string text) => text.Length == 0 ? text : char.ToLowerInvariant(text[0]) + text[1..];

    partial void OnTitleChanged(string value) => _host.OnTaskEdited(this);
    partial void OnPromptChanged(string value) => _host.OnTaskEdited(this);
    partial void OnCheckChanged(string value) => _host.OnTaskEdited(this);
    partial void OnFilesTextChanged(string value) => _host.OnTaskEdited(this);
    partial void OnProfileNameChanged(string? value) => _host.OnTaskEdited(this);
    partial void OnIsPinnedChanged(bool value) => _host.OnTaskEdited(this);
    partial void OnUseCraftStubChanged(bool value)
    {
        if (!_suppressCraftStubCallback) _host.OnCraftStubChanged(this, value);
    }
    partial void OnNoteChanged(string value) => _host.OnNoteChanged();
    partial void OnIsEditableChanged(bool value) => RefreshCommands();

    [GenCommand(nameof(IsEditable), Name = "RemoveCommand")]
    public void Remove() => _host.Remove(this);

    [GenCommand(nameof(CanMoveUp), Name = "MoveUpCommand")]
    public void MoveUp() => _host.Move(this, -1);

    [GenCommand(nameof(CanMoveDown), Name = "MoveDownCommand")]
    public void MoveDown() => _host.Move(this, 1);

    [GenCommand(nameof(CanRetry), Name = "RetryCommand")]
    public Task RetryAsync() => _host.RetryAsync(this);

    private PlanTaskAction CompleteAction => new("Complete", CompleteCommand, "The change set is final; you can go on applying it");

    /// <summary>Declares the change set final (decision 42); applying goes on and the task settles as before.</summary>
    [GenCommand(nameof(IsStaged), Name = "CompleteCommand")]
    public Task CompleteAsync() => _host.CompleteAsync(this);

    [GenCommand(nameof(IsGeneratedNotSettled), Name = "MarkAppliedCommand")]
    public Task MarkAppliedAsync() => _host.SettleAsync(this, applied: true);

    /// <summary>Rejects every change of the task not applied yet; the plan asks first.</summary>
    [GenCommand(nameof(IsGeneratedNotSettled), Name = "RejectTaskCommand")]
    public Task RejectTaskAsync() => _host.RejectTaskAsync(this);

    [GenCommand(nameof(CanReopen), Name = "ReopenCommand")]
    public Task ReopenAsync() => _host.ReopenAsync(this);

    public bool CanRegenerate => IsPaused || IsStale || IsStaged;

    /// <summary>
    /// A paused task runs again against the original files; a stale one on the current changes of the tasks it depends on; a
    /// staged one from the start on the current files, its change set made anew.
    /// </summary>
    [GenCommand(nameof(CanRegenerate), Name = "RegenerateCommand")]
    public Task RegenerateAsync() => IsStale || IsStaged ? _host.RegenerateRunAsync(this) : _host.ResolvePausedAsync(this, regenerate: true);

    /// <summary>A staged or stale task that needs other tasks: it can run again without their changes not on disk yet.</summary>
    public bool CanRegenerateWithoutEarlierChanges => (IsStaged || IsStale) && HasSelectedNeeds;

    [GenCommand(nameof(CanRegenerateWithoutEarlierChanges), Name = "RegenerateWithoutEarlierChangesCommand")]
    public Task RegenerateWithoutEarlierChangesAsync() => _host.RegenerateRunAsync(this, withoutEarlierChanges: true);

    [GenCommand(nameof(IsPaused), Name = "DropCommand")]
    public Task DropAsync() => _host.ResolvePausedAsync(this, regenerate: false);

    /// <summary>Goes on past the new errors this task left and runs the next task (the same as Continue on the plan).</summary>
    public bool CanContinue => HoldsPlan && !_host.IsCheckingForErrors;

    [GenCommand(nameof(CanContinue), Name = "ContinueCommand")]
    public Task ContinueAsync() => _host.ContinuePastErrorsAsync(this);

    [GenCommand(nameof(CanStop), Name = "StopCommand")]
    public void Stop() => _host.CancelRunningTask(this);

    /// <summary>Takes the run's view of the task (status, files, history record) without touching the user's text.</summary>
    internal void ApplyRun(PlannedTask task)
    {
        _task = _task with
        {
            Status = task.Status, ActualFiles = task.ActualFiles, TaskRecordId = task.TaskRecordId, Warnings = task.Warnings,
            HoldsForErrors = task.HoldsForErrors, StaleReason = task.StaleReason, UseCraftStub = task.UseCraftStub
        };
        _suppressCraftStubCallback = true;
        try
        {
            UseCraftStub = task.UseCraftStub;
        }
        finally
        {
            _suppressCraftStubCallback = false;
        }
        Status = task.Status;
        OnPropertyChanged(nameof(HoldsPlan));
        OnPropertyChanged(nameof(IsStale));
        OnPropertyChanged(nameof(RanWithoutChanges));
        OnPropertyChanged(nameof(StaleCauses));
        OnPropertyChanged(nameof(RunActions)); // a hold changes the actions while the status stays Applied
        OnPropertyChanged(nameof(PrimaryRunAction));
        OnPropertyChanged(nameof(MoreRunActions));
        OnPropertyChanged(nameof(HasMoreRunActions));
        OnPropertyChanged(nameof(HasRunActions));
        OnPropertyChanged(nameof(StatusColorHex));
        OnPropertyChanged(nameof(StatusColorLightHex));
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(ActualFiles));
        OnPropertyChanged(nameof(TaskRecordId));
        OnPropertyChanged(nameof(HasSettledRun));
        OnPropertyChanged(nameof(Warnings));
        OnPropertyChanged(nameof(HasWarnings));
        OnPropertyChanged(nameof(CanToggleCraftStub));
        OnPropertyChanged(nameof(ShowCraftStubToggle));
        RefreshCommands();
    }

    internal void RefreshCraftMode()
    {
        OnPropertyChanged(nameof(IsCraftModeEnabled));
        OnPropertyChanged(nameof(ShowCraftBadge));
        OnPropertyChanged(nameof(CanToggleCraftStub));
        OnPropertyChanged(nameof(ShowCraftStubToggle));
    }

    internal void RefreshCommands()
    {
        OnPropertyChanged(nameof(CanMoveUp));
        OnPropertyChanged(nameof(CanMoveDown));
        OnPropertyChanged(nameof(MoveUpHint));
        OnPropertyChanged(nameof(MoveDownHint));
        if (_draftActionsKey != DraftActionsKey) OnPropertyChanged(nameof(DraftActions));
        RaiseCommandStates();
    }

    /// <summary>The ids of the selected earlier tasks.</summary>
    internal IReadOnlyList<Guid> SelectedNeeds => Needs.Where(n => n.IsSelected).Select(n => n.TaskId).ToList();

    internal IReadOnlyList<string> ExpectedFiles =>
        FilesText.Split('\n').Select(f => f.Trim()).Where(f => f.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    internal PlannedTask ToPlannedTask(int order) => _task with
    {
        Order = order,
        Title = Title.Trim(),
        Prompt = Prompt.Trim(),
        Check = HasCheck ? Check.Trim() : null,
        ExpectedFiles = ExpectedFiles,
        NewFiles = NewFiles is { Count: > 0 } created ? created : null,
        DependsOn = SelectedNeeds,
        ProfileName = string.IsNullOrWhiteSpace(ProfileName) ? null : ProfileName,
        IsPinned = IsPinned,
        UseCraftStub = UseCraftStub
    };
}
