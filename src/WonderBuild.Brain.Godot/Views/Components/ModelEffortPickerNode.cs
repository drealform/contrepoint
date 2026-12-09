using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
using Godot;
using WonderBuild.Brain.Godot.Common;
using WonderBuild.Brain.Godot.Effects;
using WonderBuild.Brain.Godot.Themes;
using WonderBuild.Presentation.Abstractions;

namespace WonderBuild.Brain.Godot.Views.Components;

/// <summary>
/// The model and reasoning-effort picker: a chip (profile and effort) and its popup (the profiles, the effort slider,
/// Ctrl+T), bound to an <see cref="IModelChoice"/>: the prompt bar's choice (the app's active profile) or Quick Ask's
/// own (docs/quick-ask.md, QA-5). The host gives it a chip (the prompt bar's comes from its scene; <see cref="CreateChip"/>
/// makes one), says when choosing is allowed, and routes Ctrl+T to <see cref="CycleReasoningLevel"/>.
/// </summary>
public sealed partial class ModelEffortPickerNode : Node
{
    private const float PopupWidth = 236.0f;
    private const float MaxModelListHeight = 180.0f;
    private const float PopupOffset = 6.0f;

    private readonly List<Action> _rowTeardowns = new();
    private readonly List<Action> _teardowns = new();

    private Button _chip = null!;
    private Label _profileLabel = null!;
    private Label _levelLabel = null!;
    private Control _chipContent = null!;
    private PopupPanel _popup = null!;
    private Label _modelsHeaderLabel = null!;
    private HSeparator _popupDivider = null!;
    private Label _effortHeaderLabel = null!;
    private ScrollContainer _modelListScroll = null!;
    private VBoxContainer _modelList = null!;
    private Label _effortValueLabel = null!;
    private Button _cycleEffortBtn = null!;
    private PromptBarEffortSlider _effortSlider = null!;
    private StyleBoxFlat _rowStyle = null!;
    private StyleBoxFlat _rowHoverStyle = null!;

    private IModelChoice? _choice;
    private Func<bool> _canChoose = () => true;
    private bool _isAttached;

    /// <summary>A chip like the prompt bar's: the profile name, then the effort level, in a toggle button.</summary>
    public static (Button Chip, Label ProfileLabel, Label LevelLabel) CreateChip()
    {
        var chip = new Button { ToggleMode = true, FocusMode = Control.FocusModeEnum.None, CustomMinimumSize = new Vector2(170, 26) };
        var row = new HBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        row.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        row.AddThemeConstantOverride("separation", 6);
        var profile = new Label { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, ClipText = true, MouseFilter = Control.MouseFilterEnum.Ignore };
        profile.SetAppFontSize(11);
        profile.AddThemeColorOverride("font_color", WpfColors.TextBright);
        var level = new Label { MouseFilter = Control.MouseFilterEnum.Ignore };
        level.SetAppFontSize(11);
        level.AddThemeColorOverride("font_color", WpfColors.TextMuted);
        row.AddChild(profile);
        row.AddChild(level);
        var margin = new MarginContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        margin.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        margin.AddThemeConstantOverride("margin_left", 8);
        margin.AddThemeConstantOverride("margin_right", 8);
        margin.AddChild(row);
        chip.AddChild(margin);
        return (chip, profile, level);
    }

    /// <summary>Takes over <paramref name="chip"/> and its labels: their look, the popup they open. Called once.</summary>
    public void Attach(Button chip, Label profileLabel, Label levelLabel)
    {
        if (_isAttached) throw new InvalidOperationException("The model/effort picker is already attached to a chip.");
        ArgumentNullException.ThrowIfNull(chip);
        _chip = chip.WithAutomationId("ModelEffort.Open", "Model and reasoning effort");
        _profileLabel = profileLabel ?? throw new ArgumentNullException(nameof(profileLabel));
        _levelLabel = levelLabel ?? throw new ArgumentNullException(nameof(levelLabel));
        _chipContent = _profileLabel.GetParent<Control>() ?? throw new InvalidOperationException("The model/effort labels have no content container.");
        _isAttached = true;

        _rowStyle = GodotStyleFactory.CreateBox(Colors.Transparent, Colors.Transparent, 0, 12, 6, 0);
        _profileLabel.AddThemeFontOverride("font", GodotFonts.SemiBold);
        BuildPopup();
        ApplyTheme();

        _chip.Toggled += OnChipToggled;
        _popup.PopupHide += OnPopupHide;
        _cycleEffortBtn.Pressed += CycleReasoningLevel;
        _effortSlider.IndexCommitted += OnEffortSliderCommitted;
        _teardowns.Add(GodotVfxHelper.AttachButtonJuice(_chip));
    }

