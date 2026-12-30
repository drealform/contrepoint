using System;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using WonderBuild.Core.Attributes;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.History;
using WonderBuild.Core.Models;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.Common;
using WonderBuild.Presentation.Services;

namespace WonderBuild.Presentation.ViewModels.Components;

[GenViewModel]
public sealed partial class ActiveArmingHudViewModel : ViewModelBase, IDisposable
{
    private readonly IMutationWorkflowEngine _workflowEngine;
    private readonly IUiDispatcher _dispatcher;
    private readonly IStagingAreaCoordinator? _staging;
    private readonly IInspectionFocusModal? _focusModal;

    // Arm & Locate outside Inspection Focus: after an apply the chain arms the next change itself.
    private readonly ArmChain? _chain;

    [GenProp]
    [AlsoNotify(nameof(IsShown))]
    [AlsoNotify(nameof(HasPlanStep))]
    private bool _isArmed;

    /// <summary>The chain could not arm the next change after an apply (still loading, refused): the HUD offers Arm next.</summary>
    [GenProp]
    [AlsoNotify(nameof(IsShown))]
    [AlsoNotify(nameof(HasPlanStep))]
    private bool _isNextReady;

    [GenProp]
    private string _nextTargetSymbol = string.Empty;

    [GenProp]
    private string _nextFilePath = string.Empty;

    /// <summary>The next change is done by hand: the HUD offers to show its steps, not to arm it.</summary>
    [GenProp(isPrivateSet: true)]
    [AlsoNotify(nameof(NextActionText))]
    [AlsoNotify(nameof(NextActionToolTip))]
    private bool _isNextManual;

    public string NextActionText => $"{SymbolGlyphs.Locate} {(IsNextManual ? "Show steps" : "Arm next")}";

    public string NextActionToolTip => IsNextManual
        ? $"Show the steps of the next change, which is done by hand ({ArmNextShortcutText})"
        : $"Arm & Locate the next change in the editor ({ArmNextShortcutText})";

    /// <summary>The HUD is on screen: a change is armed, the next one is ready to arm, or the shown plan waits for its next step.</summary>
    public bool IsShown => IsArmed || IsNextReady || HasPlanStep;

    public const string ArmNextShortcutText = "Ctrl+Shift+Space";

    [GenProp]
    private string _armedTargetSymbol = string.Empty;

    [GenProp]
    private string _armedFilePath = string.Empty;

    [GenProp]
    private string _actionBadgeText = string.Empty;

    [GenProp]
    private string _anchorPreviewLine = string.Empty;

    /// <summary>
    /// Set while the active plan waits for this armed change (decision 36): the plan's own status line sits in its tab,
    /// which cannot be opened while a change is armed, so the HUD says it where the user is.
    /// </summary>
    [GenProp]
    [AlsoNotify(nameof(HasPlanWaiting))]
    private string _planWaitingText = string.Empty;

    public bool HasPlanWaiting => PlanWaitingText.Length > 0;

    public const string PlanWaitingMessage = "Plan waiting: apply, discard or disarm this change to continue.";

    private readonly PlanCoordinator? _plans;

    private readonly IUserSettingsSource _settings;

    public bool AreVisualEffectsEnabled => VisualEffects.IsEnabled(_settings.Current);

