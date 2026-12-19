using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using System.Windows.Input;
using Godot;
using WonderBuild.Brain.Godot.Common;
using WonderBuild.Brain.Godot.Themes;
using WonderBuild.Core.Llm;
using WonderBuild.Presentation.Services;
using WonderBuild.Presentation.ViewModels;
using WonderBuild.Presentation.ViewModels.Components;

namespace WonderBuild.Brain.Godot.Views;

/// <summary>Node validation, style cache and theme styling of the prompt bar.</summary>
public partial class PromptBarViewNode
{
    private void ValidateExportedNodes()
    {
        ArgumentNullException.ThrowIfNull(_promptContainer);
        ArgumentNullException.ThrowIfNull(_promptTextEdit);
        ArgumentNullException.ThrowIfNull(_promptCollapseBtn);
        ArgumentNullException.ThrowIfNull(_modeHeaderRow);
        ArgumentNullException.ThrowIfNull(_bottomRow);
        ArgumentNullException.ThrowIfNull(_taskModeBtn);
        ArgumentNullException.ThrowIfNull(_bugModeBtn);
        ArgumentNullException.ThrowIfNull(_askModeBtn);
        ArgumentNullException.ThrowIfNull(_planModeBtn);
        ArgumentNullException.ThrowIfNull(_attachBtn);
        ArgumentNullException.ThrowIfNull(_openFileDivider);
        ArgumentNullException.ThrowIfNull(_openFileBtn);
        ArgumentNullException.ThrowIfNull(_contextRing);
        ArgumentNullException.ThrowIfNull(_attachmentTrayRow);
        ArgumentNullException.ThrowIfNull(_attachmentChipsContainer);
        ArgumentNullException.ThrowIfNull(_phase0CheckBox);
        ArgumentNullException.ThrowIfNull(_phase2CheckBox);
        ArgumentNullException.ThrowIfNull(_scopeMenuButton);
        ArgumentNullException.ThrowIfNull(_modelEffortBtn);
        ArgumentNullException.ThrowIfNull(_modelEffortProfileLabel);
        ArgumentNullException.ThrowIfNull(_modelEffortLevelLabel);
        ArgumentNullException.ThrowIfNull(_workingSpinner);
        ArgumentNullException.ThrowIfNull(_statusLabel);
        ArgumentNullException.ThrowIfNull(_hydrationFilesBtn);
        ArgumentNullException.ThrowIfNull(_focusFirstBtn);
        ArgumentNullException.ThrowIfNull(_focusFirstGlyph);
        ArgumentNullException.ThrowIfNull(_dictateBtn);
        ArgumentNullException.ThrowIfNull(_dictationStatusLabel);
        ArgumentNullException.ThrowIfNull(_sendBtn);
        ArgumentNullException.ThrowIfNull(_stopBtn);

        _modeSegments = _taskModeBtn.GetParent<Control>() ?? throw new InvalidOperationException("Task mode button has no segment container.");
    }

    private void BuildStyleCache()
    {
        _containerIdleStyle = GodotStyleFactory.CreateBox(WpfColors.PanelBackground, WpfColors.BorderMuted, 8, 10, 8);
        _containerFocusStyle = GodotStyleFactory.CreateBox(WpfColors.PanelBackground, WpfColors.AccentPrimary, 8, 10, 8);
        _segmentIdleStyle = GodotStyleFactory.CreateBox(Colors.Transparent, Colors.Transparent, 4, 10, 2);
        _segmentHoverStyle = GodotStyleFactory.CreateBox(WpfColors.SecondaryButtonHover, Colors.Transparent, 4, 10, 2);
        _segmentTaskStyle = GodotStyleFactory.CreateBox(WpfColors.PrimaryButtonBackground, WpfColors.PrimaryButtonBorder, 4, 10, 2);
        _segmentAskStyle = GodotStyleFactory.CreateBox(AskActiveBg, WpfColors.AccentSuccess, 4, 10, 2);
        _segmentPlanStyle = GodotStyleFactory.CreateBox(PlanActiveBg, PlanActiveBorder, 4, 10, 2);
        _segmentBugStyle = GodotStyleFactory.CreateBox(BugActiveBg, BugActiveBorder, 4, 10, 2);
    }

