using System;
using System.Collections.Generic;
using System.Windows.Input;
using Godot;
using WonderBuild.Brain.Godot.Themes;
using WonderBuild.Presentation.Architecture;

namespace WonderBuild.Brain.Godot.Views;

/// <summary>
/// Small builders shared by the Architecture tab's chrome (header, inspector, popups, overlays): labels, command
/// buttons bound to <see cref="ArchActionItem"/>, the "LLM" marker of paid actions and segmented toggle groups.
/// </summary>
internal static class ArchUi
{
    /// <summary>Out of date (<see cref="ArchStatusColors.Stale"/>) as drawn on the active theme.</summary>
    public static Color Amber => Themed(ArchStatusColors.Stale);

    /// <summary>
    /// A shared Architecture node colour (ArchStepKindColors, ArchStatusColors) as drawn on the active theme: darkened on
    /// a light one (<see cref="ArchThemeColors.ForTheme"/>).
    /// </summary>
    public static Color Themed(string hex) =>
        GodotStyleFactory.ParseHex(ArchThemeColors.ForTheme(hex, WpfColors.IsLightTheme, ArchThemeColors.IsMonochrome(WpfColors.CurrentTheme)));

    /// <summary>The hidden-links badge's fill and text on the active theme (<see cref="ArchThemeColors.LinkBadgeColors"/>).</summary>
    public static (Color Fill, Color Text) LinkBadge()
    {
        var (fill, text) = ArchThemeColors.LinkBadgeColors(WpfColors.IsLightTheme, ArchThemeColors.IsMonochrome(WpfColors.CurrentTheme));
        return (GodotStyleFactory.ParseHex(fill), GodotStyleFactory.ParseHex(text));
    }

    /// <summary>The filled Unsaved badge's fill and text on the active theme (<see cref="ArchThemeColors.InProgressChipColors"/>).</summary>
    public static (Color Fill, Color Text) InProgressChip()
    {
        var (fill, text) = ArchThemeColors.InProgressChipColors(WpfColors.IsLightTheme, ArchThemeColors.IsMonochrome(WpfColors.CurrentTheme));
        return (GodotStyleFactory.ParseHex(fill), GodotStyleFactory.ParseHex(text));
    }

    /// <summary>An edge colour (drawn the same on light and dark themes), muted on a monochrome theme where its cues allow.</summary>
    public static Color EdgeColor(string hex) =>
        GodotStyleFactory.ParseHex(ArchThemeColors.ForTheme(hex, lightTheme: false, ArchThemeColors.IsMonochrome(WpfColors.CurrentTheme)));

    public static readonly Color Red = GodotStyleFactory.ParseHex("#EF4444");

    public static bool CanExecute(ICommand? command) => command != null && command.CanExecute(null);

    public static void Execute(ICommand? command)
    {
        if (command != null && command.CanExecute(null)) command.Execute(null);
    }

    public static void OnPressed(BaseButton button, Action handler, List<Action> teardowns)
    {
        button.Pressed += handler;
        teardowns.Add(() => { if (GodotObject.IsInstanceValid(button)) button.Pressed -= handler; });
    }

    public static void RunTeardowns(List<Action> teardowns)
    {
        for (int i = 0; i < teardowns.Count; i++) teardowns[i].Invoke();
        teardowns.Clear();
    }

    public static void ClearChildren(Node parent)
    {
        foreach (Node child in parent.GetChildren())
        {
            parent.RemoveChild(child);
            child.QueueFree();
        }
    }

    public static Label Label(string text, Color color, int fontSize, Font? font = null) =>
        GodotStyleFactory.CreateLabel(text, color, fontSize, font);

    /// <summary>A single-line label that fills its row and trims with an ellipsis (full text in the tooltip).</summary>
    public static Label EllipsisLabel(string text, Color color, int fontSize, Font? font = null)
    {
        var label = GodotStyleFactory.CreateLabel(text, color, fontSize, font, Control.MouseFilterEnum.Pass);
        label.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        label.CustomMinimumSize = new Vector2(40, 0);
        label.ClipText = true;
        label.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        label.TooltipText = text;
        return label;
    }

