using System.ComponentModel;
using System.Windows.Input;
using WonderBuild.Core.Attributes;
using WonderBuild.Presentation.Staging.Services;

namespace WonderBuild.Presentation.Staging.ViewModels.Components;

[GenViewModel]
public sealed partial class InspectionFocusModalViewModel : ViewModelBase, IInspectionFocusModal, IDisposable
{
    private readonly IStagingAreaCoordinator _coordinator;
    private readonly IUiDispatcher _dispatcher;
    private readonly IDiagnosticsLogSink? _logSink;
    private AlternativeVertex? _currentParentAlternative;
    private IReadOnlyList<IMutationVertexProjection>? _currentReadOnlyQueue;
    private bool _isDisposed;

    [GenProp]
    private bool _isFocusModeActive;

    partial void OnIsFocusModeActiveChanged(bool value)
    {
        NotifyFocusCommandsCanExecuteChanged();
    }

    [GenProp]
    private bool _isAllDone;

    /// <summary>The completion card's title: the task (of how many) done, the plan done, or every change applied.</summary>
    [GenProp]
    private string _allDoneText = AllChangesAppliedText;

    public const string AllChangesAppliedText = "✓ Every change is applied";
    public const string AllChangesHandledText = "✓ Every change is handled";

    /// <summary>What happened to the task's changes: "5 applied · 1 rejected · 3 files".</summary>
    [GenProp]
    private string _allDoneSummary = string.Empty;

    /// <summary>The plan's next task to work on ("Next: 3. Use it"); empty without a plan or once it is done.</summary>
    [GenProp]
    [AlsoNotify(nameof(HasAllDoneNext))]
    [AlsoNotify(nameof(AllDoneContinueText))]
    private string _allDoneNextText = string.Empty;

    /// <summary>The last open task of the plan is done: every task of the plan is.</summary>
    [GenProp]
    private bool _isPlanDone;

    public bool HasAllDoneNext => AllDoneNextText.Length > 0;

    /// <summary>The done plan task's check: what to try now that its changes are applied; empty when it has none.</summary>
    [GenProp]
    [AlsoNotify(nameof(HasAllDoneCheck))]
    private string _allDoneCheckText = string.Empty;

    public bool HasAllDoneCheck => AllDoneCheckText.Length > 0;

    /// <summary>
    /// The completion card's Continue button: the next open change (the next task's, once staged), else the next task's
    /// editor to run it.
    /// </summary>
    public string AllDoneContinueText => _allDoneNextTask is { } next ? $"Continue with Task {next.Number}  (Ctrl+Space)" : string.Empty;

    /// <summary>The plan task Continue (Ctrl+Space) opens from the completion card.</summary>
    private IPlanTaskNode? _allDoneNextTask;

    partial void OnIsAllDoneChanged(bool value) => NotifyFocusCommandsCanExecuteChanged();

    /// <summary>Before/After: the anchor beside the new code, as a diff; kept across changes.</summary>
    [GenProp]
    private bool _isBeforeShown;

    private InspectionFocusViewModel? _inspectionFocusMutation;
    object? IInspectionFocusModal.InspectionFocusMutation => InspectionFocusMutation;
    public InspectionFocusViewModel? InspectionFocusMutation
    {
        get => _inspectionFocusMutation;
        set
        {
            if (_inspectionFocusMutation != null)
            {
                _inspectionFocusMutation.PropertyChanged -= OnInspectionFocusPropertyChanged;
            }

            if (SetProperty(ref _inspectionFocusMutation, value))
            {
                if (_inspectionFocusMutation != null)
                {
                    _inspectionFocusMutation.PropertyChanged += OnInspectionFocusPropertyChanged;
                }
                NotifyFocusCommandsCanExecuteChanged();
            }
        }
    }

    public bool CanNavigatePrevious => IsFocusModeActive && GetActiveQueueIndex() > 0;
    public bool CanNavigateNext
    {
        get
        {
            if (!IsFocusModeActive) return false;
            var queue = GetCurrentContextQueue();
            int index = GetActiveQueueIndex();
            return index >= 0 && index < queue.Count - 1;
        }
    }