    public ActiveArmingHudViewModel(
        IMutationWorkflowEngine workflowEngine,
        IUiDispatcher dispatcher,
        IUserSettingsSource settings,
        IStagingAreaCoordinator? staging = null,
        IInspectionFocusModal? focusModal = null,
        ArmChain? armChain = null,
        PlanCoordinator? plans = null,
        PlanViewModel? plan = null)
    {
        _workflowEngine = workflowEngine ?? throw new ArgumentNullException(nameof(workflowEngine));
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _staging = staging;
        _focusModal = focusModal;
        _chain = armChain;
        _plans = plans;
        _plan = plan;

        _workflowEngine.ArmedItemChanged += OnArmedItemChanged;
        _settings.SettingsChanged += OnSettingsChanged;
        if (_staging != null)
        {
            _staging.OnMutationQueueStateChanged += OnQueueStateChanged;
            _staging.SelectedSessionChanged += OnSelectedSessionChanged;
        }
        if (_focusModal != null) _focusModal.PropertyChanged += OnFocusModalPropertyChanged;
        if (_chain != null) _chain.Changed += OnChainChanged;
        if (_plans != null) _plans.PlanChanged += OnPlanChanged;
        AttachPlan();
        UpdateFromArmedItem(_workflowEngine.CurrentlyArmedItem);
        RefreshNext();
        RefreshPlanWaiting();
    }

    private void OnPlanChanged(PlanRecord plan) => _dispatcher.Invoke(RefreshPlanWaiting);

    /// <summary>The waiting line: the active plan is held, by an armed change (the only hold there is).</summary>
    private void RefreshPlanWaiting() =>
        PlanWaitingText = _plans?.ActivePlan is { } active && _plans.StartHeldReason(active.Id) != null ? PlanWaitingMessage : string.Empty;

    private bool CanArmNext() => (IsArmed || _staging?.NextToApply != null) && _focusModal?.IsFocusModeActive != true;

    /// <summary>
    /// Ctrl+Shift+Space outside Inspection Focus: goes to the armed change in the editor (the Arm Chain armed it while
    /// the app was in front), or arms the shown task's next change when none is.
    /// </summary>
    [GenCommand(nameof(CanArmNext), Name = "ArmNextCommand")]
    private async Task ExecuteArmNextAsync()
    {
        if (_staging == null) return;
        await _staging.ArmNextAsync();
    }

    /// <summary>Hides the next change offered after an apply (Esc) and ends the chain; Arm next still works.</summary>
    [GenCommand(nameof(IsNextReady), Name = "DismissNextCommand")]
    private void ExecuteDismissNext()
    {
        _chain?.Stop();
        RefreshNext();
    }

    private bool CanInspect() => IsArmed && _focusModal != null && _staging != null;

    [GenCommand(nameof(CanInspect), Name = "InspectCommand")]
    private void ExecuteInspect()
    {
        if (_focusModal == null || _staging == null) return;
        var armed = _workflowEngine.CurrentlyArmedItem;
        if (armed != null)
        {
            var vertex = _staging.OrderedMutationQueue.FirstOrDefault(m => m.ScopedId.Equals(armed.Id));
            if (vertex != null)
            {
                _focusModal.EnterFocusModeFor(vertex);
                return;
            }
        }

        if (_focusModal.FocusFirstMutationCommand.CanExecute(null))
        {
            _focusModal.FocusFirstMutationCommand.Execute(null);
        }
    }

    [GenCommand(nameof(IsArmed))]
    private async Task ExecuteDisarmAsync()
    {
        _chain?.Stop();
        if (_staging != null) await _staging.DisarmMutationAsync();
        else await _workflowEngine.DisarmAsync();
    }

    [GenCommand(nameof(IsArmed))]
    private async Task ExecuteLocateAgainAsync()
    {
        if (_staging != null) await _staging.LocateAgainMutationAsync();
        else await _workflowEngine.LocateAgainAsync();
    }

    [GenCommand(nameof(IsArmed))]
    private async Task ExecuteMarkDoneAsync()
    {
        var armed = _workflowEngine.CurrentlyArmedItem;
        if (armed != null)
        {
            if (_staging != null) await _staging.MarkDoneMutationAsync(armed.Id);
            else await _workflowEngine.MarkDoneAsync(armed.Id);
        }
    }

