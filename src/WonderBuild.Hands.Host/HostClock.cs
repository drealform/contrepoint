using System;
using System.Diagnostics;
using System.Threading;

namespace WonderBuild.Hands.Host;

/// <summary>
/// The clock a time budget is measured and cut on. <see cref="System"/> in the host; a test passes its own, so a budget
/// runs out where the test says rather than with the machine's speed. (Written when the host also ran in Visual Studio
/// on .NET Framework, without TimeProvider; .NET's TimeProvider could replace it now.)
/// </summary>
public abstract class HostClock
{
    public static HostClock System { get; } = new SystemClock();

    /// <summary>Time since an arbitrary start; it never goes back.</summary>
    public abstract TimeSpan Now { get; }

    /// <summary>A token source this clock cancels once <paramref name="delay"/> has passed. The caller disposes it.</summary>
    public abstract CancellationTokenSource CancelAfter(TimeSpan delay);

    private sealed class SystemClock : HostClock
    {
        private readonly Stopwatch _since = Stopwatch.StartNew();

        public override TimeSpan Now => _since.Elapsed;

        public override CancellationTokenSource CancelAfter(TimeSpan delay)
        {
            var source = new CancellationTokenSource();
            source.CancelAfter(delay);
            return source;
        }
    }
}
