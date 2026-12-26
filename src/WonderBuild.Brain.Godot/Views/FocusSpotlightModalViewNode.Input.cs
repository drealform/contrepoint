using Godot;
using WonderBuild.Brain.Godot.Effects;
using WonderBuild.Brain.Godot.Themes;
using WonderBuild.Brain.Godot.Views.Components;
using WonderBuild.Presentation.Common;
using WonderBuild.Presentation.Staging.ViewModels.Components;

namespace WonderBuild.Brain.Godot.Views;

/// <summary>Footer wiring and button/menu input handlers.</summary>
public partial class FocusSpotlightModalViewNode : Control
{
    private void WireFooter()
    {
        _infoBadge.MouseDefaultCursorShape = CursorShape.Help;
        _infoBadge.TooltipText = BuildShortcutTooltip(DefaultHotkeyHintText);

        GodotStyleFactory.ApplyWpfButton(_prevBtn, WpfButtonKind.Secondary, padX: 10, fontSize: 12, font: GodotFonts.Bold);
        _prev = new GodotKeycapButton(
            _prevBtn, "◀ ", WpfColors.TextMuted, 9, WpfColors.TextPrimary, 12, padX: 10);
        _prev.SetText("Prev");
        WireButton(_prevBtn, OnPrevPressed);

        GodotStyleFactory.ApplyWpfButton(_nextBtn, WpfButtonKind.Secondary, padX: 10, fontSize: 12, font: GodotFonts.Bold);
        _next = new GodotKeycapButton(
            _nextBtn, "Next ", WpfColors.TextPrimary, 12, WpfColors.TextMuted, 9, padX: 10,
            leadFont: GodotFonts.Bold);
        _next.SetText("▶");
        WireButton(_nextBtn, OnNextPressed);

        GodotStyleFactory.ApplyWpfButton(_peekBtn, WpfButtonKind.Secondary, padX: 10, fontSize: 12, font: GodotFonts.Bold);
        _peek = new GodotKeycapButton(
            _peekBtn, "[L] ", WpfColors.TextMuted, 10, WpfColors.TextPrimary, 12, padX: 10,
            leadFont: GodotFonts.Mono);
        _peek.SetText("⌖ Peek");
        WireButton(_peekBtn, OnPeekPressed);

        GodotStyleFactory.ApplyWpfButton(_retryBtn, WpfButtonKind.Primary, padX: 18, fontSize: 12, font: GodotFonts.Bold);
        _retry = new GodotKeycapButton(
            _retryBtn, string.Empty, new Color(WpfColors.PrimaryButtonForeground, 0.85f), 12, WpfColors.PrimaryButtonForeground, 12, padX: 18);
        _retry.SetText("Retry");
        WireButton(_retryBtn, OnRetryPressed);

        GodotStyleFactory.ApplyWpfButton(_disarmBtn, WpfButtonKind.Secondary, padX: 14, fontSize: 12, font: GodotFonts.Bold);
        ApplyFixedFontColor(_disarmBtn, WpfColors.AccentWarning);
        WireButton(_disarmBtn, OnDisarmPressed);

        GodotStyleFactory.ApplyWpfButton(_locateAndCopyBtn, WpfButtonKind.Primary, padX: 16, fontSize: 13, font: GodotFonts.Bold);
        _locate = new GodotKeycapButton(
            _locateAndCopyBtn, "[Space] ", new Color(WpfColors.PrimaryButtonForeground, 0.85f), 11, WpfColors.PrimaryButtonForeground, 13,
            padX: 16, leadFont: GodotFonts.Mono, minWidth: 140f);
        _locate.SetText("Arm & Locate");
        SoftenLocateButton();
        WireButton(_locateAndCopyBtn, OnLocateAndCopyPressed);

        WireDirectApplyButton();
        WireMoreActionsMenu();
    }

    private void WireDirectApplyButton()
    {
        GodotStyleFactory.ApplyWpfButton(_directApplyBtn, WpfButtonKind.Secondary, padX: 12, fontSize: 12, font: GodotFonts.Bold);
        LineIconTextures.SetButtonIcon(_directApplyBtn, LineIcons.WaxSeal);
        _directApplyProgressFill.Color = WpfColors.HoldProgressFill;
        _directApplyBtn.ButtonDown += OnDirectApplyButtonDown;
        _directApplyBtn.ButtonUp += OnDirectApplyButtonUp;
        _directApplyBtn.MouseExited += OnDirectApplyMouseExited;
        _vfxTeardowns.Add(GodotVfxHelper.AttachButtonJuice(_directApplyBtn));
    }

