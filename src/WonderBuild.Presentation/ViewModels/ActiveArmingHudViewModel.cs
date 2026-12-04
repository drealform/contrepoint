using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using WonderBuild.Core.Attributes;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.Models;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.Common;

namespace WonderBuild.Presentation.ViewModels.Components;

[GenViewModel]
public sealed partial class ActiveArmingHudViewModel : ViewModelBase, IDisposable
{
    private readonly IMutationWorkflowEngine _workflowEngine;
    private readonly IUiDispatcher _dispatcher;
    private readonly IStagingAreaCoordinator? _staging;
    private readonly IInspectionFocusModal? _focusModal;

    [GenProp]
    private bool _isArmed;

    [GenProp]
    private string _armedTargetSymbol = string.Empty;

    [GenProp]
    private string _armedFilePath = string.Empty;

    [GenProp]
    private string _actionBadgeText = string.Empty;

    [GenProp]
    private string _anchorPreviewLine = string.Empty;

    public bool AreVisualEffectsEnabled => !UserSettingsManager.Instance.Current.DisableVisualEffects;

    public ActiveArmingHudViewModel(
        IMutationWorkflowEngine workflowEngine,
        IUiDispatcher dispatcher,
        IStagingAreaCoordinator? staging = null,
        IInspectionFocusModal? focusModal = null)
    {
        _workflowEngine = workflowEngine ?? throw new ArgumentNullException(nameof(workflowEngine));
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _staging = staging;
        _focusModal = focusModal;

        _workflowEngine.ArmedItemChanged += OnArmedItemChanged;
        UserSettingsManager.Instance.SettingsChanged += OnSettingsChanged;
        UpdateFromArmedItem(_workflowEngine.CurrentlyArmedItem);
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

    private void OnArmedItemChanged(MutationItemState? armedItem)
    {
        _dispatcher.Invoke(() =>
        {
            UpdateFromArmedItem(armedItem);
            RaiseCommandStates();
        });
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

    private void OnSettingsChanged(UserSettings settings)
    {
        _dispatcher.Invoke(() => OnPropertyChanged(nameof(AreVisualEffectsEnabled)));
    }

    public void Dispose()
    {
        UserSettingsManager.Instance.SettingsChanged -= OnSettingsChanged;
        _workflowEngine.ArmedItemChanged -= OnArmedItemChanged;
    }
}
