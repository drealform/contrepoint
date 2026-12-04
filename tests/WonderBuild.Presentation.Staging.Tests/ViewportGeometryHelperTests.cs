using WonderBuild.Presentation.Common;

namespace WonderBuild.Presentation.Tests;

public sealed class ViewportGeometryHelperTests
{
    [Theory]
    [InlineData(0, 500, 1000, 500, 1.0)]       // empty viewport
    [InlineData(800, 600, 0, 500, 1.0)]        // empty content
    [InlineData(800, 600, 1440, 1040, 0.5)]
    [InlineData(60, 60, 200, 200, 0.5)]        // available size floors at 100px
    public void CalculateFitScale_DimensionsAndPadding_CalculatesExpectedScale(
        double viewportW, double viewportH, double contentW, double contentH, double expectedScale)
    {
        double scale = ViewportGeometryHelper.CalculateFitScale(viewportW, viewportH, contentW, contentH, padding: 80);
        Assert.Equal(expectedScale, scale, precision: 4);
    }

    [Theory]
    [InlineData(500, 500, 10000, 10000, 0.25, 1.0, 0.25)] // Clamps to minZoom
    [InlineData(1920, 1080, 100, 100, 0.25, 1.0, 1.0)]    // Clamps to maxZoom
    public void CalculateFitScale_ClampsWithinZoomBounds(
        double viewportW, double viewportH, double contentW, double contentH,
        double minZoom, double maxZoom, double expectedScale)
    {
        double scale = ViewportGeometryHelper.CalculateFitScale(viewportW, viewportH, contentW, contentH, minZoom: minZoom, maxZoom: maxZoom);
        Assert.Equal(expectedScale, scale, precision: 4);
    }

    [Theory]
    [InlineData(100, 100, 50, 50, 0.00001, 1.5, 50, 50)]   // near-zero oldScale: current offset unchanged
    [InlineData(0, 0, 100, 200, 1.0, 2.0, 200, 400)]       // pointer at origin: offset scales directly
    [InlineData(400, 300, 100, 100, 1.0, 1.5, 350, 300)]   // pointer at (400, 300)
    public void CalculateZoomAnchor_ComputesTargetOffsetRelativeToPointer(
        double pointerX, double pointerY, double offsetX, double offsetY, double oldScale, double newScale,
        double expectedX, double expectedY)
    {
        var (x, y) = ViewportGeometryHelper.CalculateZoomAnchor(pointerX, pointerY, offsetX, offsetY, oldScale, newScale);

        Assert.Equal(expectedX, x, precision: 4);
        Assert.Equal(expectedY, y, precision: 4);
    }

    [Theory]
    [InlineData(1000, 800, 100)]
    [InlineData(600, 800, 0)]
    public void CalculateCenterOffset_ReturnsHalfDifferenceOrZero(
        double extent, double viewport, double expected)
    {
        double offset = ViewportGeometryHelper.CalculateCenterOffset(extent, viewport);
        Assert.Equal(expected, offset);
    }
}
