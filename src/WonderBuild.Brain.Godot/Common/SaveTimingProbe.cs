using System;
using System.Diagnostics;

namespace WonderBuild.Brain.Godot.Common;

/// <summary>
/// TEMP [SaveTiming]: times a block of UI work after Save &amp; Apply (<c>using var _ = SaveTimingProbe.Measure("x");</c>)
/// and logs it when it takes 1 ms or more. Remove with the rest of the SaveTiming code.
/// </summary>
internal readonly struct SaveTimingProbe : IDisposable
{
    private readonly string _name;
    private readonly long _start;

    private SaveTimingProbe(string name)
    {
        _name = name;
        _start = Stopwatch.GetTimestamp();
    }

    public static SaveTimingProbe Measure(string name) => new(name);

    public void Dispose()
    {
        double ms = Stopwatch.GetElapsedTime(_start).TotalMilliseconds;
        if (ms >= 1) Serilog.Log.Information("[SaveTiming] ui {Name}: {Ms:F1} ms", _name, ms);
    }
}