    private void WireMoreActionsMenu()
    {
        GodotStyleFactory.ApplyWpfButton(_moreActionsBtn, WpfButtonKind.Overflow, padX: 0, cornerRadius: 4, fontSize: 16, font: GodotFonts.Bold);

        _moreActionsPopup = _moreActionsBtn.GetPopup()
            ?? throw new InvalidOperationException("MoreActionsButton has no PopupMenu.");
        GodotStyleFactory.ApplyPopupMenuStyle(_moreActionsPopup);
        _moreActionsPopup.MinSize = new Vector2I(195, 0);
        _moreActionsPopup.AddItem("?      Ask about this", (int)AskMenuId);
        _moreActionsPopup.SetItemMetadata(_moreActionsPopup.GetItemIndex((int)AskMenuId), "InspectionFocus.QuickAsk");
        _moreActionsPopup.SetItemTooltip(
            _moreActionsPopup.GetItemIndex((int)AskMenuId),
            "Quick Ask about this change: a question on the side, not saved");
        _moreActionsPopup.AddItem("[M]    ✓ Mark Done", (int)MarkDoneMenuId);
        _moreActionsPopup.SetItemMetadata(_moreActionsPopup.GetItemIndex((int)MarkDoneMenuId), "InspectionFocus.MarkDone");
        _moreActionsPopup.SetItemTooltip(
            _moreActionsPopup.GetItemIndex((int)MarkDoneMenuId),
            WonderBuild.Presentation.Common.MutationHints.MarkDone);
        _moreActionsPopup.AddItem("[Del]  ✕ Discard", (int)DiscardMenuId);
        _moreActionsPopup.SetItemMetadata(_moreActionsPopup.GetItemIndex((int)DiscardMenuId), "InspectionFocus.Reject");
        _moreActionsPopup.SetItemTooltip(
            _moreActionsPopup.GetItemIndex((int)DiscardMenuId),
            "Discard/reject this mutation and exclude it from staging (Del or X)");
        _moreActionsPopup.IdPressed += OnMoreActionsMenuIdPressed;
        _vfxTeardowns.Add(GodotVfxHelper.AttachButtonJuice(_moreActionsBtn));
    }

    private void WireButton(Button btn, Action onPressed)
    {
        btn.Pressed += onPressed;
        _vfxTeardowns.Add(GodotVfxHelper.AttachButtonJuice(btn));
    }

    private static void ApplyFixedFontColor(Button btn, Color color)
    {
        btn.AddThemeColorOverride("font_color", color);
        btn.AddThemeColorOverride("font_focus_color", color);
        btn.AddThemeColorOverride("font_hover_color", color);
        btn.AddThemeColorOverride("font_pressed_color", color);
        btn.AddThemeColorOverride("font_hover_pressed_color", color);
    }

    private static string BuildShortcutTooltip(string hotkeyHint)
    {
        return $"Keyboard Shortcuts\n{hotkeyHint}\n{NavigationHintText}";
    }

    private void RebindInspectionFocusMutation()
    {
        if (_subscribedMutation != null)
        {
            if (!ReferenceEquals(_subscribedMutation, _viewModel?.InspectionFocusMutation)) CancelHeldApply();
            _subscribedMutation.PropertyChanged -= OnInspectionMutationPropertyChanged;
            _subscribedMutation = null;
        }

        if (_viewModel?.InspectionFocusMutation is InspectionFocusViewModel focusVm)
        {
            _subscribedMutation = focusVm;
            _subscribedMutation.PropertyChanged += OnInspectionMutationPropertyChanged;
        }
    }

    private void OnContextTogglePressed()
    {
        if (_viewModel?.InspectionFocusMutation is InspectionFocusViewModel mut)
        {
            mut.IsContextExpanded = _contextToggleBtn.ButtonPressed;
        }
    }

    /// <summary>
    /// Ends a hold on Direct Apply that the button can no longer end. INVARIANT: a hold applies only while its button is
    /// shown for its change. Leaving the view or moving to another change by keyboard raises no button-up, and the
    /// hold's timer runs in the change's view model, so it would apply the change after the user left it.
    /// </summary>
    private void CancelHeldApply() => _subscribedMutation?.CancelDirectApply();