    /// <summary>Shows and edits <paramref name="choice"/>; <paramref name="canChoose"/> says when a change is allowed now.</summary>
    public void Bind(IModelChoice choice, Func<bool>? canChoose = null)
    {
        ArgumentNullException.ThrowIfNull(choice);
        if (!_isAttached) throw new InvalidOperationException("Attach the picker to a chip before binding it.");
        Unbind();

        int levelCount = choice.AvailableReasoningLevels.Count;
        if (levelCount < 2)
        {
            throw new InvalidOperationException($"Reasoning effort slider requires at least 2 levels (found {levelCount}).");
        }

        _effortSlider.StepCount = levelCount;
        _choice = choice;
        _canChoose = canChoose ?? (() => true);
        _choice.PropertyChanged += OnChoiceChanged;
        _choice.AvailableProfiles.CollectionChanged += OnProfilesChanged;
        _choice.AvailableReasoningLevels.CollectionChanged += OnReasoningLevelsChanged;
        Refresh();
    }

    public void Unbind()
    {
        if (_choice != null)
        {
            _choice.PropertyChanged -= OnChoiceChanged;
            _choice.AvailableProfiles.CollectionChanged -= OnProfilesChanged;
            _choice.AvailableReasoningLevels.CollectionChanged -= OnReasoningLevelsChanged;
            _choice = null;
        }

        RunTeardowns(_rowTeardowns);
    }

    /// <summary>The chip is pressable, or dimmed and disabled (e.g. while a prompt runs).</summary>
    public void SetEnabled(bool enabled)
    {
        if (!_isAttached) return;
        _chip.Disabled = !enabled;
        _chipContent.Modulate = enabled ? Colors.White : new Color(1f, 1f, 1f, 0.45f);
    }

    /// <summary>The next effort level (Ctrl+T), when choosing is allowed.</summary>
    public void CycleReasoningLevel()
    {
        if (_choice != null && _canChoose()) _choice.CycleReasoningLevelCommand.Execute(null);
    }

    public override void _ExitTree()
    {
        Unbind();
        if (_isAttached)
        {
            _chip.Toggled -= OnChipToggled;
            _popup.PopupHide -= OnPopupHide;
            _cycleEffortBtn.Pressed -= CycleReasoningLevel;
            _effortSlider.IndexCommitted -= OnEffortSliderCommitted;
        }

        RunTeardowns(_teardowns);
        if (GodotObject.IsInstanceValid(_popup)) _popup.Theme = null;
        base._ExitTree();
    }

    /// <summary>Colours the chip and popup for the active <see cref="WpfColors"/> theme.</summary>
    public void ApplyTheme()
    {
        if (!_isAttached) return;
        _popup.Theme = GetWindow()?.Theme;

        GodotStyleFactory.ApplyWpfButton(_chip, WpfButtonKind.Secondary, 6, 2);
        _profileLabel.AddThemeColorOverride("font_color", WpfColors.TextBright);
        _levelLabel.AddThemeColorOverride("font_color", WpfColors.TextMuted);
        _rowHoverStyle = GodotStyleFactory.CreateBox(WpfColors.SecondaryButtonHover, Colors.Transparent, 0, 12, 6, 0);

        _popup.AddThemeStyleboxOverride("panel", GodotStyleFactory.CreateBox(WpfColors.SurfaceBackground, WpfColors.BorderMuted, 8, 0, 8));
        _modelsHeaderLabel.AddThemeColorOverride("font_color", WpfColors.TextMuted);
        _effortHeaderLabel.AddThemeColorOverride("font_color", WpfColors.TextMuted);
        _effortValueLabel.AddThemeColorOverride("font_color", WpfColors.TextBright);
        _popupDivider.AddThemeStyleboxOverride("separator", new StyleBoxLine { Color = WpfColors.BorderDark, Thickness = 1 });

        Color keycapBg = WpfColors.ControlDarkBackground;
        Color keycapBorder = WpfColors.BorderMuted;
        GodotStyleFactory.ApplyButtonStates(
            _cycleEffortBtn,
            GodotStyleFactory.CreateBox(keycapBg, keycapBorder, 4, 6, 2),
            GodotStyleFactory.CreateBox(WpfColors.SecondaryButtonHover, keycapBorder, 4, 6, 2),
            GodotStyleFactory.CreateBox(WpfColors.SecondaryButtonPressed, keycapBorder, 4, 6, 2),
            GodotStyleFactory.CreateBox(keycapBg, keycapBorder, 4, 6, 2),
            WpfColors.TextMuted,
            WpfColors.TextBright,
            WpfColors.TextDisabled);
    }

