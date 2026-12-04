using System;
using Godot;
using WonderBuild.Brain.Godot.Themes;

namespace WonderBuild.Brain.Godot.Views;

/// <summary>
/// Holds the timeline extent and draws the continuous axis behind the realized items.
/// </summary>
[GlobalClass]
public partial class TimelineTrackRow : Control
{
    public const float ExpandedAxisY = 86.0f;
    public const float CollapsedAxisY = 52.0f;

    private static Color AxisColor => Components.StagingGraphBrushSet.Get(Themes.WpfColors.CurrentTheme).TaskStripAxis;

    public bool IsCollapsed { get; set; }

    public override void _Notification(int what)
    {
        base._Notification(what);
        if (what == NotificationResized)
        {
            QueueRedraw();
        }
    }

    public override void _Draw()
    {
        float axisY = IsCollapsed ? CollapsedAxisY : ExpandedAxisY;
        float width = Math.Max(Size.X, GetParentAreaSize().X);
        if (width <= 0) width = 2000f;

        DrawLine(
            new Vector2(0f, axisY),
            new Vector2(width, axisY),
            AxisColor,
            1.0f,
            false);
    }
}
