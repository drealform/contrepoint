using System;
using System.Diagnostics;

namespace WonderBuild.Core.Logging;

/// <summary>
/// Startup timing lines: "[Startup] step +T ms (step D ms)", T since <see cref="Start"/>, D since the previous mark.
/// Marks before <see cref="Start"/> or after <see cref="Finish"/> are no-ops, so shared code (view models, tests) can mark freely.
/// </summary>
public static class StartupTimeline
{
    private static readonly Recorder _shared = new(
        () => Stopwatch.GetTimestamp() * 1000 / Stopwatch.Frequency,
        line => Serilog.Log.Information("{StartupLine:l}", line));

    /// <summary>Starts the timeline at logger init and logs how long the process ran before it.</summary>
    public static void Start(string? detail = null)
    {
        long sinceProcessStartMs;
        using (var process = Process.GetCurrentProcess())
        {
            sinceProcessStartMs = (long)(DateTime.Now - process.StartTime).TotalMilliseconds;
        }

        string extra = $"{sinceProcessStartMs} ms after process start";
        _shared.Start("logger init", detail is null ? extra : $"{extra}, {detail}");
    }

    public static void Mark(string step) => _shared.Mark(step);

    /// <summary>Logs the last mark; later marks are ignored.</summary>
    public static void Finish(string step) => _shared.Finish(step);

    public static string Format(string step, long sinceStartMs, long stepMs, string? detail = null) =>
        detail is null
            ? $"[Startup] {step} +{sinceStartMs} ms (step {stepMs} ms)"
            : $"[Startup] {step} +{sinceStartMs} ms (step {stepMs} ms), {detail}";

    internal sealed class Recorder
    {
        private readonly object _gate = new();
        private readonly Func<long> _nowMs;
        private readonly Action<string> _sink;
        private bool _running;
        private bool _finished;
        private long _startMs;
        private long _lastMs;

        public Recorder(Func<long> nowMs, Action<string> sink)
        {
            _nowMs = nowMs ?? throw new ArgumentNullException(nameof(nowMs));
            _sink = sink ?? throw new ArgumentNullException(nameof(sink));
        }

        public void Start(string step, string? detail = null)
        {
            string line;
            lock (_gate)
            {
                if (_running || _finished) return;
                _running = true;
                _startMs = _lastMs = _nowMs();
                line = Format(step, 0, 0, detail);
            }

            _sink(line);
        }

        public void Mark(string step) => Record(step, finish: false);

        public void Finish(string step) => Record(step, finish: true);

        private void Record(string step, bool finish)
        {
            string line;
            lock (_gate)
            {
                if (!_running) return;
                long now = _nowMs();
                line = Format(step, now - _startMs, now - _lastMs);
                _lastMs = now;
                if (finish)
                {
                    _running = false;
                    _finished = true;
                }
            }

            _sink(line);
        }
    }
}
