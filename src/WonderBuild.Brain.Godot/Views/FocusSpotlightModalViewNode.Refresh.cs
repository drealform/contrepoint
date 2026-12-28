using System.ComponentModel;
using Godot;
using WonderBuild.Brain.Godot.Effects;
using WonderBuild.Brain.Godot.Themes;
using WonderBuild.Brain.Godot.Views.Components;
using WonderBuild.Core.Models;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.Common;
using WonderBuild.Presentation.Staging.ViewModels.Components;
using WonderBuild.Presentation.ViewModels;

namespace WonderBuild.Brain.Godot.Views;

/// <summary>View-model change handling and refresh of header, diff and footer.</summary>
public partial class FocusSpotlightModalViewNode : Control
{
    private void QueueRefresh()
    {
        if (_refreshQueued) return;
        _refreshQueued = true;
        Callable.From(RefreshAllDeferred).CallDeferred();
    }

    private void RefreshAllDeferred()
    {
        if (!_refreshQueued) return;
        _refreshQueued = false;
        RefreshAll();
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainWindowViewModel.InspectionFocusMutation))
        {
            RebindInspectionFocusMutation();
            QueueRefresh();
        }
        else if (e.PropertyName == nameof(MainWindowViewModel.IsFocusModeActive))
        {
            RefreshAll();
        }
    }

    private void OnFocusModalPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(IInspectionFocusModal.IsFocusModeActive) or nameof(IInspectionFocusModal.InspectionFocusMutation))
        {
            return;
        }
        QueueRefresh();
    }

    private void OnInspectionMutationPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(InspectionFocusViewModel.IsHoldingApply):
            case nameof(InspectionFocusViewModel.HoldApplyProgress):
            case nameof(InspectionFocusViewModel.DirectApplyButtonText):
            case nameof(InspectionFocusViewModel.DirectApplyToolTip):
                if (_subscribedMutation != null && Visible)
                {
                    GodotDirectApplyButton.UpdateState(_directApplyBtn, _directApplyProgressFill, _subscribedMutation);
                }
                return;
            default:
                QueueRefresh();
                return;
        }
    }

    private void RefreshAll()
    {
        if (_viewModel == null || !IsInsideTree()) return;
        _refreshQueued = false;

        bool isActive = _viewModel.IsFocusModeActive;
        Visible = isActive;

        if (isActive && !_wasActive)
        {
            GetViewport()?.GuiReleaseFocus();
            GodotVfxHelper.PlayPopIn(_modalCard, 0.22);
        }
        if (!isActive && _wasActive) CancelHeldApply();
        _wasActive = isActive;

        if (!isActive)
        {
            _allDoneBanner.Visible = false;
            _wasAllDone = false;
            return;
        }

        RefreshAllDoneBanner();

        bool canPrev = _viewModel.FocusModal?.CanNavigatePrevious == true;
        bool canNext = _viewModel.FocusModal?.CanNavigateNext == true;
        _prev.SetDisabled(!canPrev);
        _next.SetDisabled(!canNext);

        if (_viewModel.InspectionFocusMutation is not InspectionFocusViewModel mut) return;

        RefreshHeader(mut);
        RefreshAlerts(mut);
        RefreshCodeDiff(mut);
        RefreshFooterActions(mut);
        RefreshExtras(mut);
    }

    /// <summary>Armed: the frame takes the graph's armed colour, so the two read as one state.</summary>
    private void ApplyArmedFrame(bool armed)
    {
        if (_modalStyle == null) return;
        _modalStyle.BorderColor = armed ? Brushes.MutationArmedBorder : WpfColors.AccentPrimary;
        _modalStyle.SetBorderWidthAll(armed ? 3 : 2);
    }

    private void RefreshAllDoneBanner()
    {
        bool isAllDone = _viewModel?.FocusModal?.IsAllDone == true;
        _allDoneBanner.Visible = isAllDone;
        if (isAllDone && _viewModel?.FocusModal is { } modal)
        {
            RefreshCompletionCard(modal);
            if (!_wasAllDone) PlayCompletionArrival(modal);
        }
        _wasAllDone = isAllDone;
    }

    private void RefreshHeader(InspectionFocusViewModel mut)
    {
        ApplyArmedFrame(mut.IsArmed);
        _targetSymbolLabel.Text = mut.TargetSymbol ?? string.Empty;
        _targetSymbolLabel.TooltipText = mut.TargetSymbol ?? string.Empty;

        if (_positionPanel != null && _positionLabel != null)
        {
            _positionPanel.Visible = mut.HasPosition;
            _positionLabel.Text = mut.PositionText;
            _positionPanel.TooltipText = mut.PositionToolTip;
            _positionLabel.TooltipText = mut.PositionToolTip;
        }

        _scopeBadgeLabel.Text = mut.ScopeBadgeText ?? string.Empty;
        _scopeBadgeStyle.BorderColor = mut.IsDeleteAction ? Brushes.ScopeBadgeDeleteBorder : _scopeBadgeBorderDefault;
        _scopeBadgeLabel.AddThemeColorOverride("font_color", mut.IsDeleteAction ? Brushes.ScopeBadgeDeleteText : _scopeBadgeTextDefault);

        _complexityGlyphLabel.Text = mut.ComplexityGlyph ?? string.Empty;
        _complexityGlyphLabel.AddThemeColorOverride("font_color", GodotStyleFactory.ParseHex(mut.ComplexityColorHex, WpfColors.TextMuted));
        _complexityLevelLabel.Text = mut.ChallengeLevel ?? string.Empty;

        if (_kindBadgePanel != null && _kindBadgeLabel != null && _kindBadgeStyle != null)
        {
            _kindBadgePanel.Visible = mut.HasKind;
            if (mut.HasKind)
            {
                var kindColor = GodotStyleFactory.ParseHex(mut.KindColorHex, WpfColors.TextMuted);
                _kindBadgeLabel.Text = mut.KindBadgeText;
                _kindBadgeLabel.AddThemeColorOverride("font_color", kindColor);
                _kindBadgeStyle.BorderColor = kindColor;
                _kindBadgePanel.TooltipText = mut.KindToolTip;
            }
        }

        bool isContextExpanded = mut.IsContextExpanded;
        _contextToggleBtn.SetPressedNoSignal(isContextExpanded);
        _contextToggle.SetText(isContextExpanded ? "▴" : "▾");
        _contextPanel.Visible = isContextExpanded;
        _archOverviewLabel.Text = mut.ArchitectureDescriptionShown;
        _branchContextLabel.Text = string.IsNullOrWhiteSpace(mut.AlternativeDescription) ? "Original design" : mut.AlternativeDescription;

        _stateBadgeLabel.Text = mut.StateText ?? "READY";
        _stateBadgePanel.TooltipText = mut.StateToolTip ?? string.Empty;
        // A light theme draws the state as the graph card does: a pale tint with dark text, not the dark canvas's block.
        bool light = WpfColors.IsLightTheme;
        string badgeBackground = light ? mut.Vertex.StatusBadgeLightBrushHex : mut.StateBadgeBackgroundHex;
        _stateBadgeLabel.AddThemeColorOverride("font_color", GodotStyleFactory.ParseHex(light ? mut.Vertex.StatusBadgeLightForegroundHex : mut.StateBadgeForegroundHex));
        string badgeKey = string.Concat(badgeBackground, "|", mut.StateBadgeBorderHex, "|", mut.IsArmed ? "armed" : "", "|", WpfColors.CurrentTheme);
        if (badgeKey != _lastStateBadgeKey)
        {
            _lastStateBadgeKey = badgeKey;
            _stateBadgePanel.AddThemeStyleboxOverride(
                "panel",
                GodotStyleFactory.CreateBadgeStyle(
                    GodotStyleFactory.ParseHex(badgeBackground),
                    mut.IsArmed ? Brushes.MutationArmedBorder : GodotStyleFactory.ParseHex(mut.StateBadgeBorderHex),
                    cornerRadius: 4,
                    padX: 8,
                    padY: 2));
        }
    }

    private void RefreshAlerts(InspectionFocusViewModel mut)
    {
        _intentPanel.Visible = mut.HasDescription;
        _intentLabel.Text = mut.Description ?? string.Empty;

        _prereqLockPanel.Visible = mut.IsLockedByPrerequisite;
        // StagingGraphEvaluator's message already starts with the lock glyph; only the fallback needs one.
        _prereqLockLabel.Text = mut.PrerequisiteLockMessage ?? $"{SymbolGlyphs.Locked} Locked: Complete prerequisite mutations before staging.";

        _refusalPanel.Visible = mut.HasRefusal;
        _refusalLabel.Text = $"⚠ {mut.RefusalText}";

        _discardedAlertPanel.Visible = mut.ShowDiscardedPrerequisiteAlert;
        string alertPrefix = mut.State == MutationState.Conflict ? "⚠ Direct Apply Failed: " : "⚠ ";
        _discardedAlertLabel.Text = $"{alertPrefix}{mut.DiscardedPrerequisiteWarning ?? "Prerequisite mutation was discarded. Verify anchor location before pasting."}";
    }

    private void RefreshCodeDiff(InspectionFocusViewModel mut)
    {
        _filePathLabel.Text = mut.FilePath ?? string.Empty;
        _filePathLabel.TooltipText = mut.FilePath ?? string.Empty;

        _anchorPanel.Visible = mut.HasAnchor;
        // One line here, so a long anchor never takes the code's room; the whole anchor is in the tooltip.
        _anchorLabel.Text = mut.AnchorPreview;
        _anchorLabel.TooltipText = string.IsNullOrEmpty(mut.Anchor) ? string.Empty : $"Anchor: the code the change replaces or is placed by\n\n{mut.Anchor}";

        string code = mut.CodePayload ?? string.Empty;
        if (_codePayloadBox.Text != code || _lastHighlightedPath != mut.FilePath)
        {
            _lastHighlightedPath = mut.FilePath;
            _codeHighlighter.ConfigureForCode(code, mut.FilePath);
            _codePayloadBox.Text = code;
        }
    }

    private void RefreshFooterActions(InspectionFocusViewModel mut)
    {
        string hotkeyHint = string.IsNullOrWhiteSpace(mut.HotkeyHintText) ? DefaultHotkeyHintText : mut.HotkeyHintText;
        if (hotkeyHint != _lastHotkeyHint)
        {
            _lastHotkeyHint = hotkeyHint;
            _infoBadge.TooltipText = BuildShortcutTooltip(hotkeyHint);
        }

        _retryBtn.Visible = mut.CanRetry;
        _retry.SetText(string.IsNullOrWhiteSpace(mut.RetryButtonText) ? "Retry" : mut.RetryButtonText);

        _disarmBtn.Visible = mut.IsArmed;

        _locateAndCopyBtn.Visible = !mut.CanRetry;
        _locate.SetText(string.IsNullOrWhiteSpace(mut.LocateButtonText) ? "Arm & Locate" : mut.LocateButtonText);
        _locate.SetDisabled(_viewModel?.LocateAndCopyCommand.CanExecute(null) != true);
        _locateAndCopyBtn.TooltipText = mut.ArmToolTip;

        _peek.SetDisabled(_viewModel?.PeekInEditorCommand.CanExecute(null) != true);

        GodotDirectApplyButton.UpdateState(_directApplyBtn, _directApplyProgressFill, mut);

        RefreshMoreActionsMenu(mut);
    }

    private void RefreshMoreActionsMenu(InspectionFocusViewModel mut)
    {
        if (_moreActionsPopup.Visible) return;

        bool canAsk = !mut.IsReadOnly && _viewModel?.AskAboutThisCommand.CanExecute(null) == true;
        bool canReArm = mut.CanReArm;
        bool canReDirectApply = mut.CanReDirectApply;
        bool canMarkDone = !mut.IsReadOnly && _viewModel?.MarkDoneCommand.CanExecute(null) == true;
        bool canDiscard = !mut.IsReadOnly && _viewModel?.DiscardCommand.CanExecute(null) == true;
        bool canApplyAndShow = !mut.IsReadOnly && _viewModel?.DirectApplyAndShowCommand.CanExecute(null) == true;
        string? lastApplied = _viewModel?.ShowLastAppliedCommand.CanExecute(null) == true ? _viewModel.LastAppliedSymbol : null;
        string signature = $"{mut.IsReadOnly}|{canAsk}|{canReArm}|{canReDirectApply}|{mut.ReDirectApplyToolTip}|{canMarkDone}|{canDiscard}|{canApplyAndShow}|{lastApplied}";
        if (signature == _lastMoreActionsSignature) return;
        _lastMoreActionsSignature = signature;

        _moreActionsPopup.Clear();
        if (!mut.IsReadOnly)
        {
            _moreActionsPopup.AddItem("?      Ask about this", (int)AskMenuId);
            int askIdx = _moreActionsPopup.GetItemIndex((int)AskMenuId);
            _moreActionsPopup.SetItemMetadata(askIdx, "InspectionFocus.QuickAsk");
            _moreActionsPopup.SetItemDisabled(askIdx, !canAsk);
            _moreActionsPopup.SetItemTooltip(askIdx, "Quick Ask about this change: a question on the side, not saved");
        }

        // A direct apply leaves the editor in the background: these two bring it forward, on request only.
        if (lastApplied != null)
        {
            _moreActionsPopup.AddItem($"[⇧L]   ◎ Show last applied: {lastApplied}", (int)ShowLastAppliedMenuId);
            int showIdx = _moreActionsPopup.GetItemIndex((int)ShowLastAppliedMenuId);
            _moreActionsPopup.SetItemMetadata(showIdx, "InspectionFocus.ShowLastApplied");
            _moreActionsPopup.SetItemTooltip(showIdx, "Bring the editor forward with the code the last Apply wrote selected (Shift+L)");
        }

        if (canApplyAndShow)
        {
            _moreActionsPopup.AddItem("⤴      Apply & see", (int)DirectApplyAndShowMenuId);
            int applySeeIdx = _moreActionsPopup.GetItemIndex((int)DirectApplyAndShowMenuId);
            _moreActionsPopup.SetItemMetadata(applySeeIdx, "InspectionFocus.DirectApplyAndShow");
            _moreActionsPopup.SetItemTooltip(applySeeIdx, "Apply this change directly, then bring the editor forward on it");
        }

        if (canReArm)
        {
            _moreActionsPopup.AddItem($"{SymbolGlyphs.Locate}      Re-arm & Locate", (int)ReArmMenuId);
            int reArmIdx = _moreActionsPopup.GetItemIndex((int)ReArmMenuId);
            _moreActionsPopup.SetItemMetadata(reArmIdx, "InspectionFocus.ReArm");
            _moreActionsPopup.SetItemTooltip(reArmIdx, "Re-arm & locate this already-applied change in the editor (e.g. after undoing an edit)");

            _moreActionsPopup.AddItem("↻      Re-Apply", (int)ReDirectApplyMenuId);
            int reApplyIdx = _moreActionsPopup.GetItemIndex((int)ReDirectApplyMenuId);
            _moreActionsPopup.SetItemMetadata(reApplyIdx, "InspectionFocus.ReDirectApply");
            _moreActionsPopup.SetItemDisabled(reApplyIdx, !canReDirectApply);
            _moreActionsPopup.SetItemTooltip(reApplyIdx, mut.ReDirectApplyToolTip);
        }

        if (!mut.IsReadOnly)
        {
            _moreActionsPopup.AddItem("[M]    ✓ Mark Done", (int)MarkDoneMenuId);
            int markIdx = _moreActionsPopup.GetItemIndex((int)MarkDoneMenuId);
            _moreActionsPopup.SetItemMetadata(markIdx, "InspectionFocus.MarkDone");
            _moreActionsPopup.SetItemDisabled(markIdx, !canMarkDone);
            _moreActionsPopup.SetItemTooltip(markIdx, WonderBuild.Presentation.Common.MutationHints.MarkDone);

            _moreActionsPopup.AddItem("[Del]  ✕ Discard", (int)DiscardMenuId);
            int discardIdx = _moreActionsPopup.GetItemIndex((int)DiscardMenuId);
            _moreActionsPopup.SetItemMetadata(discardIdx, "InspectionFocus.Reject");
            _moreActionsPopup.SetItemDisabled(discardIdx, !canDiscard);
            _moreActionsPopup.SetItemTooltip(discardIdx, "Discard/reject this mutation and exclude it from staging (Del or X)");
        }

        _moreActionsBtn.Visible = _moreActionsPopup.ItemCount > 0;
    }
}