    [GenCommand(nameof(IsArmed))]
    private async Task ExecuteDiscardAsync()
    {
        var armed = _workflowEngine.CurrentlyArmedItem;
        if (armed != null)
        {
            if (_staging != null) await _staging.DiscardMutationAsync(armed.Id);
            else await _workflowEngine.DiscardAsync(armed.Id);
        }
    }

    // INVARIANT: the event only says the armed change may have changed; the HUD shows the engine's armed change as it
    // is now. An event delivered late (after the chain already armed the next change) cannot overwrite a newer arm.
    private void OnArmedItemChanged(MutationItemState? _)
    {
        _dispatcher.Invoke(() =>
        {
            UpdateFromArmedItem(_workflowEngine.CurrentlyArmedItem);
            RefreshNext();
        });
    }

    private void OnQueueStateChanged() => _dispatcher.Invoke(RefreshNext);

    private void OnSelectedSessionChanged() => _dispatcher.Invoke(RefreshNext);

    private void OnChainChanged() => _dispatcher.Invoke(RefreshNext);

    private void OnFocusModalPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(IInspectionFocusModal.IsFocusModeActive)) return;
        _dispatcher.Invoke(RefreshNext);
    }

    private void RefreshNext()
    {
        var next = _staging?.NextToApply;
        NextTargetSymbol = next?.TargetSymbol ?? string.Empty;
        NextFilePath = next == null ? string.Empty : ChangeLane.Of(next.Action, next.FilePath).Name;
        IsNextManual = next?.Action.IsManual() == true;
        IsNextReady = _chain?.AwaitsArm == true && !IsArmed && next != null && _focusModal?.IsFocusModeActive != true;
        _staging?.OfferNext(IsNextReady);
        RefreshPlanStep();
        RaiseCommandStates();
    }

    private void UpdateFromArmedItem(MutationItemState? item)
    {
        if (item == null || item.State != MutationLifecycleState.Armed)
        {
            IsArmed = false;
            ArmedTargetSymbol = string.Empty;
            ArmedFilePath = string.Empty;
            ActionBadgeText = string.Empty;
            AnchorPreviewLine = string.Empty;
            return;
        }

        IsArmed = true;
        ArmedTargetSymbol = item.TargetSymbol;
        ArmedFilePath = Path.GetFileName(item.FilePath);
        ActionBadgeText = ResolveActionBadge(item);
        AnchorPreviewLine = ResolveAnchorPreview(item);
    }

    private static string ResolveActionBadge(MutationItemState item) =>
        MutationBadgeFormatter.FormatScopeBadge(item.Action);

    private static string ResolveAnchorPreview(MutationItemState item) =>
        MutationBadgeFormatter.FormatAnchorPreview(item.Anchor, item.Action);

    // --- The shown plan's next step (Approve and run, or Continue) ---
    // The plan's own card moves and shrinks with the graph; the strip stays put, on every tab.

    private readonly PlanViewModel? _plan;

    /// <summary>
    /// The strip offers the shown plan's next step. INVARIANT: never together with an armed or offered change, whose row
    /// takes the strip; read from them, so there is no moment with both.
    /// </summary>
    public bool HasPlanStep => IsPlanStepAvailable && !IsArmed && !IsNextReady;

    /// <summary>The shown plan has a next step, whatever else the strip shows.</summary>
    [GenProp(isPrivateSet: true)]
    [AlsoNotify(nameof(HasPlanStep))]
    [AlsoNotify(nameof(IsShown))]
    private bool _isPlanStepAvailable;

    [GenProp(isPrivateSet: true)]
    private string _planStepBadge = string.Empty;

    [GenProp(isPrivateSet: true)]
    private string _planStepSummary = string.Empty;

    [GenProp(isPrivateSet: true)]
    private string _planStepAction = string.Empty;

    /// <summary>Why a draft cannot be approved yet; empty when it can.</summary>
    [GenProp(isPrivateSet: true)]
    [AlsoNotify(nameof(IsPlanStepBlocked))]
    private string _planStepBlockedReason = string.Empty;

    public bool IsPlanStepBlocked => PlanStepBlockedReason.Length > 0;

    public string PlanStepToolTip => $"The plan's next step ({ArmNextShortcutText})";

    private bool CanRunPlanStep() =>
        HasPlanStep && _focusModal?.IsFocusModeActive != true && (_plan!.CanApprove || _plan.CanResume);

    /// <summary>Approves the shown draft and runs it, or continues the shown plan (Ctrl+Shift+Space, as Arm next).</summary>
    [GenCommand(nameof(CanRunPlanStep), Name = "RunPlanStepCommand")]
    private Task ExecuteRunPlanStepAsync() =>
        !CanRunPlanStep() ? Task.CompletedTask : _plan!.IsDraft ? _plan.ApproveAsync() : _plan.ResumeAsync();

    private void AttachPlan()
    {
        if (_plan == null) return;
        _plan.PropertyChanged += OnShownPlanChanged;
        if (_staging is INotifyPropertyChanged staging) staging.PropertyChanged += OnStagingPropertyChanged;
    }

    private void DetachPlan()
    {
        if (_plan == null) return;
        _plan.PropertyChanged -= OnShownPlanChanged;
        if (_staging is INotifyPropertyChanged staging) staging.PropertyChanged -= OnStagingPropertyChanged;
    }

    private void OnShownPlanChanged(object? sender, PropertyChangedEventArgs e) => _dispatcher.Invoke(RefreshPlanStep);

    // The plan comes into the graph, or leaves it for another task's changes.
    private void OnStagingPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(IStagingAreaCoordinator.StagingGraph)) _dispatcher.Invoke(RefreshPlanStep);
    }

    private void RefreshPlanStep()
    {
        if (_plan == null) return;
        bool isShown = _plan.HasPlan && ReferenceEquals(_staging?.ShownPlan, _plan);
        bool isDraft = isShown && _plan.IsDraft && _plan.Tasks.Count > 0;
        // A stopped plan can still have a change to arm: that one comes first, on the same key.
        bool isStopped = isShown && _plan.CanResume && _staging?.NextToApply == null;

        int count = _plan.Tasks.Count;
        if (isDraft)
        {
            PlanStepBadge = "PLAN DRAFT";
            string tasks = count == 1 ? "1 task" : $"{count} tasks";
            PlanStepSummary = string.IsNullOrWhiteSpace(_plan.ChallengeLevel) ? tasks : $"{tasks} · {_plan.ChallengeLevel}";
            PlanStepAction = "Approve and run";
        }
        else if (isStopped)
        {
            PlanStepBadge = "PLAN STOPPED";
            PlanStepSummary = $"{_plan.Tasks.Count(t => t.Status == PlanTaskStatus.Applied)} of {count} tasks applied";
            PlanStepAction = "Continue";
        }

        PlanStepBlockedReason = isDraft ? _plan.ApproveBlockedReason ?? string.Empty : string.Empty;
        IsPlanStepAvailable = isDraft || isStopped;
        RaiseCommandStates();
    }

    private void OnSettingsChanged(UserSettings settings)
    {
        _dispatcher.Invoke(() => OnPropertyChanged(nameof(AreVisualEffectsEnabled)));
    }

    public void Dispose()
    {
        _settings.SettingsChanged -= OnSettingsChanged;
        _workflowEngine.ArmedItemChanged -= OnArmedItemChanged;
        if (_staging != null)
        {
            _staging.OnMutationQueueStateChanged -= OnQueueStateChanged;
            _staging.SelectedSessionChanged -= OnSelectedSessionChanged;
        }
        if (_focusModal != null) _focusModal.PropertyChanged -= OnFocusModalPropertyChanged;
        if (_chain != null) _chain.Changed -= OnChainChanged;
        if (_plans != null) _plans.PlanChanged -= OnPlanChanged;
        DetachPlan();
    }
}