    public InspectionFocusModalViewModel(
        IStagingAreaCoordinator coordinator,
        IUiDispatcher dispatcher,
        IDiagnosticsLogSink? logSink = null)
    {
        _coordinator = coordinator ?? throw new ArgumentNullException(nameof(coordinator));
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _logSink = logSink;

        IsAllDone = false;
        ToggleResumeStepCommand = new RelayCommand<int>(
            step => InspectionFocusMutation?.Vertex.ToggleResumeStepCommand?.Execute(step),
            step => IsFocusModeActive && InspectionFocusMutation?.Vertex.CanToggleResumeStep(step) == true);

        _coordinator.OnMutationQueueStateChanged += OnQueueStateChanged;
        _coordinator.ItemStateChanged += OnWorkflowItemStateChanged;
        _coordinator.ArmedItemChanged += OnWorkflowArmedItemChanged;
        _coordinator.SessionStateChanged += OnSessionStateChanged;
        if (_coordinator is INotifyPropertyChanged notifying) notifying.PropertyChanged += OnCoordinatorPropertyChanged;
    }

    public void EnterFocusModeFor(IMutationVertexProjection mutation)
    {
        if (mutation is MutationVertex vertex)
        {
            EnterFocusModeFor(vertex);
        }
    }

    public void EnterFocusModeFor(MutationVertex vertex)
    {
        ArgumentNullException.ThrowIfNull(vertex);

        if (!vertex.IsLoaded && vertex.State != MutationState.Error)
        {
            _logSink?.AppendLog($"[{DateTime.Now:HH:mm:ss}] [WARN] Mutation '{vertex.TargetSymbol}' is still synthesizing. Focus View unavailable until loaded.");
            return;
        }

        CancelAllDone();

        var graph = _coordinator.FindChangeSetGraphFor(vertex) as StagingGraph
            ?? (_coordinator.ChangeSetGraph as StagingGraph);
        var rootVertex = graph?.Vertices.OfType<ChangeSetRootVertex>().FirstOrDefault();
        string archDesc = rootVertex?.ArchitecturalNotes ?? "No high-level architectural overview provided.";

        string altDesc = "Primary Execution Branch";
        _currentParentAlternative = null;
        if (graph != null)
        {
            _currentParentAlternative = graph.Vertices.OfType<AlternativeVertex>()
                .FirstOrDefault(a => a.MutationVertices.Contains(vertex));

            if (_currentParentAlternative != null)
            {
                altDesc = $"{_currentParentAlternative.Title}: {_currentParentAlternative.Description}";
            }
        }

        if (vertex.IsReadOnly && graph != null)
        {
            var roList = graph.Vertices.OfType<MutationVertex>()
                .Where(m => m.IsLoaded && m.IsBranchActive)
                .Cast<IMutationVertexProjection>()
                .ToList();
            if (!roList.Any(m => ReferenceEquals(m, vertex)))
            {
                roList.Add(vertex);
            }
            _currentReadOnlyQueue = roList;
        }
        else
        {
            _currentReadOnlyQueue = null;
        }

        // Where the change sits: its plan task (when a plan is shown) and its place among the changes Prev/Next walk.
        var queue = GetCurrentContextQueue();
        int changeIndex = ApplyCursor.IndexOf(queue, vertex.Id);
        var planTask = _coordinator.PlanTaskOf(vertex);
        var (positionText, positionToolTip) = InspectionFocusViewModel.FormatPosition(
            planTask?.Task.Number ?? 0, planTask?.TaskCount ?? 0, planTask?.Task.Title,
            changeIndex + 1, changeIndex < 0 ? 0 : queue.Count);

        InspectionFocusMutation?.Dispose();
        CopyCodeHint = null;
        InspectionFocusMutation = new InspectionFocusViewModel(vertex, archDesc, altDesc)
        {
            PositionText = positionText,
            PositionToolTip = positionToolTip,
            PlanTaskTitle = planTask is { } t ? $"{t.Task.Number}. {t.Task.Title}" : string.Empty
        };
        OnPropertyChanged(nameof(CanCopyCode));
        RefreshNextUp();
        IsFocusModeActive = true;
        _ = ReadReplacedTextAsync(vertex);
    }