    private void ApplyStaticChrome()
    {
        // The status line is truncated; Read speaks the full status kept in the tooltip.
        _statusLabel.EnableTextContextMenu(() => string.IsNullOrEmpty(_statusLabel.TooltipText) ? _statusLabel.Text : _statusLabel.TooltipText);

        // Right after the Plan/Task/Ask switch, before Quick.
        _askContextOption = new OptionButton
        {
            Name = "AskContextOption",
            Visible = false,
            FitToLongestItem = false,
            ClipText = true,
            CustomMinimumSize = new Vector2(74, 0),
            SizeFlagsHorizontal = SizeFlags.ShrinkBegin,
            SizeFlagsVertical = SizeFlags.ShrinkCenter
        };
        _askContextOption.WithAutomationId("Prompt.AskContext", "Ask context");
        _askContextOption.SetAppFontSize(11);
        _modeHeaderRow.AddChild(_askContextOption);
        _modeHeaderRow.MoveChild(_askContextOption, _scopeMenuButton.GetIndex());

        // Plan only, in the same place: "Tasks: Direction | Exact".
        _planTaskStyleChip = new HBoxContainer
        {
            Name = "PlanTaskPromptStyleChip",
            Visible = false,
            SizeFlagsHorizontal = SizeFlags.ShrinkBegin,
            SizeFlagsVertical = SizeFlags.ShrinkCenter
        };
        _planTaskStyleChip.AddThemeConstantOverride("separation", 4);
        _planTaskStyleLabel = new Label { Text = "Tasks:", VerticalAlignment = VerticalAlignment.Center, MouseFilter = MouseFilterEnum.Pass };
        _planTaskStyleLabel.SetAppFontSize(11);
        _planTaskStyleOption = new OptionButton
        {
            Name = "PlanTaskPromptStyleOption",
            FitToLongestItem = false,
            ClipText = true,
            CustomMinimumSize = new Vector2(82, 0),
            SizeFlagsHorizontal = SizeFlags.ShrinkBegin,
            SizeFlagsVertical = SizeFlags.ShrinkCenter
        };
        _planTaskStyleOption.WithAutomationId("Prompt.PlanTaskPromptStyle", "Task prompts");
        _planTaskStyleOption.SetAppFontSize(11);
        _planTaskStyleChip.AddChild(_planTaskStyleLabel);
        _planTaskStyleChip.AddChild(_planTaskStyleOption);
        _modeHeaderRow.AddChild(_planTaskStyleChip);
        _modeHeaderRow.MoveChild(_planTaskStyleChip, _scopeMenuButton.GetIndex());

        _craftStubChip = new PanelContainer
        {
            Name = "CraftStubChip",
            Visible = false,
            SizeFlagsHorizontal = SizeFlags.ShrinkBegin,
            SizeFlagsVertical = SizeFlags.ShrinkCenter
        };
        _craftStubCheckBox = new CheckBox
        {
            Name = "CraftStubCheckBox",
            Text = "Craft stub",
            TooltipText = "Craftsman's Stub: scaffolds surrounding types and wiring while leaving the core algorithmic method body stubbed for you to write (resets after a completed run).",
            SizeFlagsHorizontal = SizeFlags.ShrinkBegin,
            SizeFlagsVertical = SizeFlags.ShrinkCenter,
            FocusMode = FocusModeEnum.None
        };
        _craftStubCheckBox.WithAutomationId("Prompt.CraftStub", "Craft stub");
        _craftStubCheckBox.SetAppFontSize(11);
        _craftStubChip.AddChild(_craftStubCheckBox);
        _modeHeaderRow.AddChild(_craftStubChip);
        _modeHeaderRow.MoveChild(_craftStubChip, _scopeMenuButton.GetIndex());

        _dictateBtn.AddThemeFontOverride("font", GodotFonts.SemiBold);
        _sendBtn.AddThemeFontOverride("font", GodotFonts.SemiBold);

        ApplyTheme();
    }