    private void OnDirectApplyButtonDown()
    {
        if (_directApplyBtn.Disabled) return;
        _subscribedMutation?.BeginDirectApply();
    }

    private void OnDirectApplyButtonUp()
    {
        _subscribedMutation?.CancelDirectApply();
    }

    private void OnDirectApplyMouseExited()
    {
        _subscribedMutation?.CancelDirectApply();
    }

    private void OnMoreActionsMenuIdPressed(long id)
    {
        switch (id)
        {
            case MarkDoneMenuId:
                OnMarkDonePressed();
                break;
            case DiscardMenuId:
                OnDiscardPressed();
                break;
            case AskMenuId:
                if (_viewModel?.AskAboutThisCommand.CanExecute(null) == true) _viewModel.AskAboutThisCommand.Execute(null);
                break;
            case ReArmMenuId:
                if (_viewModel?.ReArmCommand.CanExecute(null) == true) _viewModel.ReArmCommand.Execute(null);
                break;
            case ReDirectApplyMenuId:
                if (_viewModel?.ReDirectApplyCommand.CanExecute(null) == true) _viewModel.ReDirectApplyCommand.Execute(null);
                break;
            case ShowLastAppliedMenuId:
                if (_viewModel?.ShowLastAppliedCommand.CanExecute(null) == true) _viewModel.ShowLastAppliedCommand.Execute(null);
                break;
            case DirectApplyAndShowMenuId:
                if (_viewModel?.DirectApplyAndShowCommand.CanExecute(null) == true) _viewModel.DirectApplyAndShowCommand.Execute(null);
                break;
        }
    }

    private void OnClosePressed()
    {
        if (_viewModel?.ExitFocusModeCommand.CanExecute(null) == true)
        {
            _viewModel.ExitFocusModeCommand.Execute(null);
        }
    }

    private void OnPrevPressed()
    {
        if (_viewModel?.NavigatePreviousMutationCommand.CanExecute(null) == true)
        {
            _viewModel.NavigatePreviousMutationCommand.Execute(null);
        }
    }

    private void OnNextPressed()
    {
        if (_viewModel?.NavigateNextMutationCommand.CanExecute(null) == true)
        {
            _viewModel.NavigateNextMutationCommand.Execute(null);
        }
    }

    private void OnPeekPressed()
    {
        if (_viewModel?.PeekInEditorCommand.CanExecute(null) == true)
        {
            _viewModel.PeekInEditorCommand.Execute(null);
        }
    }

    private void OnRetryPressed()
    {
        if (_viewModel?.RetryFocusMutationCommand.CanExecute(null) == true)
        {
            _viewModel.RetryFocusMutationCommand.Execute(null);
        }
    }

    private void OnDiscardPressed()
    {
        if (_viewModel?.DiscardCommand.CanExecute(null) == true)
        {
            GodotVfxHelper.PlayCardShake(_modalCard, 6.0f);
            _viewModel.DiscardCommand.Execute(null);
        }
    }

    private void OnDisarmPressed()
    {
        if (_viewModel?.DisarmCommand.CanExecute(null) == true)
        {
            _viewModel.DisarmCommand.Execute(null);
        }
    }

    private void OnMarkDonePressed()
    {
        if (_viewModel?.MarkDoneCommand.CanExecute(null) == true)
        {
            GodotVfxHelper.SpawnParticleBurst(
                _modalCard,
                _modalCard.Size / 2.0f,
                WpfColors.AccentSuccess,
                GodotStyleFactory.ParseHex("#D4AF37"),
                32,
                0.8f);
            _viewModel.MarkDoneCommand.Execute(null);
        }
    }

    private void OnLocateAndCopyPressed()
    {
        if (_viewModel?.LocateAndCopyCommand.CanExecute(null) == true)
        {
            GodotVfxHelper.SpawnParticleBurst(
                _modalCard,
                _modalCard.Size / 2.0f,
                GodotStyleFactory.ParseHex("#38BDF8"),
                WpfColors.AccentSuccess,
                26,
                0.7f);
            _viewModel.LocateAndCopyCommand.Execute(null);
        }
    }
}