    /// <summary>
    /// Before/After before Arm &amp; Locate: a change not yet in the editor has no old code of its own, so the editor is
    /// asked for it quietly (nothing moves there). Not for an applied change: its file already holds the new code.
    /// </summary>
    private async Task ReadReplacedTextAsync(MutationVertex vertex)
    {
        if (vertex.ReplacedText != null || vertex.State == MutationState.Applied || vertex.IsMarkedDone) return;
        if (vertex.IsManual || vertex.Action is MutationAction.InsertBefore or MutationAction.CreateFile or MutationAction.DeleteFile) return;

        string? text;
        try
        {
            text = await _coordinator.ReadReplacedTextAsync(vertex);
        }
        catch (Exception ex)
        {
            Serilog.Log.Debug(ex, "[InspectionFocus] Reading the replaced code of '{Id}' failed", vertex.Id);
            return;
        }
        if (string.IsNullOrEmpty(text)) return;

        _dispatcher.Invoke(() =>
        {
            // Arm & Locate may have answered first, with the code it found itself; an apply may have landed meanwhile.
            if (vertex.ReplacedText == null && vertex.State != MutationState.Applied) vertex.ReplacedText = text;
        });
    }

    [GenCommand]
    public void ExitFocusMode()
    {
        CancelAllDone();
        IsFocusModeActive = false;
        _currentParentAlternative = null;
        _currentReadOnlyQueue = null;
        InspectionFocusMutation?.Dispose();
        InspectionFocusMutation = null;
        CopyCodeHint = null;
        OnPropertyChanged(nameof(CanCopyCode));
    }

    private void CancelAllDone()
    {
        _allDoneCts?.Cancel();
        _allDoneCts?.Dispose();
        _allDoneCts = null;
        IsAllDone = false;
    }

    private CancellationTokenSource? _allDoneCts;

    /// <summary>How long the completion card stays before Inspection Focus closes by itself.</summary>
    public TimeSpan AllDoneAutoClose { get; set; } = TimeSpan.FromSeconds(3);

