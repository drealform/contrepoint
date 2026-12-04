using System;
using Godot;

namespace WonderBuild.Brain.Godot.Themes;

/// <summary>
/// The CheckBox colors and icons, kept in one Theme that every CheckBox in the app gets as its own (including ones in
/// popups and ones created later). A color theme change edits only this Theme, so only the checkboxes restyle.
/// Items it does not define (fonts, font sizes) still come from the window theme further up the tree.
/// INVARIANT: never put these in the window theme: any edit to that restyles and lays out every control in the window,
/// which made saving a theme change freeze the UI for ~430 ms.
/// </summary>
internal sealed class GodotCheckBoxTheme : IDisposable
{
    private static readonly StringName CheckBoxType = "CheckBox";

    private readonly SceneTree _tree;
    private readonly Theme _theme = new();

    public GodotCheckBoxTheme(Node root)
    {
        ArgumentNullException.ThrowIfNull(root);
        _tree = root.GetTree();
        Apply();
        AttachAll(_tree.Root);
        _tree.NodeAdded += OnNodeAdded;
    }

    /// <summary>Restyles every CheckBox in the current <see cref="WpfColors"/>; call after each color theme change.</summary>
    public void Apply()
    {
        // One change notice for all ten edits: each would otherwise restyle every CheckBox again.
        _theme.SetBlockSignals(true);
        try
        {
            GodotCheckBoxIcons.ApplyTo(_theme);
            // INVARIANT: unchecked boxes must show on dark panels; Godot's default icon is a near-black square.
            _theme.SetColor("font_color", CheckBoxType, WpfColors.TextPrimary);
            _theme.SetColor("font_hover_color", CheckBoxType, WpfColors.TextBright);
            _theme.SetColor("font_pressed_color", CheckBoxType, WpfColors.TextBright);
            _theme.SetColor("font_hover_pressed_color", CheckBoxType, WpfColors.TextBright);
            _theme.SetColor("font_focus_color", CheckBoxType, WpfColors.TextBright);
            _theme.SetColor("font_disabled_color", CheckBoxType, WpfColors.TextDisabled);
        }
        finally
        {
            _theme.SetBlockSignals(false);
        }
        _theme.EmitChanged();
    }

    public void Dispose()
    {
        _tree.NodeAdded -= OnNodeAdded;
        _theme.Dispose();
    }

    private void OnNodeAdded(Node node)
    {
        if (node is CheckBox box) Attach(box);
    }

    /// <summary>A CheckBox that was given a Theme of its own keeps it.</summary>
    private void Attach(CheckBox box)
    {
        if (box.Theme == null) box.Theme = _theme;
    }

    private void AttachAll(Node node)
    {
        if (node is CheckBox box) Attach(box);
        int count = node.GetChildCount();
        for (int i = 0; i < count; i++) AttachAll(node.GetChild(i));
    }
}
