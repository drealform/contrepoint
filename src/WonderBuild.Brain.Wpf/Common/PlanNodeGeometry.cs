using System.Windows;
using System.Windows.Media;
using WonderBuild.Presentation.Common;

namespace WonderBuild.Brain.Wpf.Common;

/// <summary>The plan node's fixed shapes, from <see cref="PlanNodeDecorators"/> so WPF and Godot draw the same figure.</summary>
public static class PlanNodeGeometry
{
    /// <summary>The hexagon body (filled, so the node's background shows inside it).</summary>
    public static Geometry Body { get; } = CreateBody();

    private static Geometry CreateBody()
    {
        var outline = PlanNodeDecorators.Outline();
        var geometry = new StreamGeometry();
        using (var ctx = geometry.Open())
        {
            ctx.BeginFigure(new Point(outline[0].X, outline[0].Y), isFilled: true, isClosed: true);
            for (int i = 1; i < outline.Count; i++)
            {
                ctx.LineTo(new Point(outline[i].X, outline[i].Y), isStroked: true, isSmoothJoin: true);
            }
        }

        geometry.Freeze();
        return geometry;
    }
}
