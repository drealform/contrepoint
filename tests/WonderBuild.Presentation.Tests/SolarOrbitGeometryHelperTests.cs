using WonderBuild.Presentation.Staging.Common;

namespace WonderBuild.Presentation.Tests;

public sealed class SolarOrbitGeometryHelperTests
{
    [Fact]
    public void TryCalculatePerimeterTether_RunsBetweenTheTwoCirclePerimeters()
    {
        bool ok = SolarOrbitGeometryHelper.TryCalculatePerimeterTether(
            0.0, 0.0, 10.0,
            100.0, 0.0, 20.0,
            out var segment);

        Assert.True(ok);
        Assert.Equal(10.0, segment.StartX, 3);
        Assert.Equal(0.0, segment.StartY, 3);
        Assert.Equal(80.0, segment.EndX, 3);
        Assert.Equal(0.0, segment.EndY, 3);
    }
}
