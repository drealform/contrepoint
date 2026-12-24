using System;
using System.ComponentModel;
using System.Linq;
using WonderBuild.Core.Models;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.ViewModels.Components;

namespace WonderBuild.Presentation.Services;

public sealed class SessionInteractionGate : ISessionInteractionGate, IDisposable
{
    private readonly PromptExecutionViewModel _promptExecution;
    private readonly IMutationBranchSynthesisService _branchSynthesis;
    private readonly IInspectionFocusModal _focusModal;
    private readonly IStagingAreaCoordinator _coordinator;

    private readonly SessionSwitchState? _switchState;

    private bool _isExecutingSwitch;
    private IDisposable? _switchScope;

    public event Action? GateStateChanged;

    public bool CanSwitchSession => CheckCanOperate(out _);
    public bool CanSwitchTask => CheckCanOperate(out _);
    public bool CanSelectLiveSession => CheckCanOperate(out _, takesSessionOver: false);
    public bool CanCreateSession => CheckCanOperate(out _);
    public bool CanDeleteSession => CheckCanOperate(out _);

    public string? LockReason
    {
        get
        {
            CheckCanOperate(out var reason);
            return reason;
        }
    }

    public SessionInteractionGate(
        PromptExecutionViewModel promptExecution,
        IMutationBranchSynthesisService branchSynthesis,
        IInspectionFocusModal focusModal,
        IStagingAreaCoordinator coordinator,
        SessionSwitchState? switchState = null)
    {
        _switchState = switchState;
        _promptExecution = promptExecution ?? throw new ArgumentNullException(nameof(promptExecution));
        _branchSynthesis = branchSynthesis ?? throw new ArgumentNullException(nameof(branchSynthesis));
        _focusModal = focusModal ?? throw new ArgumentNullException(nameof(focusModal));
        _coordinator = coordinator ?? throw new ArgumentNullException(nameof(coordinator));

        _promptExecution.PropertyChanged += OnPromptExecutionPropertyChanged;
        _branchSynthesis.BusyChanged += OnDependenciesStateChanged;
        _focusModal.PropertyChanged += OnFocusModalPropertyChanged;
        _coordinator.OnMutationQueueStateChanged += OnDependenciesStateChanged;
    }

    public void SetExecutingSwitch(bool isExecuting)
    {
        if (_isExecutingSwitch != isExecuting)
        {
            _isExecutingSwitch = isExecuting;
            // Runs wait on the shared state while a switch runs (PromptPipelineCoordinator).
            if (isExecuting)
            {
                _switchScope ??= _switchState?.Begin();
            }
            else
            {
                _switchScope?.Dispose();
                _switchScope = null;
            }
            GateStateChanged?.Invoke();
        }
    }

    private bool CheckCanOperate(out string? reason, bool takesSessionOver = true)
    {
        if (_isExecutingSwitch)
        {
            reason = "Switching session or task history...";
            return false;
        }

        if (_focusModal.IsFocusModeActive)
        {
            reason = "Inspection focus spotlight is currently open.";
            return false;
        }

        if (takesSessionOver && _promptExecution.IsGenerating)
        {
            reason = "Prompt execution is currently streaming.";
            return false;
        }

        if (_branchSynthesis.IsBusy)
        {
            reason = "Code synthesis is running for an alternative or retry.";
            return false;
        }

        if (_focusModal.IsFocusModeActive)
        {
            reason = "Inspection focus spotlight is currently open.";
            return false;
        }

        if (_coordinator.HasArmedMutations)
        {
            reason = "A mutation is currently armed in the editor.";
            return false;
        }

        // Not when only a live session is shown: each has its own engine, and the editor's answers find it by their token.
        if (takesSessionOver && _coordinator.IsEditorBusy)
        {
            reason = "A change is being applied or armed in the editor.";
            return false;
        }

        reason = null;
        return true;
    }

    private void OnPromptExecutionPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PromptExecutionViewModel.IsGenerating))
        {
            GateStateChanged?.Invoke();
        }
    }

    private void OnFocusModalPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(IInspectionFocusModal.IsFocusModeActive))
        {
            GateStateChanged?.Invoke();
        }
    }

    private void OnDependenciesStateChanged()
    {
        GateStateChanged?.Invoke();
    }

    public void Dispose()
    {
        _promptExecution.PropertyChanged -= OnPromptExecutionPropertyChanged;
        _branchSynthesis.BusyChanged -= OnDependenciesStateChanged;
        _focusModal.PropertyChanged -= OnFocusModalPropertyChanged;
        _coordinator.OnMutationQueueStateChanged -= OnDependenciesStateChanged;
    }
}
