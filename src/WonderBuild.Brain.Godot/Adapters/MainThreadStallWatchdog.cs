using System;
using System.Diagnostics;
using System.Threading;
using Godot;
using Serilog;

namespace WonderBuild.Brain.Godot.Adapters;

/// <summary>
/// Logs when the main thread stops running deferred calls for longer than <see cref="StallThreshold"/>: a worker
/// pings it once a second and measures how long the ping waits. The log names when a stall began and how long it
/// lasted, so a freeze on a user's machine can be found later (and caught with a native debugger while it lasts).
/// </summary>
public sealed class MainThreadStallWatchdog : IDisposable
{
    public static readonly TimeSpan StallThreshold = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan PingInterval = TimeSpan.FromSeconds(1);

    private readonly Thread _thread;
    private readonly CancellationTokenSource _stop = new();
    private long _answeredPing;

    public MainThreadStallWatchdog()
    {
        _thread = new Thread(Run) { IsBackground = true, Name = "Main-thread watchdog" };
        _thread.Start();
    }

    private void Run()
    {
        long ping = 0;
        var token = _stop.Token;
        while (!token.IsCancellationRequested)
        {
            ping++;
            long sent = ping;
            var waited = Stopwatch.StartNew();
            try
            {
                Callable.From(() => Interlocked.Exchange(ref _answeredPing, sent)).CallDeferred();
            }
            catch (Exception)
            {
                return; // the engine is going away
            }

            bool reported = false;
            while (!token.IsCancellationRequested && Interlocked.Read(ref _answeredPing) < sent)
            {
                if (!reported && waited.Elapsed >= StallThreshold)
                {
                    reported = true;
                    Log.Warning("[Watchdog] The main thread has not run for {Seconds:0.0}s (stalled since {Since:HH:mm:ss.fff}).",
                        waited.Elapsed.TotalSeconds, DateTime.Now - waited.Elapsed);
                }
                token.WaitHandle.WaitOne(100);
            }

            if (reported && !token.IsCancellationRequested)
            {
                Log.Warning("[Watchdog] The main thread ran again after a {Seconds:0.0}s stall.", waited.Elapsed.TotalSeconds);
            }

            token.WaitHandle.WaitOne(PingInterval);
        }
    }

    public void Dispose()
    {
        _stop.Cancel();
        _thread.Join(TimeSpan.FromSeconds(1));
        _stop.Dispose();
    }
}
