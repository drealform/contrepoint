using WonderBuild.Presentation.Common;
using Xunit;

namespace WonderBuild.Presentation.Tests;

public class LinearCodexWidthTests
{
    [Theory]
    [InlineData(800f, 736f)]    // narrow: the view less 32 px each side
    [InlineData(1664f, 1600f)]  // exactly fills to the cap
    [InlineData(2000f, 1600f)]  // wide: capped, centred by the caller
    [InlineData(3456f, 1600f)]
    [InlineData(40f, 0f)]       // smaller than the margins: nothing left, never negative
    public void TheColumnFillsTheViewLessItsMargins_UpToTheCap(float view, float expected)
    {
        Assert.Equal(expected, LinearCodexWidth.Content(view));
    }
}
