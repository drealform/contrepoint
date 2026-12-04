using System;
using Godot;
using WonderBuild.Brain.Godot.Common;
using WonderBuild.Brain.Godot.Themes;

namespace WonderBuild.Brain.Godot.Views;

/// <summary>
/// Resizing the Quick Ask panel: invisible handles along its right edge, bottom edge and corner (with resize cursors)
/// start a resize; the drag is then tracked in <see cref="_Input"/> from the mouse position, so it keeps following the
/// pointer wherever it goes and does not depend on which control the motion events are routed to.
/// </summary>
public partial class QuickAskPanelNode
{
    private const float EdgeHandleThickness = 6f;
    private const float CornerHandleSize = 18f;

    [Flags]
    private enum ResizeEdges { None = 0, Right = 1, Bottom = 2 }

    private ResizeEdges _resizeEdges;
    private Vector2 _resizeStartMouse;
    private Vector2 _resizeStartSize;

    private void BuildResizeHandles()
    {
        var right = CreateResizeHandle(ResizeEdges.Right, CursorShape.Hsize, "QuickAsk.ResizeRight");
        var bottom = CreateResizeHandle(ResizeEdges.Bottom, CursorShape.Vsize, "QuickAsk.ResizeBottom");
        var corner = CreateResizeHandle(ResizeEdges.Right | ResizeEdges.Bottom, CursorShape.Fdiagsize, "QuickAsk.Resize");

        var glyph = new Label { Text = "◢", MouseFilter = MouseFilterEnum.Ignore };
        glyph.AddThemeColorOverride("font_color", WpfColors.TextMuted);
        glyph.SetAppFontSize(12);
        corner.AddChild(glyph);

        void Follow()
        {
            var pos = _panel.Position;
            var size = _panel.Size;
            right.Position = new Vector2(pos.X + size.X - EdgeHandleThickness, pos.Y + 40);
            right.Size = new Vector2(EdgeHandleThickness, Math.Max(0, size.Y - 40 - CornerHandleSize));
            bottom.Position = new Vector2(pos.X + 8, pos.Y + size.Y - EdgeHandleThickness);
            bottom.Size = new Vector2(Math.Max(0, size.X - 8 - CornerHandleSize), EdgeHandleThickness);
            corner.Position = pos + size - new Vector2(CornerHandleSize, CornerHandleSize);
            corner.Size = new Vector2(CornerHandleSize, CornerHandleSize);
            glyph.Position = new Vector2(3, 0);
        }

        Action onMoved = Follow;
        _panel.Resized += onMoved;
        _panel.ItemRectChanged += onMoved;
        _teardowns.Add(() =>
        {
            _panel.Resized -= onMoved;
            _panel.ItemRectChanged -= onMoved;
        });
    }

    private Control CreateResizeHandle(ResizeEdges edges, CursorShape cursor, string automationId)
    {
        var handle = new Control
        {
            MouseFilter = MouseFilterEnum.Stop,
            MouseDefaultCursorShape = cursor,
            TooltipText = "Drag to resize"
        }.WithAutomationId(automationId);

        Control.GuiInputEventHandler onInput = @event =>
        {
            if (@event is InputEventMouseButton { ButtonIndex: MouseButton.Left, Pressed: true })
            {
                _resizeEdges = edges;
                _resizeStartMouse = GetLocalMousePosition();
                _resizeStartSize = _panel.Size;
                GetParent()?.MoveChild(this, GetParent().GetChildCount() - 1);
                handle.AcceptEvent();
            }
        };
        handle.GuiInput += onInput;
        _teardowns.Add(() => handle.GuiInput -= onInput);
        AddChild(handle);
        return handle;
    }

    /// <summary>Follows the mouse while a resize runs; true when the event was a resize event (then it is handled).</summary>
    private bool HandleResizeInput(InputEvent @event)
    {
        if (_resizeEdges == ResizeEdges.None) return false;

        if (!Visible)
        {
            _resizeEdges = ResizeEdges.None;
            return false;
        }

        if (@event is InputEventMouseButton { ButtonIndex: MouseButton.Left, Pressed: false })
        {
            _resizeEdges = ResizeEdges.None;
            GetViewport().SetInputAsHandled();
            return true;
        }

        if (@event is not InputEventMouseMotion) return false;
        if (!Input.IsMouseButtonPressed(MouseButton.Left))
        {
            _resizeEdges = ResizeEdges.None;
            return false;
        }

        var delta = GetLocalMousePosition() - _resizeStartMouse;
        var area = GetViewportRect().Size;
        var size = _resizeStartSize;
        if (_resizeEdges.HasFlag(ResizeEdges.Right))
        {
            size.X = Math.Clamp(size.X + delta.X, MinPanelSize.X, Math.Max(MinPanelSize.X, area.X - _panel.Position.X));
        }
        if (_resizeEdges.HasFlag(ResizeEdges.Bottom))
        {
            size.Y = Math.Clamp(size.Y + delta.Y, MinPanelSize.Y, Math.Max(MinPanelSize.Y, area.Y - _panel.Position.Y));
        }
        _panel.Size = size;
        GetViewport().SetInputAsHandled();
        return true;
    }
}
