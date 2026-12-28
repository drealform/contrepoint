using System;
using Godot;

namespace WonderBuild.Brain.Godot.Common;

/// <summary>
/// Internal child node owning the right-click subscription of <see cref="GodotGlobalTextContextMenu"/>.
/// </summary>
public partial class TextContextMenuBinder : Node
{
    private Control? _host;

    public Func<string?>? TextAccessor { get; set; }

    /// <summary>What Read says when it differs from what Copy copies.</summary>
    public Func<string?>? SpokenTextAccessor { get; set; }

    public override void _EnterTree()
    {
        _host = GetParent() as Control
            ?? throw new InvalidOperationException($"{nameof(TextContextMenuBinder)} must be parented to a Control.");
        _host.GuiInput += OnHostGuiInput;
    }

    public override void _ExitTree()
    {
        if (_host != null)
        {
            _host.GuiInput -= OnHostGuiInput;
            _host = null;
        }
    }

    private void OnHostGuiInput(InputEvent @event)
    {
        if (_host == null
            || @event is not InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Right })
        {
            return;
        }

        string? text = GodotGlobalTextContextMenu.ResolveText(_host, TextAccessor);
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        GodotGlobalTextContextMenu.Open(_host, text, _host.GetViewport().GetMousePosition(), SpokenTextAccessor?.Invoke());
        _host.AcceptEvent();
    }
}
