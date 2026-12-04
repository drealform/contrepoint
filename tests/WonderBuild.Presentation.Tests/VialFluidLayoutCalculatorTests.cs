namespace WonderBuild.Presentation.Tests;

public sealed class VialFluidLayoutCalculatorTests
{
    [Fact]
    public void CalculateTierHeight_ReservesBaseMinHeightAtZeroPercent()
    {
        double height = VialFluidLayoutCalculator.CalculateTierHeight(0.0, 200.0);
        Assert.Equal(VialFluidLayoutCalculator.BaseMinTierHeight, height);
    }

    [Fact]
    public void CalculateTierHeight_CalculatesExpectedProportionalHeight()
    {
        // Reserved base = 6 * 4 = 24px; dynamic pool = 176px; 50% => 4 + 88 = 92px
        double height = VialFluidLayoutCalculator.CalculateTierHeight(50.0, 200.0);
        Assert.Equal(92.0, height);
    }
}
