using System;
using System.Collections.Generic;
using System.Windows.Input;
using Godot;
using WonderBuild.Brain.Godot.Themes;

namespace WonderBuild.Brain.Godot.Views.Components;

/// <summary>
/// Builds input controls wired to view-model setters and commands, and owns every connection it makes: <see cref="Clear"/>
/// disconnects all signals and command bindings, so a view that rebuilds its controls never leaks a handler.
/// </summary>
public sealed class BoundControls
{
    private readonly List<Action> _teardowns = new();
    private readonly List<HealthCommandBinding> _commandBindings = new();

    public void Clear()
    {
        foreach (var teardown in _teardowns) teardown();
        _teardowns.Clear();
        foreach (var binding in _commandBindings) binding.Dispose();
        _commandBindings.Clear();
    }

    public LineEdit AddLineEdit(Container parent, string text, bool readOnly, Action<string> changed, string placeholder = "")
    {
        var edit = new LineEdit { Text = text, Editable = !readOnly, PlaceholderText = placeholder, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        LineEdit.TextChangedEventHandler onChanged = value => changed(value);
        edit.TextChanged += onChanged;
        _teardowns.Add(() => edit.TextChanged -= onChanged);
        parent.AddChild(edit);
        return edit;
    }

    public TextEdit AddTextEdit(Container parent, string text, bool readOnly, float minHeight, Action<string> changed)
    {
        var edit = new TextEdit
        {
            Text = text,
            Editable = !readOnly,
            WrapMode = TextEdit.LineWrappingMode.Boundary,
            ScrollFitContentHeight = true,
            CustomMinimumSize = new Vector2(0, minHeight),
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill
        };
        Action onChanged = () => changed(edit.Text);
        edit.TextChanged += onChanged;
        _teardowns.Add(() => edit.TextChanged -= onChanged);
        parent.AddChild(edit);
        return edit;
    }

    public CheckBox AddCheckBox(Container parent, string text, bool pressed, bool disabled, Action<bool> toggled, string tooltip = "")
    {
        var box = new CheckBox { Text = text, ButtonPressed = pressed, Disabled = disabled, TooltipText = tooltip };
        BaseButton.ToggledEventHandler onToggled = value => toggled(value);
        box.Toggled += onToggled;
        _teardowns.Add(() => box.Toggled -= onToggled);
        parent.AddChild(box);
        return box;
    }

    /// <summary>A picker over <paramref name="items"/>; <paramref name="selected"/> gets the chosen index.</summary>
    public OptionButton AddOptionButton(Container parent, IReadOnlyList<string> items, int selectedIndex, bool disabled, Action<int> selected)
    {
        var picker = new OptionButton { Disabled = disabled, CustomMinimumSize = new Vector2(180, 0) };
        foreach (string item in items) picker.AddItem(item);
        picker.Select(selectedIndex);
        OptionButton.ItemSelectedEventHandler onSelected = index => selected((int)index);
        picker.ItemSelected += onSelected;
        _teardowns.Add(() => picker.ItemSelected -= onSelected);
        parent.AddChild(picker);
        return picker;
    }

    /// <summary>A button that runs <paramref name="command"/> and follows its CanExecute.</summary>
    public Button AddCommandButton(Container parent, string text, ICommand command, bool primary = false, object? parameter = null)
    {
        var button = new Button { Text = text };
        var style = primary
            ? GodotStyleFactory.CreateBox(WpfColors.PrimaryButtonBackground, WpfColors.PrimaryButtonBorder, 4, 12, 3)
            : GodotStyleFactory.CreateBox(WpfColors.SecondaryButtonBackground, WpfColors.BorderSubtle, 4, 8, 2);
        button.AddThemeStyleboxOverride("normal", style);
        BindCommand(button, command, parameter);
        parent.AddChild(button);
        return button;
    }

    public void BindCommand(BaseButton button, ICommand command, object? parameter = null)
    {
        ArgumentNullException.ThrowIfNull(button);
        ArgumentNullException.ThrowIfNull(command);
        Action onPressed = () =>
        {
            if (command.CanExecute(parameter)) command.Execute(parameter);
        };
        button.Pressed += onPressed;
        _teardowns.Add(() => button.Pressed -= onPressed);
        _commandBindings.Add(new HealthCommandBinding(button, command, parameter));
    }

    /// <summary>A wrapping label that fills the row.</summary>
    public static Label Label(string text, Color color, int size = 12, Font? font = null)
    {
        var label = new Label { Text = text, AutowrapMode = TextServer.AutowrapMode.WordSmart, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        label.AddThemeColorOverride("font_color", color);
        label.SetAppFontSize(size);
        if (font != null) label.AddThemeFontOverride("font", font);
        return label;
    }

    /// <summary>A one-line label inside a row: no wrapping, no stretching.</summary>
    public static Label InlineLabel(string text, Color color, int size = 12, Font? font = null)
    {
        var label = Label(text, color, size, font);
        label.AutowrapMode = TextServer.AutowrapMode.Off;
        label.SizeFlagsHorizontal = Control.SizeFlags.ShrinkBegin;
        label.VerticalAlignment = VerticalAlignment.Center;
        return label;
    }
}