    /// <summary>The same with a plan's next task on the card: longer, so Continue (Ctrl+Space) can be reached.</summary>
    public TimeSpan AllDoneAutoCloseWithNext { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// The task's last change is handled: the completion card shows what happened and what comes next. Inspection Focus
    /// closes by itself after <see cref="AllDoneAutoClose"/> (<see cref="AllDoneAutoCloseWithNext"/> when a plan task
    /// comes next), or sooner with Close (Esc); Continue (Ctrl+Space) moves on.
    /// </summary>
    public void AllIsDone()
    {
        CancelAllDone();
        BuildAllDone();
        IsAllDone = true;

        // A next task keeps the card longer.
        var delay = HasAllDoneNext ? AllDoneAutoCloseWithNext : AllDoneAutoClose;
        var cts = _allDoneCts = new CancellationTokenSource();
        var token = cts.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(delay, token);
                _dispatcher.Invoke(() =>
                {
                    if (!token.IsCancellationRequested && IsAllDone) ExitFocusMode();
                });
            }
            catch (OperationCanceledException)
            {
            }
        });
    }

    [GenCommand(nameof(CanExecuteLocateAndCopy))]
    public async Task ExecuteLocateAndCopyAsync()
    {
        if (InspectionFocusMutation == null) return;

        var vertex = InspectionFocusMutation.Vertex;
        if (!vertex.CanArm) return;

        await _coordinator.ArmMutationAsync(vertex.ScopedId);
    }

    [GenCommand(nameof(CanExecuteDirectApply), Name = "DirectApplyCommand")]
    public async Task ExecuteDirectApplyAsync()
    {
        if (InspectionFocusMutation == null) return;

        var vertex = InspectionFocusMutation.Vertex;
        if (!vertex.CanDirectApply) return;

        await _coordinator.DirectApplyMutationAsync(vertex.ScopedId);
    }

    ICommand IInspectionFocusModal.DirectApplyAndShowCommand => DirectApplyAndShowCommand;

    /// <summary>Apply &amp; see: the direct apply, then the editor brought forward on the applied code (one click only: never past the hold).</summary>
    [GenCommand(nameof(CanExecuteDirectApplyAndShow), Name = "DirectApplyAndShowCommand")]
    public async Task ExecuteDirectApplyAndShowAsync()
    {
        if (InspectionFocusMutation == null) return;

        var vertex = InspectionFocusMutation.Vertex;
        if (!vertex.CanDirectApply || vertex.RequiresHoldToApply) return;

        await _coordinator.DirectApplyAndShowAsync(vertex.ScopedId);
    }

    ICommand IInspectionFocusModal.ShowLastAppliedCommand => ShowLastAppliedCommand;

    /// <summary>The symbol of the change a direct apply wrote last, or null: what Show last applied shows.</summary>
    public string? LastAppliedSymbol => _coordinator.LastDirectApplied?.TargetSymbol;

    /// <summary>Brings the editor forward on the change a direct apply wrote last; open or closed Inspect alike.</summary>
    [GenCommand(nameof(CanExecuteShowLastApplied), Name = "ShowLastAppliedCommand")]
    public Task ExecuteShowLastAppliedAsync() => _coordinator.ShowLastAppliedInEditorAsync();

    ICommand IInspectionFocusModal.ReArmCommand => ReArmCommand;

    [GenCommand(nameof(CanExecuteReArm), Name = "ReArmCommand")]
    public async Task ExecuteReArmAsync()
    {
        if (InspectionFocusMutation == null) return;

        var vertex = InspectionFocusMutation.Vertex;
        if (!vertex.CanReArm) return;

        bool armed = await _coordinator.ArmMutationAsync(vertex.ScopedId);
        if (!armed)
        {
            _logSink?.AppendLog($"[{DateTime.Now:HH:mm:ss}] [WARN] Could not re-arm mutation '{vertex.TargetSymbol}'.");
        }
    }

    ICommand IInspectionFocusModal.ReDirectApplyCommand => ReDirectApplyCommand;

    [GenCommand(nameof(CanExecuteReDirectApply), Name = "ReDirectApplyCommand")]
    public async Task ExecuteReDirectApplyAsync()
    {
        if (InspectionFocusMutation == null) return;

        var vertex = InspectionFocusMutation.Vertex;
        if (!vertex.CanReDirectApply) return;

        await _coordinator.DirectApplyMutationAsync(vertex.ScopedId);
    }

    public ICommand ToggleResumeStepCommand { get; }

    [GenCommand(nameof(CanExecuteDisarm))]
    public async Task ExecuteDisarmAsync()
    {
        if (InspectionFocusMutation == null) return;
        await _coordinator.DisarmMutationAsync();
    }

    [GenCommand(nameof(CanExecuteMarkDone))]
    public async Task ExecuteMarkDoneAsync()
    {
        if (InspectionFocusMutation == null) return;
        var targetId = InspectionFocusMutation.Vertex.ScopedId;
        await _coordinator.MarkDoneMutationAsync(targetId);
    }

    ICommand IInspectionFocusModal.AskAboutThisCommand => AskAboutThisCommand;

    /// <summary>Copies the task's whole notes (Context shows at most 15 lines).</summary>
    [GenCommand(Name = "CopyArchitectureDescriptionCommand")]
    public Task CopyArchitectureDescriptionAsync() =>
        _coordinator.CopyTextAsync(InspectionFocusMutation?.ArchitectureDescription ?? string.Empty);

    /// <summary>Quick Ask about the change shown.</summary>
    [GenCommand(nameof(CanAskAboutThis), Name = "AskAboutThisCommand")]
    public void AskAboutThis()
    {
        if (InspectionFocusMutation != null) _coordinator.RequestQuickAsk(InspectionFocusMutation.Vertex.ScopedId);
    }

    private bool CanAskAboutThis() =>
        IsFocusModeActive && InspectionFocusMutation != null && !InspectionFocusMutation.Vertex.IsReadOnly;

    [GenCommand(nameof(CanExecuteDiscard))]
    public async Task ExecuteDiscardAsync()
    {
        if (InspectionFocusMutation == null) return;
        var targetId = InspectionFocusMutation.Vertex.ScopedId;
        await _coordinator.DiscardMutationAsync(targetId);
    }

    [GenCommand(nameof(CanExecuteLocateAgain))]
    public async Task ExecuteLocateAgainAsync()
    {
        if (InspectionFocusMutation == null) return;
        await _coordinator.LocateAgainMutationAsync();
    }

    ICommand IInspectionFocusModal.PeekInEditorCommand => PeekInEditorCommand;

    [GenCommand(nameof(CanExecutePeekInEditor), Name = "PeekInEditorCommand")]
    public async Task ExecutePeekInEditorAsync()
    {
        if (InspectionFocusMutation == null) return;
        await _coordinator.PeekInEditorAsync(InspectionFocusMutation.Vertex);
    }

    [GenCommand(nameof(CanExecuteRetry))]
    public async Task ExecuteRetryAsync()
    {
        if (InspectionFocusMutation == null) return;
        await _coordinator.RetryMutationAsync(InspectionFocusMutation.Vertex.ScopedId);
    }

    [GenCommand(nameof(CanExecuteDiscard), Name = "SkipMutationCommand")]
    public void ExecuteSkipMutation()
    {
        if (DiscardCommand.CanExecute(null))
        {
            DiscardCommand.Execute(null);
        }
    }

    /// <summary>Copies the change's new code (C): to paste it by hand where the editor could not place it, then Mark Done.</summary>
    [GenCommand(nameof(CanExecuteCopyCode), Name = "CopyCodeCommand")]
    public async Task CopyCodeAsync()
    {
        var shown = InspectionFocusMutation;
        string? code = shown?.Vertex.ReplacementCode;
        if (string.IsNullOrEmpty(code)) return;
        await _coordinator.CopyTextAsync(code);
        // Not when the user moved to another change or left meanwhile: the hint is about this one.
        if (ReferenceEquals(InspectionFocusMutation, shown)) CopyCodeHint = shown!.IsManual ? StepsCopiedHint : CopiedHint;
    }

    /// <summary>The hint after Copy code. Mark Done is M in Inspection Focus (Ctrl+Enter marks an armed change outside it).</summary>
    public const string CopiedHint = "Copied: paste it where it goes, then Mark Done (M).";

    public const string StepsCopiedHint = "Steps copied. Mark Done (M) once you have done them.";

    /// <summary>
    /// Whether the shown change has code to copy: what the button's visibility follows, as the command's CanExecute is
    /// also false while a copy runs and the button would flicker out.
    /// </summary>
    public bool CanCopyCode =>
        IsFocusModeActive && InspectionFocusMutation != null
        && InspectionFocusMutation.Vertex.Action != MutationAction.DeleteFile
        && !string.IsNullOrEmpty(InspectionFocusMutation.Vertex.ReplacementCode);

    private bool CanExecuteCopyCode() => CanCopyCode;

    /// <summary>What Copy code did, shown beside it until another change is shown.</summary>
    [GenProp]
    private string? _copyCodeHint;

    /// <summary>Before/After (B): shows the anchor beside the new code as a diff, or hides it.</summary>
    [GenCommand(nameof(CanToggleBefore), Name = "ToggleBeforeCommand")]
    public void ToggleBefore() => IsBeforeShown = !IsBeforeShown;

    private bool CanToggleBefore() => IsFocusModeActive && InspectionFocusMutation is { OffersBeforeAfter: true };

    private void BuildAllDone()
    {
        var queue = GetCurrentContextQueue();
        int done = queue.Count(m => m.State == MutationState.Applied);
        int byHand = queue.Count(m => m.State == MutationState.Applied && m.Action.IsManual());
        int rejected = queue.Count(m => m.IsRejected);
        int skipped = queue.Count(m => m.State == MutationState.Skipped && !m.IsRejected);
        int failed = queue.Count(m => m.State is MutationState.Error or MutationState.Conflict && !m.IsRejected);
        int files = queue.Where(m => m.State == MutationState.Applied && !m.Action.IsManual()).Select(m => m.FilePath).Distinct(StringComparer.OrdinalIgnoreCase).Count();
        AllDoneSummary = string.Join(" · ", new[]
        {
            Count(done - byHand, "applied"), Count(byHand, "done by hand"), Count(rejected, "rejected"), Count(skipped, "skipped"), Count(failed, "failed"),
            files > 0 ? (files == 1 ? "1 file" : $"{files} files") : null
        }.Where(part => part != null));

        bool allApplied = done == queue.Count && queue.Count > 0;
        if (InspectionFocusMutation is not { } shown || _coordinator.PlanTaskOf(shown.Vertex) is not { } task)
        {
            (AllDoneText, _allDoneNextTask, IsPlanDone) = (allApplied ? AllChangesAppliedText : AllChangesHandledText, null, false);
            AllDoneNextText = string.Empty;
            AllDoneCheckText = string.Empty;
            return;
        }

        (AllDoneText, _allDoneNextTask, IsPlanDone) = DescribePlanStep(task.Task, task.TaskCount, _coordinator.PlanTaskNodes);
        AllDoneNextText = _allDoneNextTask is { } next ? $"Next: {next.Number}. {next.Title}" : string.Empty;
        AllDoneCheckText = CheckTextOf(task.Task);

        static string? Count(int n, string what) => n > 0 ? $"{n} {what}" : null;
    }

    /// <summary>The completion card's line for the done task's check ("Check: …"); empty when it has none.</summary>
    public static string CheckTextOf(IPlanTaskNode done) =>
        string.IsNullOrWhiteSpace(done.Check) ? string.Empty : $"Check: {done.Check.Trim()}";

    /// <summary>
    /// The completion card for a plan task: "Task n/c done" with the next open task (the next by number, else an earlier
    /// one still open), or "Plan done" when no other task is open.
    /// </summary>
    public static (string Title, IPlanTaskNode? Next, bool PlanDone) DescribePlanStep(
        IPlanTaskNode done, int taskCount, IReadOnlyList<IPlanTaskNode> tasks)
    {
        var open = tasks.Where(t => t.Id != done.Id && !t.HasSettledRun).OrderBy(t => t.Number).ToList();
        if (open.Count == 0)
            return (taskCount == 1 ? "✓ Plan done" : $"✓ Plan done · all {taskCount} tasks", null, true);

        var next = open.FirstOrDefault(t => t.Number > done.Number) ?? open[0];
        return ($"✓ Task {done.Number}/{taskCount} done", next, false);
    }

    /// <summary>
    /// The change after the one shown, in the order Prev/Next walk and the Arm Chain arms: the first open one after it,
    /// wrapping around (none when it is the last open one).
    /// </summary>
    private void RefreshNextUp()
    {
        if (InspectionFocusMutation is not { } shown) return;
        if (shown.IsReadOnly)
        {
            shown.NextUpText = string.Empty;
            return;
        }

        var queue = GetCurrentContextQueue();
        var next = ApplyCursor.Next(queue, ApplyCursor.IndexOf(queue, shown.Vertex.Id));
        shown.NextUpText = next == null || ReferenceEquals(next, shown.Vertex)
            ? "Last open change"
            : $"Next: {next.TargetSymbol} · {next.Lane.Name}";
    }

    [GenCommand(nameof(CanNavigatePrevious))]
    public void NavigatePrevious()
    {
        int currentIndex = GetActiveQueueIndex();
        if (currentIndex <= 0) return;

        var queue = GetCurrentContextQueue();
        var prevTarget = queue[currentIndex - 1];
        EnterFocusModeFor(prevTarget);
    }

    [GenCommand(nameof(CanNavigateNext))]
    public void NavigateNext()
    {
        int currentIndex = GetActiveQueueIndex();
        var queue = GetCurrentContextQueue();
        if (currentIndex < 0 || currentIndex >= queue.Count - 1) return;

        var nextTarget = queue[currentIndex + 1];
        EnterFocusModeFor(nextTarget);
    }

    public void AdvanceFocusModeNext(string completedMutationId)
    {
        var queue = GetCurrentContextQueue();

        if (GetParentAlternative() is { IsDone: true } parentAlt)
        {
            _logSink?.AppendLog($"[{DateTime.Now:HH:mm:ss}] All mutations for '{parentAlt.Title}' have been applied! Focused View closed.");
            AllIsDone();
            return;
        }

        // The task's next change when this list holds it: the one the Arm Chain arms, so what is shown is what is armed.
        var nextTarget = _coordinator.NextToApply is MutationVertex shared && ApplyCursor.IsOpen(shared)
                         && !string.Equals(shared.Id, completedMutationId, StringComparison.OrdinalIgnoreCase) && queue.Contains(shared)
            ? shared
            : ApplyCursor.Next(queue, ApplyCursor.IndexOf(queue, completedMutationId));

        if (nextTarget != null)
        {
            EnterFocusModeFor(nextTarget);
        }
        else
        {
            _logSink?.AppendLog($"[{DateTime.Now:HH:mm:ss}] All staged mutations have been applied! Focused View closed.");
            AllIsDone();
        }
    }

    [GenCommand(nameof(CanFocusFirstMutation), Name = "FocusFirstMutationCommand")]
    public async Task FocusFirstAvailableMutationAsync()
    {
        // Continue from the completion card: on to an open change (a staged task's), else open the next task to run it.
        // With no change open, the first focusable one is a handled one, such as the finished task's own.
        var nextTask = IsAllDone ? _allDoneNextTask : null;
        if (IsAllDone)
        {
            ExitFocusMode();
        }

        var target = await _coordinator.PrepareFirstAvailableMutationAsync();
        if (nextTask != null && (target == null || !ApplyCursor.IsOpen(target)))
        {
            _coordinator.OpenPlanTask(nextTask);
        }
        else if (target != null)
        {
            _dispatcher.Invoke(() => EnterFocusModeFor(target));
        }
        else
        {
            _logSink?.AppendLog($"[{DateTime.Now:HH:mm:ss}] [WARN] Cannot enter focus view: no loaded mutations available yet.");
        }
    }

    public bool CanFocusFirstMutation() =>
        (IsAllDone && _allDoneNextTask != null) || _coordinator?.CanFocusFirstMutation() == true;

    private bool CanExecuteLocateAndCopy() =>
        IsFocusModeActive && InspectionFocusMutation != null && InspectionFocusMutation.Vertex.CanArm;

    private bool CanExecuteDirectApply() =>
        IsFocusModeActive && InspectionFocusMutation != null && InspectionFocusMutation.Vertex.CanDirectApply;

    private bool CanExecuteDirectApplyAndShow() =>
        CanExecuteDirectApply() && !InspectionFocusMutation!.Vertex.RequiresHoldToApply;

    private bool CanExecuteShowLastApplied() => _coordinator.LastDirectApplied != null;

    private bool CanExecuteReArm() =>
        IsFocusModeActive && InspectionFocusMutation != null && InspectionFocusMutation.Vertex.CanReArm;

    private bool CanExecuteReDirectApply() =>
        IsFocusModeActive && InspectionFocusMutation != null && InspectionFocusMutation.Vertex.CanReDirectApply;

    private bool CanExecuteDisarm() =>
        IsFocusModeActive &&
        InspectionFocusMutation != null &&
        (_coordinator.CurrentlyArmedItem?.Id.Equals(InspectionFocusMutation.Vertex.ScopedId) == true ||
         InspectionFocusMutation.Vertex.State is MutationState.Active or MutationState.Copied);

    private bool CanExecuteMarkDone() =>
        IsFocusModeActive &&
        InspectionFocusMutation != null &&
        InspectionFocusMutation.Vertex.CanMarkDone;

    private bool CanExecuteDiscard() =>
        IsFocusModeActive &&
        InspectionFocusMutation != null &&
        !InspectionFocusMutation.Vertex.IsReadOnly &&
        !InspectionFocusMutation.Vertex.IsApplied &&
        InspectionFocusMutation.Vertex.State != MutationState.Skipped;

    private bool CanExecuteLocateAgain() =>
        IsFocusModeActive &&
        InspectionFocusMutation != null &&
        _coordinator.CurrentlyArmedItem?.Id.Equals(InspectionFocusMutation.Vertex.ScopedId) == true;

    private bool CanExecutePeekInEditor() =>
        IsFocusModeActive &&
        InspectionFocusMutation is { IsManual: false } &&
        !string.IsNullOrWhiteSpace(InspectionFocusMutation.FilePath);

    private bool CanExecuteRetry() =>
        IsFocusModeActive &&
        InspectionFocusMutation != null &&
        InspectionFocusMutation.Vertex.CanRetry;

    private int GetActiveQueueIndex()
    {
        if (InspectionFocusMutation == null) return -1;
        var queue = GetCurrentContextQueue();
        var targetId = InspectionFocusMutation.Vertex.Id;

        for (int i = 0; i < queue.Count; i++)
        {
            if (string.Equals(queue[i].Id, targetId, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }
        return -1;
    }

    private AlternativeVertex? GetParentAlternative() => _currentParentAlternative;

    private IReadOnlyList<IMutationVertexProjection> GetCurrentContextQueue()
    {
        var parentAlt = GetParentAlternative();
        return parentAlt != null
            ? parentAlt.MutationVertices
            : _currentReadOnlyQueue ?? _coordinator.OrderedMutationQueue;
    }

    private void OnQueueStateChanged()
    {
        _dispatcher.Invoke(() =>
        {
            if (IsFocusModeActive && !IsAllDone && InspectionFocusMutation != null &&
                !InspectionFocusMutation.Vertex.IsReadOnly &&
                (InspectionFocusMutation.Vertex.State is MutationState.Applied or MutationState.Skipped ||
                 InspectionFocusMutation.Vertex.IsRejected))
            {
                AdvanceFocusModeNext(InspectionFocusMutation.Vertex.Id);
            }
            RefreshNextUp();
            NotifyFocusCommandsCanExecuteChanged();
        });
    }

    private void OnSessionStateChanged(IStagingRunTarget session) =>
        _dispatcher.Invoke(NotifyFocusCommandsCanExecuteChanged);

    private void OnCoordinatorPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(IStagingAreaCoordinator.StagingGraph))
        {
            _dispatcher.Invoke(NotifyFocusCommandsCanExecuteChanged);
        }
        else if (e.PropertyName == nameof(IStagingAreaCoordinator.LastDirectApplied))
        {
            _dispatcher.Invoke(() =>
            {
                OnPropertyChanged(nameof(LastAppliedSymbol));
                NotifyFocusCommandsCanExecuteChanged();
            });
        }
    }

    private void OnWorkflowItemStateChanged(MutationItemState item) =>
        _dispatcher.Invoke(NotifyFocusCommandsCanExecuteChanged);

    private void OnWorkflowArmedItemChanged(MutationItemState? armedItem) =>
        _dispatcher.Invoke(() =>
        {
            RefreshNextUp();
            NotifyFocusCommandsCanExecuteChanged();
        });

    private void OnInspectionFocusPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(InspectionFocusViewModel.State)
            or nameof(InspectionFocusViewModel.CanArm)
            or nameof(InspectionFocusViewModel.CanDirectApply)
            or nameof(InspectionFocusViewModel.RequiresHoldToApply)
            or nameof(InspectionFocusViewModel.CanRetry)
            or nameof(InspectionFocusViewModel.IsLockedByPrerequisite)
            or nameof(InspectionFocusViewModel.CodePayload))
        {
            _dispatcher.Invoke(NotifyFocusCommandsCanExecuteChanged);
        }
    }

    public void NotifyFocusCommandsCanExecuteChanged()
    {
        _dispatcher.Invoke(() =>
        {
            RaiseCommandStates();
            OnPropertyChanged(nameof(CanNavigatePrevious));
            OnPropertyChanged(nameof(CanNavigateNext));
            OnPropertyChanged(nameof(CanCopyCode));
        });
    }

    public void Unbind()
    {
        _coordinator.OnMutationQueueStateChanged -= OnQueueStateChanged;
        _coordinator.ItemStateChanged -= OnWorkflowItemStateChanged;
        _coordinator.ArmedItemChanged -= OnWorkflowArmedItemChanged;
        _coordinator.SessionStateChanged -= OnSessionStateChanged;
        if (_coordinator is INotifyPropertyChanged notifying) notifying.PropertyChanged -= OnCoordinatorPropertyChanged;

        if (_inspectionFocusMutation != null)
        {
            _inspectionFocusMutation.PropertyChanged -= OnInspectionFocusPropertyChanged;
            _inspectionFocusMutation.Dispose();
            _inspectionFocusMutation = null;
        }
        _currentParentAlternative = null;
        _currentReadOnlyQueue = null;
    }

    public void Dispose()
    {
        if (_isDisposed) return;
        _isDisposed = true;
        // The completion card's auto-close must not fire on a closed window (no property change raised here).
        _allDoneCts?.Cancel();
        _allDoneCts?.Dispose();
        _allDoneCts = null;
        Unbind();
    }
}