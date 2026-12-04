using Godot;
using Edge = Godot.DisplayServer.WindowResizeEdge;

namespace WonderBuild.Brain.Godot.Views.Components;

internal partial class WindowResizeGrip : Control
{
    private const float ResizeBorder = 6.0f;
    private const float CornerReach = 14.0f;

    public override bool _HasPoint(Vector2 point) => GetEdge(point).HasValue;

    public override void _Input(InputEvent @event)
    {
        if (!IsVisibleInTree() || @event is not InputEventMouseButton { ButtonIndex: MouseButton.Left, Pressed: true } click) return;

        Vector2 point = GetGlobalTransformWithCanvas().AffineInverse() * click.Position;
        if (GetEdge(point) is not { } edge) return;
        var window = GetWindow();
        if (window.Mode != Window.ModeEnum.Windowed || window.Unresizable) return;

        window.SetInputAsHandled();
        window.StartResize(edge);
    }

    public override void _GuiInput(InputEvent @event)
    {
        if (@event is not InputEventMouseMotion motion || GetEdge(motion.Position) is not { } edge) return;

        MouseDefaultCursorShape = edge switch
        {
            Edge.Left or Edge.Right => CursorShape.Hsize,
            Edge.Top or Edge.Bottom => CursorShape.Vsize,
            Edge.TopLeft or Edge.BottomRight => CursorShape.Fdiagsize,
            _ => CursorShape.Bdiagsize
        };
    }

    private Edge? GetEdge(Vector2 point)
    {
        var size = Size;
        if (point.X < 0 || point.Y < 0 || point.X >= size.X || point.Y >= size.Y) return null;

        int horizontal = Side(point.X, size.X, ResizeBorder);
        int vertical = Side(point.Y, size.Y, ResizeBorder);
        if (horizontal == 0 && vertical == 0) return null;

        horizontal = Side(point.X, size.X, CornerReach);
        vertical = Side(point.Y, size.Y, CornerReach);
        return (horizontal, vertical) switch
        {
            (-1, -1) => Edge.TopLeft,
            (1, -1) => Edge.TopRight,
            (-1, 1) => Edge.BottomLeft,
            (1, 1) => Edge.BottomRight,
            (-1, 0) => Edge.Left,
            (1, 0) => Edge.Right,
            (0, -1) => Edge.Top,
            (0, 1) => Edge.Bottom,
            _ => null
        };
    }

    private static int Side(float position, float extent, float reach) =>
        position < reach ? -1 : position >= extent - reach ? 1 : 0;
}
