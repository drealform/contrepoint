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
    }

    private void RefreshAllDoneBanner()
    {
        bool isAllDone = _viewModel?.FocusModal?.IsAllDone == true;
        _allDoneBanner.Visible = isAllDone;
        if (isAllDone && !_wasAllDone)
        {
            GodotVfxHelper.PlayPopIn(_allDoneBanner, 0.2);
            GodotVfxHelper.SpawnParticleBurst(
                _modalCard,
                _modalCard.Size / 2.0f,
                GodotStyleFactory.ParseHex("#D4AF37"),
                WpfColors.AccentSuccess,
                48,
                1.1f);
        }
        _wasAllDone = isAllDone;
    }

    private void RefreshHeader(InspectionFocusViewModel mut)
    {
        _targetSymbolLabel.Text = mut.TargetSymbol ?? string.Empty;
        _targetSymbolLabel.TooltipText = mut.TargetSymbol ?? string.Empty;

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
        _archOverviewLabel.Text = mut.ArchitectureDescription ?? string.Empty;
        _branchContextLabel.Text = string.IsNullOrWhiteSpace(mut.AlternativeDescription) ? "Direct Plan" : mut.AlternativeDescription;

        _stateBadgeLabel.Text = mut.StateText ?? "READY";
        _stateBadgePanel.TooltipText = mut.StateToolTip ?? string.Empty;
        _stateBadgeLabel.AddThemeColorOverride("font_color", GodotStyleFactory.ParseHex(mut.StateBadgeForegroundHex));
        string badgeKey = string.Concat(mut.StateBadgeBackgroundHex, "|", mut.StateBadgeBorderHex);
        if (badgeKey != _lastStateBadgeKey)
        {
            _lastStateBadgeKey = badgeKey;
            _stateBadgePanel.AddThemeStyleboxOverride(
                "panel",
                GodotStyleFactory.CreateBadgeStyle(
                    GodotStyleFactory.ParseHex(mut.StateBadgeBackgroundHex),
                    GodotStyleFactory.ParseHex(mut.StateBadgeBorderHex),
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

        _discardedAlertPanel.Visible = mut.ShowDiscardedPrerequisiteAlert;
        string alertPrefix = mut.State == MutationState.Conflict ? "⚠ Direct Apply Failed: " : "⚠ ";
        _discardedAlertLabel.Text = $"{alertPrefix}{mut.DiscardedPrerequisiteWarning ?? "Prerequisite mutation was discarded. Verify anchor location before pasting."}";
    }

    private void RefreshCodeDiff(InspectionFocusViewModel mut)
    {
        _filePathLabel.Text = mut.FilePath ?? string.Empty;
        _filePathLabel.TooltipText = mut.FilePath ?? string.Empty;

        _anchorPanel.Visible = mut.HasAnchor;
        _anchorLabel.Text = FormatSingleLineAnchor(mut.Anchor);
        _anchorLabel.TooltipText = mut.Anchor ?? string.Empty;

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
        string signature = $"{mut.IsReadOnly}|{canAsk}|{canReArm}|{canReDirectApply}|{mut.ReDirectApplyToolTip}|{canMarkDone}|{canDiscard}";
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

    private static string FormatSingleLineAnchor(string? anchor)
    {
        if (string.IsNullOrWhiteSpace(anchor))
        {
            return string.Empty;
        }

        using var reader = new System.IO.StringReader(anchor);
        string? line;
        while ((line = reader.ReadLine()) != null)
        {
            string trimmed = line.Trim();
            if (trimmed.Length > 0)
            {
                return trimmed;
            }
        }

        return anchor.Trim();
    }
}
