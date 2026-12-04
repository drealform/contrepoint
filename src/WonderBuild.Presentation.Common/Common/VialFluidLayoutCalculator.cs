using System;

namespace WonderBuild.Presentation.Common;

/// <summary>
/// Platform-agnostic calculator for the Alchemical Glass Phial fluid tier heights in the Prompt Composition view.
/// </summary>
public static class VialFluidLayoutCalculator
{
    public const int TotalExpectedTiers = 6;
    public const double BaseMinTierHeight = 4.0;
    public const double DefaultTotalTargetHeight = 176.0;

    public static double CalculateTierHeight(double percentOfTotal, double totalTargetHeight = DefaultTotalTargetHeight, int tierCount = TotalExpectedTiers, double totalPercentSum = 100.0)
    {
        if (double.IsNaN(percentOfTotal) || double.IsInfinity(percentOfTotal))
        {
            percentOfTotal = 0.0;
        }

        if (double.IsNaN(totalTargetHeight) || double.IsInfinity(totalTargetHeight) || totalTargetHeight <= 0.0)
        {
            totalTargetHeight = DefaultTotalTargetHeight;
        }

        if (tierCount <= 0)
        {
            tierCount = TotalExpectedTiers;
        }

        if (double.IsNaN(totalPercentSum) || double.IsInfinity(totalPercentSum) || totalPercentSum <= 0.0)
        {
            totalPercentSum = 100.0;
        }

        double reservedBase = tierCount * BaseMinTierHeight;
        double dynamicPool = Math.Max(0.0, totalTargetHeight - reservedBase);
        double clampedPercent = Math.Max(0.0, percentOfTotal);
        double normalizedShare = Math.Clamp(clampedPercent / totalPercentSum, 0.0, 1.0);
        double calculatedHeight = BaseMinTierHeight + (normalizedShare * dynamicPool);

        return Math.Round(calculatedHeight, 1);
    }
}