    private void BuildPopup()
    {
        _popup = new PopupPanel { Name = "ModelEffortPopup", Transparent = true };

        var root = new VBoxContainer { CustomMinimumSize = new Vector2(PopupWidth, 0) };
        root.AddThemeConstantOverride("separation", 0);
        _modelsHeaderLabel = GodotStyleFactory.CreateLabel("Models", WpfColors.TextMuted, 11, GodotFonts.SemiBold);
        root.AddChild(WrapInMargin(_modelsHeaderLabel, 12, 2, 12, 4));

        _modelList = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        _modelList.AddThemeConstantOverride("separation", 0);
        _modelListScroll = new ScrollContainer { HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
        _modelListScroll.AddChild(_modelList);
        root.AddChild(_modelListScroll);
        _popupDivider = GodotStyleFactory.CreateDivider(WpfColors.BorderDark, 6, 8);
        root.AddChild(_popupDivider);
        root.AddChild(WrapInMargin(BuildEffortSection(), 12, 0, 12, 4));

        _popup.AddChild(root);
        AddChild(_popup);
    }

    private Control BuildEffortSection()
    {
        var section = new VBoxContainer();
        section.AddThemeConstantOverride("separation", 8);

        var header = new HBoxContainer();
        header.AddThemeConstantOverride("separation", 6);
        _effortHeaderLabel = GodotStyleFactory.CreateLabel("Effort", WpfColors.TextMuted, 11);
        header.AddChild(_effortHeaderLabel);
        _effortValueLabel = GodotStyleFactory.CreateLabel(string.Empty, WpfColors.TextBright, 12, GodotFonts.SemiBold);
        header.AddChild(_effortValueLabel);
        header.AddChild(new Control { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, MouseFilter = Control.MouseFilterEnum.Ignore });

        _cycleEffortBtn = new Button { Text = "Ctrl+T", TooltipText = "Cycle Reasoning Effort (Ctrl+T)", SizeFlagsVertical = Control.SizeFlags.ShrinkCenter }.WithAutomationId("ModelEffort.CycleEffort");
        _cycleEffortBtn.AddThemeFontOverride("font", GodotFonts.Mono);
        _cycleEffortBtn.SetAppFontSize(10);
        header.AddChild(_cycleEffortBtn);
        section.AddChild(header);

        _effortSlider = new PromptBarEffortSlider { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, CustomMinimumSize = new Vector2(0, 24) };
        section.AddChild(_effortSlider);
        return section;
    }

    private void OnChoiceChanged(object? sender, PropertyChangedEventArgs e) => Refresh();

    // The chosen profile's levels changed (it lacks None or Minimal): the slider gets one step per level.
    private void OnReasoningLevelsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (_choice == null || !_isAttached) return;
        _effortSlider.StepCount = Math.Max(2, _choice.AvailableReasoningLevels.Count);
        _effortSlider.QueueRedraw();
        Refresh();
    }

