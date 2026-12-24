using System;
using System.Threading;
using System.Threading.Tasks;

namespace WonderBuild.Persistence.LiteDb;

/// <summary>
/// Runs the operations on one database one at a time, in the order they are asked for. LiteDB works in the calling
/// thread, and while another program locks the file its call can last as long as the lock. So a call from a UI
/// thread (one with a synchronization context) is done on a pool thread, and the UI thread waits for it only
/// <see cref="UiWait"/>: a normal one is finished when it returns, as if it ran there, and a stuck one goes on without
/// freezing the app.
/// </summary>
internal sealed class DatabaseGate : IDisposable
{
    /// <summary>Far more than an operation takes (a few ms), and short enough not to be felt as a freeze.</summary>
    internal static readonly TimeSpan UiWait = TimeSpan.FromMilliseconds(100);

    private readonly SemaphoreSlim _lock = new(1, 1);

    public Task RunAsync(Action work, CancellationToken ct) => RunAsync<object?>(() =>
    {
        work();
        return null;
    }, ct);

    public Task<T> RunAsync<T>(Func<T> work, CancellationToken ct)
    {
        // Entered here, so the operations of one caller keep their order.
        var entered = _lock.WaitAsync(ct);
        if (SynchronizationContext.Current is null) return RunEnteredAsync(entered, work, ConfigureAwaitOptions.None);

        bool wasFree = entered.IsCompletedSuccessfully;
        var run = RunEnteredAsync(entered, work, ConfigureAwaitOptions.ForceYielding);
        // Behind another operation, a stuck one maybe, the caller does not wait at all.
        if (wasFree) Task.WaitAny([run], UiWait);
        return run;
    }

    private async Task<T> RunEnteredAsync<T>(Task entered, Func<T> work, ConfigureAwaitOptions options)
    {
        await entered.ConfigureAwait(options);
        try
        {
            return work();
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>Waits for the running operation, then keeps every later one out. False when it did not end in time.</summary>
    public bool TryClose(TimeSpan timeout) => _lock.Wait(timeout);

    public void Dispose() => _lock.Dispose();
}
