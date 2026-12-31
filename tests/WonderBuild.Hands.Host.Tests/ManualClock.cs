namespace WonderBuild.Hands.Host.Tests;

/// <summary>
/// A clock that moves only when a test calls <see cref="Advance"/>: the deadlines made on it are cancelled then, on the
/// caller's thread, so a budget runs out exactly where the test says.
/// </summary>
public sealed class ManualClock : HostClock
{
    private readonly object _gate = new();
    private readonly List<(TimeSpan DueAt, CancellationTokenSource Source)> _deadlines = new();
    private TimeSpan _now;

    private int _reads;

    public override TimeSpan Now
    {
        get
        {
            lock (_gate)
            {
                _reads++;
                return _now;
            }
        }
    }

    /// <summary>How often the time was read so far.</summary>
    public int Reads
    {
        get { lock (_gate) return _reads; }
    }

    /// <summary>Waits until the time was read again after <paramref name="reads"/>: what just started has its deadline.</summary>
    public async Task ReadAfterAsync(int reads)
    {
        var limit = DateTime.UtcNow + TimeSpan.FromSeconds(30);
        while (Reads <= reads)
        {
            if (DateTime.UtcNow > limit) throw new TimeoutException("The clock was not read.");
            await Task.Delay(5);
        }
    }

    public override CancellationTokenSource CancelAfter(TimeSpan delay)
    {
        var source = new CancellationTokenSource();
        lock (_gate) _deadlines.Add((_now + delay, source));
        return source;
    }

    /// <summary>Moves the clock on and cancels every deadline that is due by then.</summary>
    public void Advance(TimeSpan by)
    {
        List<CancellationTokenSource> due;
        lock (_gate)
        {
            _now += by;
            due = _deadlines.Where(d => d.DueAt <= _now).Select(d => d.Source).ToList();
            _deadlines.RemoveAll(d => d.DueAt <= _now);
        }
        foreach (var source in due)
        {
            try { source.Cancel(); } catch (ObjectDisposedException) { } // its lookup already ended
        }
    }
}
