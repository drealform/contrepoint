using System;
using System.Threading;
using System.Threading.Tasks;

namespace WonderBuild.Presentation.Common;

/// <summary>
/// Runs a save shortly after the last change, never two at once: each <see cref="Schedule"/> restarts the wait, so a
/// burst of edits is saved once. Errors go to the callback; nothing is thrown at the caller of a scheduled save.
/// Safe from any thread: a plan tab's delete discards from a worker thread while the wait ends on another.
/// </summary>
public sealed class DebouncedSave : IDisposable
{
    private readonly Func<Task> _save;
    private readonly TimeSpan _delay;
    private readonly Action<Exception> _onError;
    private readonly SemaphoreSlim _gate = new(1, 1);

    // INVARIANT: _pending and _running are read and written only under _stateLock, and the lock is never held while a
    // save runs or is awaited. Deciding to save (taking _pending) and recording it in _running is one step under the
    // lock, so DiscardPendingAsync either cancels the change first or waits for the save it already started.
    private readonly object _stateLock = new();
    private CancellationTokenSource? _pending;
    private Task _running = Task.CompletedTask;

    public DebouncedSave(Func<Task> save, TimeSpan delay, Action<Exception> onError)
    {
        _save = save ?? throw new ArgumentNullException(nameof(save));
        _onError = onError ?? throw new ArgumentNullException(nameof(onError));
        _delay = delay;
    }

    /// <summary>Saves after the delay, unless another change comes first.</summary>
    public void Schedule()
    {
        var cts = new CancellationTokenSource();
        lock (_stateLock)
        {
            CancelPendingLocked();
            _pending = cts;
        }
        _ = SaveAfterDelayAsync(cts);
    }

    /// <summary>Saves a pending change now and waits for every save to finish.</summary>
    public async Task FlushAsync()
    {
        TaskCompletionSource? started = null;
        Task running;
        lock (_stateLock)
        {
            bool hadPending = _pending != null;
            CancelPendingLocked();
            if (hadPending) started = BeginSaveLocked();
            running = _running;
        }

        if (started != null) await RunSaveAsync(started);
        await running;
    }

    /// <summary>Drops a pending change and waits for a save already running.</summary>
    public async Task DiscardPendingAsync()
    {
        Task running;
        lock (_stateLock)
        {
            CancelPendingLocked();
            running = _running;
        }
        await running;
    }

    /// <summary>Drops a pending change. The gate is not disposed: a save may still be finishing.</summary>
    public void Dispose()
    {
        lock (_stateLock)
        {
            CancelPendingLocked();
        }
    }

    private async Task SaveAfterDelayAsync(CancellationTokenSource cts)
    {
        try
        {
            await Task.Delay(_delay, cts.Token);
        }
        catch (OperationCanceledException)
        {
            return; // a newer change restarted the wait, or it was flushed or discarded
        }

        TaskCompletionSource started;
        lock (_stateLock)
        {
            if (!ReferenceEquals(_pending, cts)) return;
            _pending = null;
            started = BeginSaveLocked();
        }
        cts.Dispose();
        await RunSaveAsync(started);
    }

    /// <summary>
    /// Records a save as running before it starts (the caller holds _stateLock); RunSaveAsync then runs it. _running
    /// covers every save not finished yet: the gate does not hand saves out in order, so a newer save may finish while an
    /// older one still waits, and a discard must wait for both. Once all are done, the next save starts a fresh chain.
    /// </summary>
    private TaskCompletionSource BeginSaveLocked()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _running = _running.IsCompleted ? started.Task : Task.WhenAll(_running, started.Task);
        return started;
    }

    /// <summary>Runs the save outside the lock, on the caller's own context as before, then marks it finished.</summary>
    private async Task RunSaveAsync(TaskCompletionSource started)
    {
        try
        {
            await RunGatedAsync();
        }
        finally
        {
            started.TrySetResult();
        }
    }

    private async Task RunGatedAsync()
    {
        await _gate.WaitAsync();
        try
        {
            await _save();
        }
        catch (Exception ex)
        {
            _onError(ex);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Cancels the waiting change, if any (the caller holds _stateLock). Its wait ends and saves nothing.</summary>
    private void CancelPendingLocked()
    {
        var pending = _pending;
        _pending = null;
        if (pending == null) return;
        pending.Cancel();
        pending.Dispose();
    }
}