    public void ApplyTheme()
    {
        BuildStyleCache();
        _promptContainer.AddThemeStyleboxOverride("panel", _promptTextEdit.HasFocus() ? _containerFocusStyle : _containerIdleStyle);
        ApplyPromptInputChrome();

        if (_modeSegments.GetParent() is PanelContainer modeSegmentsPanel)
        {
            modeSegmentsPanel.AddThemeStyleboxOverride("panel",
                GodotStyleFactory.CreateBox(WpfColors.ControlDarkBackground, WpfColors.BorderMuted, 6, 2, 2));
        }
        if (_attachBtn.GetParent()?.GetParent() is PanelContainer attachPill)
        {
            attachPill.AddThemeStyleboxOverride("panel",
                GodotStyleFactory.CreateBox(WpfColors.SecondaryButtonBackground, WpfColors.BorderMuted, 4, 1, 1));
        }
        if (_attachBtn.GetParent()?.GetNodeOrNull<VSeparator>("PillDivider") is { } pillDivider)
        {
            pillDivider.AddThemeStyleboxOverride("separator", new StyleBoxLine
            {
                Color = WpfColors.BorderMuted,
                GrowBegin = -4.0f,
                GrowEnd = -4.0f,
                Vertical = true
            });
        }

        GodotStyleFactory.ApplyWpfButton(_attachBtn, WpfButtonKind.PillSegment, 0);
        GodotStyleFactory.ApplyWpfButton(_openFileBtn, WpfButtonKind.PillSegment, 7);
        _contextRing.ApplyTheme();
        ApplyContextPopupTheme();
        _modelEffortPicker?.ApplyTheme();
        GodotStyleFactory.ApplyWpfButton(_scopeMenuButton, WpfButtonKind.Secondary, 6, 2);
        _scopeButtonContent.Lead.AddThemeColorOverride("font_color", WpfColors.AccentWarning);
        _scopeButtonContent.Main.AddThemeColorOverride("font_color", WpfColors.TextPrimary);
        _problemsPill?.ApplyTheme();

        foreach (var check in new[] { _phase0CheckBox, _phase2CheckBox })
        {
            check.AddThemeColorOverride("font_color", WpfColors.TextMuted);
            check.AddThemeColorOverride("font_hover_color", WpfColors.TextPrimary);
            check.AddThemeColorOverride("font_pressed_color", WpfColors.TextPrimary);
            check.AddThemeColorOverride("font_hover_pressed_color", WpfColors.TextPrimary);
        }

        GodotStyleFactory.ApplyWpfButton(_focusFirstBtn, WpfButtonKind.Secondary, 0, 0);
        _focusFirstGlyph.GlyphColor = WpfColors.AccentPrimary;
        GodotStyleFactory.ApplyWpfButton(
            _dictateBtn, _dictatingButtonActive ? WpfButtonKind.Danger : WpfButtonKind.Secondary, 0, 0);
        _dictationStatusLabel.AddThemeColorOverride("font_color", WpfColors.TextMuted);
        _scopePicker?.ApplyTheme();
        if (_askContextOption != null)
        {
            GodotStyleFactory.ApplyWpfButton(_askContextOption, WpfButtonKind.Secondary, 6, 2);
            PopupMenu askContextPopup = _askContextOption.GetPopup();
            ApplyScopePopupChrome(askContextPopup);
            askContextPopup.HideOnItemSelection = true;
            askContextPopup.HideOnCheckableItemSelection = true;
            _askContextDirty = true;
            _planTaskStyleDirty = true;
        }
        if (_planTaskStyleOption != null)
        {
            GodotStyleFactory.ApplyWpfButton(_planTaskStyleOption, WpfButtonKind.Secondary, 6, 2);
            PopupMenu planTaskStylePopup = _planTaskStyleOption.GetPopup();
            ApplyScopePopupChrome(planTaskStylePopup);
            planTaskStylePopup.HideOnItemSelection = true;
            planTaskStylePopup.HideOnCheckableItemSelection = true;
            _planTaskStyleLabel.AddThemeColorOverride("font_color", WpfColors.TextMuted);
            _planTaskStyleDirty = true;
        }
        if (_craftStubChip != null && _craftStubCheckBox != null)
        {
            _craftStubChip.AddThemeStyleboxOverride("panel",
                GodotStyleFactory.CreateBox(WpfColors.ControlDarkBackground, WpfColors.BorderMuted, 4, 6, 1));
            _craftStubCheckBox.AddThemeColorOverride("font_color", WpfColors.TextBright);
            _craftStubCheckBox.AddThemeColorOverride("font_hover_color", WpfColors.TextBright);
            _craftStubCheckBox.AddThemeColorOverride("font_pressed_color", WpfColors.TextBright);
            _craftStubCheckBox.AddThemeColorOverride("font_hover_pressed_color", WpfColors.TextBright);
            _craftStubDirty = true;
        }

        bool light = WpfColors.IsLightTheme;
        GodotStyleFactory.ApplyButtonTheme(
            _hydrationFilesBtn,
            GodotStyleFactory.ParseHex(light ? "#CCFBF1" : "#162A28"),
            GodotStyleFactory.ParseHex(light ? "#0F766E" : "#4EC9B0"),
            GodotStyleFactory.ParseHex(light ? "#0F766E" : "#A5D6A7"),
            cornerRadius: 3,
            padX: 8,
            padY: 2);

        ApplyCircleButton(_sendBtn, SendNormal, SendHover, SendPressed, WpfColors.ControlDarkDisabled, WpfColors.TextDisabled);
        ApplyCircleButton(_stopBtn, StopNormal, StopHover, StopPressed, StopNormal, Colors.White);

        if (_attachmentTray != null)
        {
            RebuildAttachmentChips();
        }
        if (_agentConfig != null)
        {
            _appliedPromptType = null;
            RefreshModeChrome();
        }
    }

