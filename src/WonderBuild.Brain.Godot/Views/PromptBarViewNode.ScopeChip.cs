using System.Collections.Specialized;
using System.ComponentModel;
using WonderBuild.Presentation.ViewModels.Components;

namespace WonderBuild.Brain.Godot.Views;

/// <summary>
/// The prompt bar's one Scope chip (folder scopes and pinned map nodes together, with the pins' Look around / Only
/// these mode) and its change handlers. The picker itself is <see cref="Components.ScopePickerPopup"/>.
/// </summary>
public partial class PromptBarViewNode
{
    private void OnAgentConfigPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_agentConfig == null) return;

        switch (e.PropertyName)
        {
            case nameof(AgentConfigViewModel.IsQuickMode):
                RefreshScopeText();
                _scopePicker.Refresh();
                break;
            case nameof(AgentConfigViewModel.SelectedScopesDisplay):
            case nameof(AgentConfigViewModel.ScopeChipText):
            case nameof(AgentConfigViewModel.RunScopePreviewText):
            case nameof(AgentConfigViewModel.RunScopeToolTip):
                RefreshScopeText();
                _scopePicker.RefreshSummary();
                break;
            case nameof(AgentConfigViewModel.SelectedPromptType):
                RefreshModeChrome();
                break;
            case nameof(AgentConfigViewModel.IsCraftModeEnabled):
            case nameof(AgentConfigViewModel.IsCraftStubEnabled):
            case nameof(AgentConfigViewModel.ShowCraftStubToggle):
                _craftStubDirty = true;
                break;
            case nameof(AgentConfigViewModel.SelectedAskContextMode):
            case nameof(AgentConfigViewModel.AskContextChipToolTip):
            case nameof(AgentConfigViewModel.SelectedTaskContextUnavailableReason):
            case nameof(AgentConfigViewModel.OwnHydrationUnavailableReason):
            case nameof(AgentConfigViewModel.ContinueChatUnavailableReason):
                _askContextDirty = true;
                break;
            case nameof(AgentConfigViewModel.SelectedPlanTaskPromptStyle):
            case nameof(AgentConfigViewModel.PlanTaskPromptStyleToolTip):
                _planTaskStyleDirty = true;
                break;
        }
    }

    private void OnArchScopePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_agentConfig == null) return;

        switch (e.PropertyName)
        {
            // Pins added or removed, or the mode changed: the picker's Map and How sections follow while it is open.
            case nameof(ArchScopeChipViewModel.PinnedItems):
            case nameof(ArchScopeChipViewModel.IsOnlyThese):
            case nameof(ArchScopeChipViewModel.CanUseOnlyThese):
            case nameof(ArchScopeChipViewModel.PendingFocusText):
            case nameof(ArchScopeChipViewModel.OnlyTheseNote):
            case nameof(ArchScopeChipViewModel.HasArchScopeDowngradeWarning):
                RefreshScopeText();
                _scopePicker.Refresh();
                break;
        }
    }

    private void OnAvailableScopesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        RefreshScopeText();
        _scopePicker.Refresh();
    }
}
