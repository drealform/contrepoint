using System;

namespace WonderBuild.Presentation.Staging.Common;

/// <summary>
/// Platform-agnostic geometric calculations for the Heliocentric Solar Loading Graph and orbital tethers.
/// </summary>
public static class SolarOrbitGeometryHelper
{
    public const double SolarCanvasWidth = 2600.0;
    public const double SolarCanvasHeight = 2200.0;
    public const double OrbitVerticalScale = 2.0 / 3.0;
    public const double SingleConsultationInitialX = 400.0;
    public const double SingleConsultationInitialY = 100.0;

    public static (double X, double Y) ResolveCoreCenter((double X, double Y) simulatorCoreCenter)
    {
        double cx = simulatorCoreCenter.X > 0.0 ? simulatorCoreCenter.X : (SolarCanvasWidth / 2.0);
        double cy = simulatorCoreCenter.Y > 0.0 ? simulatorCoreCenter.Y : (SolarCanvasHeight / 2.0);
        return (cx, cy);
    }

    public static (double X, double Y) CalculatePlanRootPosition(double coreCenterX, double coreCenterY)
    {
        double planX = coreCenterX >= 900.0 ? (coreCenterX - 680.0) : (coreCenterX + 520.0);
        double planY = Math.Max(40.0, coreCenterY - 150.0);
        return (planX, planY);
    }

    public static (double X, double Y) CalculateSolarFocalPoint(double coreCenterX, double coreCenterY, bool hasPlanRoot)
    {
        double focalX = coreCenterX;
        if (hasPlanRoot)
        {
            focalX = coreCenterX >= 900.0 ? (coreCenterX - 300.0) : (coreCenterX + 260.0);
        }

        return (focalX, coreCenterY);
    }

    public static bool TryCalculatePerimeterTether(
        double center1X,
        double center1Y,
        double radius1,
        double center2X,
        double center2Y,
        double radius2,
        out (double StartX, double StartY, double EndX, double EndY) segment)
    {
        double dx = center2X - center1X;
        double dy = center2Y - center1Y;
        double dist = Math.Sqrt((dx * dx) + (dy * dy));

        if (dist <= 1.0)
        {
            segment = default;
            return false;
        }

        double ux = dx / dist;
        double uy = dy / dist;

        segment = (
            StartX: center1X + (ux * radius1),
            StartY: center1Y + (uy * radius1),
            EndX: center2X - (ux * radius2),
            EndY: center2Y - (uy * radius2));
        return true;
    }
}
