using System;

namespace WonderBuild.Presentation.Common;

public static class ViewportGeometryHelper
{
    public const double DefaultMinZoom = 0.25;
    public const double DefaultMaxZoom = 3.00;
    public const double DefaultZoomStep = 0.10;

    public static double CalculateFitScale(
        double viewportWidth,
        double viewportHeight,
        double contentWidth,
        double contentHeight,
        double padding = 80.0,
        double minZoom = DefaultMinZoom,
        double maxZoom = 1.0)
    {
        if (contentWidth <= 0.0 || contentHeight <= 0.0) return 1.0;
        if (viewportWidth <= 0.0 || viewportHeight <= 0.0) return 1.0;

        double availableWidth = Math.Max(100.0, viewportWidth - padding);
        double availableHeight = Math.Max(100.0, viewportHeight - padding);

        double scaleX = availableWidth / contentWidth;
        double scaleY = availableHeight / contentHeight;
        double bestScale = Math.Min(scaleX, scaleY);

        return Math.Clamp(bestScale, minZoom, maxZoom);
    }

    public static (double TargetOffsetX, double TargetOffsetY) CalculateZoomAnchor(
        double pointerX,
        double pointerY,
        double currentOffsetX,
        double currentOffsetY,
        double oldScale,
        double newScale)
    {
        if (Math.Abs(oldScale) < 0.0001) return (currentOffsetX, currentOffsetY);

        double scaleRatio = newScale / oldScale;
        double targetX = (currentOffsetX + pointerX) * scaleRatio - pointerX;
        double targetY = (currentOffsetY + pointerY) * scaleRatio - pointerY;

        return (targetX, targetY);
    }

    public static double CalculateCenterOffset(double extentDimension, double viewportDimension)
    {
        double offset = (extentDimension - viewportDimension) / 2.0;
        return Math.Max(0.0, offset);
    }
}