    public static Label WrappedLabel(string text, Color color, int fontSize, Font? font = null)
    {
        var label = GodotStyleFactory.CreateLabel(text, color, fontSize, font);
        label.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        label.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        label.VerticalAlignment = VerticalAlignment.Top;
        return label;
    }

    public static Control Spacer() =>
        new Control { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, MouseFilter = Control.MouseFilterEnum.Ignore };

    public static Button PlainButton(string text, WpfButtonKind kind, Action onPressed, List<Action> teardowns, int fontSize = 11, string? toolTip = null)
    {
        var button = new Button { Text = text, FocusMode = Control.FocusModeEnum.None, TooltipText = toolTip ?? string.Empty };
        GodotStyleFactory.ApplyWpfButton(button, kind, 9, 2, 4, fontSize);
        OnPressed(button, onPressed, teardowns);
        return button;
    }

    /// <summary>
    /// A button for <paramref name="action"/>: its label and tooltip, disabled when the command cannot run, red text
    /// when destructive. <paramref name="beforeExecute"/> runs first (e.g. to close the popup the button sits in).
    /// </summary>
    /// <param name="text">The button's text; null for the full label (with a paid action's estimate in it).</param>
    public static Button ActionButton(ArchActionItem action, WpfButtonKind kind, List<Action> teardowns, int fontSize = 11, Action? beforeExecute = null, string? text = null)
    {
        var button = new Button
        {
            Text = text ?? action.Label,
            TooltipText = action.ToolTip ?? string.Empty,
            FocusMode = Control.FocusModeEnum.None,
            Disabled = !CanExecute(action.Command)
        };
        GodotStyleFactory.ApplyWpfButton(button, kind, 9, 2, 4, fontSize);
        if (action.IsDestructive && kind != WpfButtonKind.Danger)
        {
            button.AddThemeColorOverride("font_color", Red);
            button.AddThemeColorOverride("font_hover_color", Red.Lightened(0.2f));
        }

        var command = action.Command;
        OnPressed(button, () =>
        {
            beforeExecute?.Invoke();
            Execute(command);
        }, teardowns);
        BindEnabled(button, command, teardowns);
        return button;
    }

    /// <summary>Keeps <paramref name="button"/> disabled while <paramref name="command"/> cannot run (CanExecuteChanged may come from any thread).</summary>
    public static void BindEnabled(BaseButton button, ICommand? command, List<Action> teardowns)
    {
        if (command == null) return;
        void OnCanExecuteChanged(object? sender, EventArgs e) =>
            Callable.From(() =>
            {
                if (GodotObject.IsInstanceValid(button)) button.Disabled = !command.CanExecute(null);
            }).CallDeferred();
        command.CanExecuteChanged += OnCanExecuteChanged;
        teardowns.Add(() => command.CanExecuteChanged -= OnCanExecuteChanged);
    }

    /// <summary>The small "LLM" marker next to a paid action (it calls the model chosen in the prompt bar).</summary>
    /// <param name="cost">The estimate the marker shows ("~2.5k"); "LLM" when null.</param>
    public static PanelContainer PaidMarker(string? cost = null)
    {
        var chip = new PanelContainer
        {
            SizeFlagsVertical = Control.SizeFlags.ShrinkCenter,
            MouseFilter = Control.MouseFilterEnum.Pass,
            TooltipText = "Paid: calls the LLM with the prompt bar's model"
        };
        chip.AddThemeStyleboxOverride("panel", GodotStyleFactory.CreateBox(new Color(WpfColors.PlanAccent, 0.14f), WpfColors.PlanAccent, 7, 5, 0));
        chip.AddChild(Label(cost ?? "LLM", WpfColors.PlanAccent, 9, GodotFonts.Bold));
        return chip;
    }

