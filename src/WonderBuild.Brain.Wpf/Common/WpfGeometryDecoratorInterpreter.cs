using System.Windows;
using System.Windows.Media;
using WonderBuild.Presentation.Common;

namespace WonderBuild.Brain.Wpf.Common;

public static class WpfGeometryDecoratorInterpreter
{
    public static Geometry Interpret(DecoratorCanvasModel model)
    {
        if (model == null || model.Primitives.Count == 0)
        {
            return Geometry.Empty;
        }

        var streamGeometry = new StreamGeometry { FillRule = FillRule.Nonzero };

        using (var ctx = streamGeometry.Open())
        {
            foreach (var primitive in model.Primitives)
            {
                switch (primitive)
                {
                    case CirclePrimitive circle:
                        DrawCircle(ctx, circle);
                        break;

                    case LinePrimitive line:
                        DrawLine(ctx, line);
                        break;

                    case PolygonPrimitive polygon:
                        DrawPolygon(ctx, polygon);
                        break;
                }
            }
        }

        streamGeometry.Freeze();
        return streamGeometry;
    }

    private static void DrawCircle(StreamGeometryContext ctx, CirclePrimitive circle)
    {
        var startPoint = new Point(circle.CenterX + circle.Radius, circle.CenterY);
        var midPoint = new Point(circle.CenterX - circle.Radius, circle.CenterY);
        var size = new Size(circle.Radius, circle.Radius);

        ctx.BeginFigure(startPoint, isFilled: false, isClosed: true);
        ctx.ArcTo(midPoint, size, 0, false, SweepDirection.Clockwise, isStroked: true, isSmoothJoin: false);
        ctx.ArcTo(startPoint, size, 0, false, SweepDirection.Clockwise, isStroked: true, isSmoothJoin: false);
    }

    private static void DrawLine(StreamGeometryContext ctx, LinePrimitive line)
    {
        ctx.BeginFigure(new Point(line.X1, line.Y1), isFilled: false, isClosed: false);
        ctx.LineTo(new Point(line.X2, line.Y2), isStroked: true, isSmoothJoin: false);
    }

    private static void DrawPolygon(StreamGeometryContext ctx, PolygonPrimitive polygon)
    {
        if (polygon.Points.Count == 0) return;

        var first = polygon.Points[0];
        ctx.BeginFigure(new Point(first.X, first.Y), isFilled: false, isClosed: polygon.IsClosed);

        for (int i = 1; i < polygon.Points.Count; i++)
        {
            var pt = polygon.Points[i];
            ctx.LineTo(new Point(pt.X, pt.Y), isStroked: true, isSmoothJoin: true);
        }
    }
}