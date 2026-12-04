using WonderBuild.Core.Audio;

namespace WonderBuild.Core.Tests.Audio;

public sealed class AudioVolumeMathTests
{
    [Theory]
    [InlineData(-10, 0.0)]
    [InlineData(0, 0.0)]
    [InlineData(50, 0.5)]
    [InlineData(100, 1.0)]
    [InlineData(150, 1.0)]
    public void PercentToLinear_ClampsAndScales(int percent, double expected)
    {
        Assert.Equal(expected, AudioVolumeMath.PercentToLinear(percent), precision: 6);
    }

    [Fact]
    public void LinearToDecibels_HandlesMuteHalfAndFullAndClamping()
    {
        Assert.Equal(AudioVolumeMath.MutedDecibels, AudioVolumeMath.LinearToDecibels(-0.2), precision: 6);
        Assert.Equal(AudioVolumeMath.MutedDecibels, AudioVolumeMath.LinearToDecibels(0.0), precision: 6);
        Assert.Equal(20.0 * Math.Log10(0.5), AudioVolumeMath.LinearToDecibels(0.5), precision: 6);
        Assert.Equal(0.0, AudioVolumeMath.LinearToDecibels(1.0), precision: 6);
        Assert.Equal(0.0, AudioVolumeMath.LinearToDecibels(1.5), precision: 6);
    }

    [Theory]
    [InlineData(-10, AudioVolumeMath.MutedDecibels)]
    [InlineData(0, AudioVolumeMath.MutedDecibels)]
    [InlineData(100, 0.0)]
    [InlineData(150, 0.0)]
    public void PercentToDecibels_ClampsBounds(int percent, double expectedDb)
    {
        Assert.Equal(expectedDb, AudioVolumeMath.PercentToDecibels(percent), precision: 6);
    }
}
