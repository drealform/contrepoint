using System;

namespace WonderBuild.Core.Audio;

/// <summary>Shared linear/decibel conversions for reading and cue-effect volume settings.</summary>
public static class AudioVolumeMath
{
    public const double MutedDecibels = -80.0;

    public static double PercentToLinear(int percent) => Math.Clamp(percent, 0, 100) / 100.0;

    public static double LinearToDecibels(double linear)
    {
        double clamped = Math.Clamp(linear, 0.0, 1.0);
        if (clamped <= 0.0) return MutedDecibels;
        return Math.Max(MutedDecibels, 20.0 * Math.Log10(clamped));
    }

    public static double PercentToDecibels(int percent) => LinearToDecibels(PercentToLinear(percent));
}