    private void OnProfilesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        Refresh();
        if (_popup.Visible) RebuildModelRows();
    }

    private void Refresh()
    {
        if (_choice == null || !_isAttached) return;

        string? profile = _choice.SelectedProfileName;
        _profileLabel.Text = string.IsNullOrEmpty(profile) ? "Select model" : profile;
        _profileLabel.TooltipText = _profileLabel.Text;
        _levelLabel.Text = _choice.SelectedReasoningLevel ?? string.Empty;
        _effortValueLabel.Text = _choice.SelectedReasoningLevel ?? string.Empty;
        _effortSlider.SetIndex(_choice.ReasoningSliderIndex);
    }

    private void OnEffortSliderCommitted(int index)
    {
        if (_choice == null || !_canChoose())
        {
            Refresh();
            return;
        }

        _choice.ReasoningSliderIndex = index;
    }

    private void OnChipToggled(bool isOpen)
    {
        if (!isOpen)
        {
            _popup.Hide();
            return;
        }

        if (_choice == null || !_canChoose())
        {
            _chip.SetPressedNoSignal(false);
            return;
        }

        RebuildModelRows();
        Refresh();
        float listHeight = Math.Min(MaxModelListHeight, _modelList.GetCombinedMinimumSize().Y);
        _modelListScroll.CustomMinimumSize = new Vector2(0, listHeight);

        Vector2 contentSize = _popup.GetContentsMinimumSize();
        Rect2 anchor = _chip.GetGlobalRect();
        int width = (int)Math.Ceiling(Math.Max(PopupWidth, contentSize.X));
        int height = (int)Math.Ceiling(contentSize.Y);
        _popup.Popup(new Rect2I(
            (int)anchor.Position.X,
            (int)(anchor.Position.Y - height - PopupOffset),
            width,
            height));
    }

    private void OnPopupHide()
    {
        _chip.SetPressedNoSignal(false);
        RunTeardowns(_rowTeardowns);
    }

    private void RebuildModelRows()
    {
        RunTeardowns(_rowTeardowns);
        foreach (Node child in _modelList.GetChildren())
        {
            _modelList.RemoveChild(child);
            child.QueueFree();
        }

        if (_choice == null) return;
        for (int i = 0; i < _choice.AvailableProfiles.Count; i++)
        {
            string profile = _choice.AvailableProfiles[i];
            bool isSelected = string.Equals(profile, _choice.SelectedProfileName, StringComparison.OrdinalIgnoreCase);
            _modelList.AddChild(CreateModelRow(profile, isSelected));
        }
    }

    private Button CreateModelRow(string profile, bool isSelected)
    {
        var row = new Button
        {
            Text = profile,
            TooltipText = profile,
            Alignment = HorizontalAlignment.Left,
            ClipText = true,
            TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            CustomMinimumSize = new Vector2(0, 28)
        };
        Color fg = isSelected ? WpfColors.TextBright : WpfColors.TextPrimary;
        GodotStyleFactory.ApplyButtonStates(row, _rowStyle, _rowHoverStyle, _rowHoverStyle, _rowStyle, fg, WpfColors.TextBright, WpfColors.TextDisabled);
        row.SetAppFontSize(12);
        if (isSelected)
        {
            row.AddThemeFontOverride("font", GodotFonts.SemiBold);
            var check = GodotStyleFactory.CreateLabel("✓", WpfColors.AccentSuccess, 11, GodotFonts.SemiBold);
            check.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.CenterRight, Control.LayoutPresetMode.Minsize);
            check.OffsetLeft -= 12;
            check.OffsetRight -= 12;
            row.AddChild(check);
        }

        void OnRowPressed() => OnModelRowPressed(profile);
        row.Pressed += OnRowPressed;
        _rowTeardowns.Add(() =>
        {
            if (GodotObject.IsInstanceValid(row)) row.Pressed -= OnRowPressed;
        });
        return row;
    }

    private void OnModelRowPressed(string profile)
    {
        if (_choice == null || !_canChoose()) return;

        _choice.SelectedProfileName = profile;
        RebuildModelRows();
    }

    private static MarginContainer WrapInMargin(Control content, int left, int top, int right, int bottom)
    {
        var margin = new MarginContainer();
        margin.AddThemeConstantOverride("margin_left", left);
        margin.AddThemeConstantOverride("margin_top", top);
        margin.AddThemeConstantOverride("margin_right", right);
        margin.AddThemeConstantOverride("margin_bottom", bottom);
        margin.AddChild(content);
        return margin;
    }

    private static void RunTeardowns(List<Action> teardowns)
    {
        for (int i = 0; i < teardowns.Count; i++) teardowns[i].Invoke();
        teardowns.Clear();
    }
}
