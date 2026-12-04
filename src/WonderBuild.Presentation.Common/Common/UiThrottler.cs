using System.Diagnostics;

namespace WonderBuild.Presentation.Common;

/// <summary>
/// Provides zero-allocation timing gates to throttle high-frequency streaming events for UI updates.
/// </summary>
public sealed class UiThrottler
{
    private readonly Stopwatch _stopwatch = Stopwatch.StartNew();
    private readonly long _intervalMs;
    private long _lastUpdateMs;

    public UiThrottler(long intervalMs = 50)
    {
        _intervalMs = intervalMs;
    }

    public bool ShouldUpdate()
    {
        long elapsed = _stopwatch.ElapsedMilliseconds;
        if (elapsed - _lastUpdateMs < _intervalMs)
        {
            return false;
        }

        _lastUpdateMs = elapsed;
        return true;
    }
}