    private void ApplyPromptInputChrome()
    {
        var inputStyle = new StyleBoxEmpty
        {
            ContentMarginLeft = PromptPadding,
            ContentMarginTop = PromptPadding,
            ContentMarginRight = PromptPadding,
            ContentMarginBottom = PromptPadding
        };
        _promptTextEdit.AddThemeStyleboxOverride("normal", inputStyle);
        _promptTextEdit.AddThemeStyleboxOverride("focus", inputStyle);
        _promptTextEdit.AddThemeStyleboxOverride("read_only", inputStyle);
        _promptTextEdit.AddThemeColorOverride("font_color", WpfColors.TextBright);
        _promptTextEdit.AddThemeColorOverride("font_placeholder_color", WpfColors.TextMuted);
        _promptTextEdit.AddThemeColorOverride("caret_color", WpfColors.AccentPrimary);
        _promptTextEdit.AddThemeColorOverride("background_color", Colors.Transparent);
        _promptTextEdit.CustomMinimumSize = new Vector2(0, PromptMinHeight);

        _promptCollapseBtn.AddThemeColorOverride("font_color", WpfColors.TextMuted);
        _promptCollapseBtn.AddThemeColorOverride("font_hover_color", WpfColors.TextBright);
        _promptCollapseBtn.AddThemeColorOverride("font_pressed_color", WpfColors.AccentPrimary);
        _promptCollapseBtn.SetAppFontSize(15);
    }

    private static void ApplyScopePopupChrome(PopupMenu popup)
    {
        popup.GuiSnapControlsToPixels = true;
        popup.Oversampling = true;
        popup.AddThemeStyleboxOverride("panel", GodotStyleFactory.CreateBox(WpfColors.SurfaceBackground, WpfColors.BorderDark, 4, 8, 8));
        popup.AddThemeStyleboxOverride("hover", GodotStyleFactory.CreateBox(WpfColors.SecondaryButtonHover, WpfColors.AccentPrimary, 3, 6, 0));
        popup.AddThemeColorOverride("font_color", WpfColors.TextBright);
        popup.AddThemeColorOverride("font_hover_color", WpfColors.TextBright);
        popup.AddThemeColorOverride("font_disabled_color", WpfColors.TextMuted);
        popup.AddThemeColorOverride("font_separator_color", WpfColors.AccentLight);
        popup.SetAppFontSize(11);
        popup.AddThemeConstantOverride("v_separation", 8);
        popup.HideOnCheckableItemSelection = false;
        popup.HideOnItemSelection = false;
    }

    private static void ApplyCircleButton(Button button, Color normal, Color hover, Color pressed, Color disabledBg, Color disabledFg)
    {
        GodotStyleFactory.ApplyButtonStates(
            button,
            GodotStyleFactory.CreateBox(normal, normal, 15, 0, 0, 0),
            GodotStyleFactory.CreateBox(hover, hover, 15, 0, 0, 0),
            GodotStyleFactory.CreateBox(pressed, pressed, 15, 0, 0, 0),
            GodotStyleFactory.CreateBox(disabledBg, disabledBg, 15, 0, 0, 0),
            Colors.White,
            Colors.White,
            disabledFg);
    }
}