    /// <summary>A row with the action's button and, for a paid action, the LLM marker.</summary>
    public static HBoxContainer ActionRow(ArchActionItem action, WpfButtonKind kind, List<Action> teardowns, int fontSize = 11, Action? beforeExecute = null, bool fill = true)
    {
        var row = new HBoxContainer { SizeFlagsHorizontal = fill ? Control.SizeFlags.ExpandFill : Control.SizeFlags.ShrinkBegin };
        row.AddThemeConstantOverride("separation", 4);
        // The name on the button, the estimate in the marker beside it.
        var button = ActionButton(action, kind, teardowns, fontSize, beforeExecute, action.Name);
        if (fill)
        {
            button.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
            button.Alignment = HorizontalAlignment.Left;
        }
        row.AddChild(button);
        if (action.IsPaid) row.AddChild(PaidMarker(action.CostText));
        return row;
    }

    public static PanelContainer Pill(string text, Color border, Color foreground, int fontSize = 10)
    {
        var pill = new PanelContainer { SizeFlagsVertical = Control.SizeFlags.ShrinkCenter, MouseFilter = Control.MouseFilterEnum.Ignore };
        pill.AddThemeStyleboxOverride("panel", GodotStyleFactory.CreateBox(new Color(border, 0.14f), border, 9, 8, 1));
        pill.AddChild(Label(text, foreground, fontSize, GodotFonts.Bold));
        return pill;
    }

    public static StyleBoxFlat BarStyle(Color background, int padX = 10, int padY = 5) =>
        new()
        {
            BgColor = background,
            BorderColor = WpfColors.BorderDark,
            BorderWidthBottom = 1,
            ContentMarginLeft = padX,
            ContentMarginRight = padX,
            ContentMarginTop = padY,
            ContentMarginBottom = padY
        };
}

/// <summary>
/// A segmented toggle (Graph | List, All | Scope | Task, Flow | Files): one ButtonGroup, the selected segment filled
/// with the accent. Selection comes from the view model (<see cref="Select"/>); a click only runs the segment's action.
/// </summary>
internal sealed partial class ArchSegmentedControl : PanelContainer
{
    private readonly ButtonGroup _group = new();
    private readonly List<Button> _buttons = new();
    private readonly HBoxContainer _row = new();

    public ArchSegmentedControl()
    {
        SizeFlagsVertical = SizeFlags.ShrinkCenter;
        _row.AddThemeConstantOverride("separation", 0);
        AddChild(_row);
    }

    public Button AddSegment(string text, string toolTip, Action onPressed, List<Action> teardowns)
    {
        var button = new Button
        {
            Text = text,
            TooltipText = toolTip,
            ToggleMode = true,
            ButtonGroup = _group,
            FocusMode = FocusModeEnum.None
        };
        ArchUi.OnPressed(button, onPressed, teardowns);
        _buttons.Add(button);
        _row.AddChild(button);
        return button;
    }

    public void Select(int index)
    {
        for (int i = 0; i < _buttons.Count; i++) _buttons[i].SetPressedNoSignal(i == index);
    }

    public void ApplyTheme()
    {
        AddThemeStyleboxOverride("panel", GodotStyleFactory.CreateBox(WpfColors.ControlDarkBackground, WpfColors.BorderMuted, 5, 2, 2));
        foreach (var button in _buttons)
        {
            GodotStyleFactory.ApplyButtonStates(
                button,
                GodotStyleFactory.CreateBox(Colors.Transparent, Colors.Transparent, 4, 9, 1, 0),
                GodotStyleFactory.CreateBox(WpfColors.SecondaryButtonHover, Colors.Transparent, 4, 9, 1, 0),
                GodotStyleFactory.CreateBox(WpfColors.PrimaryButtonBackground, WpfColors.PrimaryButtonBorder, 4, 9, 1, 0),
                GodotStyleFactory.CreateBox(Colors.Transparent, Colors.Transparent, 4, 9, 1, 0),
                WpfColors.TextSecondary,
                WpfColors.TextBright,
                WpfColors.TextDisabled,
                GodotFonts.SemiBold);
            button.AddThemeColorOverride("font_pressed_color", WpfColors.PrimaryButtonForeground);
            button.AddThemeColorOverride("font_hover_pressed_color", WpfColors.PrimaryButtonForeground);
            button.SetAppFontSize(11);
        }
    }
}
