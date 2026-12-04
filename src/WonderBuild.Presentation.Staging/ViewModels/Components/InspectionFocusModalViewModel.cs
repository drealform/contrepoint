using System.ComponentModel;
using System.Windows.Input;
using WonderBuild.Core.Attributes;

namespace WonderBuild.Presentation.Staging.ViewModels.Components;

[GenViewModel]
public sealed partial class InspectionFocusModalViewModel : ViewModelBase, IInspectionFocusModal, IDisposable
{
    private readonly IStagingAreaCoordinator _coordinator;
    private readonly IUiDispatcher _dispatcher;
    private readonly IDiagnosticsLogSink? _logSink;
    private AlternativeVertex? _currentParentAlternative;
    private IReadOnlyList<IMutationVertexProjection>? _currentReadOnlyQueue;
    private CancellationTokenSource? _allDoneCts;
    private bool _isDisposed;

    [GenProp]
    private bool _isFocusModeActive;

    partial void OnIsFocusModeActiveChanged(bool value)
    {
        NotifyFocusCommandsCanExecuteChanged();
    }

    [GenProp]
    private bool _isAllDone;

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

        InspectionFocusMutation?.Dispose();
        InspectionFocusMutation = new InspectionFocusViewModel(vertex, archDesc, altDesc);
        IsFocusModeActive = true;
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
    }

    private void CancelAllDone()
    {
        _allDoneCts?.Cancel();
        _allDoneCts?.Dispose();
        _allDoneCts = null;
        IsAllDone = false;
    }

    public void AllIsDone()
    {
        _allDoneCts?.Cancel();
        _allDoneCts?.Dispose();
        _allDoneCts = new CancellationTokenSource();
        var token = _allDoneCts.Token;

        IsAllDone = true;
        Task.Run(async () =>
        {
            try
            {
                await Task.Delay(2500, token);
                if (token.IsCancellationRequested) return;

                _dispatcher.Invoke(() =>
                {
                    if (token.IsCancellationRequested) return;
                    IsAllDone = false;
                    IsFocusModeActive = false;
                    InspectionFocusMutation?.Dispose();
                    InspectionFocusMutation = null;
                });
            }
            catch (OperationCanceledException)
            {
            }
        }, token);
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

        int currentIndex = -1;
        for (int i = 0; i < queue.Count; i++)
        {
            if (string.Equals(queue[i].Id, completedMutationId, StringComparison.OrdinalIgnoreCase))
            {
                currentIndex = i;
                break;
            }
        }

        MutationVertex? nextTarget = null;
        if (currentIndex >= 0)
        {
            for (int i = currentIndex + 1; i < queue.Count; i++)
            {
                var candidate = queue[i];
                if ((candidate.State is MutationState.Pending or MutationState.Active) && !candidate.IsRejected)
                {
                    nextTarget = candidate as MutationVertex;
                    if (nextTarget != null) break;
                }
            }
        }

        nextTarget ??= queue.FirstOrDefault(m => (m.State is MutationState.Pending or MutationState.Active) && !m.IsRejected) as MutationVertex;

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
        if (IsAllDone)
        {
            ExitFocusMode();
        }

        var target = await _coordinator.PrepareFirstAvailableMutationAsync();
        if (target != null)
        {
            _dispatcher.Invoke(() => EnterFocusModeFor(target));
        }
        else
        {
            _logSink?.AppendLog($"[{DateTime.Now:HH:mm:ss}] [WARN] Cannot enter focus view: no loaded mutations available yet.");
        }
    }

    public bool CanFocusFirstMutation() => _coordinator?.CanFocusFirstMutation() == true;

    private bool CanExecuteLocateAndCopy() =>
        IsFocusModeActive && InspectionFocusMutation != null && InspectionFocusMutation.Vertex.CanArm;

    private bool CanExecuteDirectApply() =>
        IsFocusModeActive && InspectionFocusMutation != null && InspectionFocusMutation.Vertex.CanDirectApply;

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
        InspectionFocusMutation != null &&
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
    }

    private void OnWorkflowItemStateChanged(MutationItemState item) =>
        _dispatcher.Invoke(NotifyFocusCommandsCanExecuteChanged);

    private void OnWorkflowArmedItemChanged(MutationItemState? armedItem) =>
        _dispatcher.Invoke(NotifyFocusCommandsCanExecuteChanged);

    private void OnInspectionFocusPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(InspectionFocusViewModel.State)
            or nameof(InspectionFocusViewModel.CanArm)
            or nameof(InspectionFocusViewModel.CanDirectApply)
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
        });
    }

    public void Unbind()
    {
        _allDoneCts?.Cancel();
        _allDoneCts?.Dispose();
        _allDoneCts = null;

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
        Unbind();
    }
}