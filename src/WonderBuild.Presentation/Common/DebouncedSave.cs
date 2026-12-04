using System;
using System.Threading;
using System.Threading.Tasks;

namespace WonderBuild.Presentation.Common;

/// <summary>
/// Runs a save shortly after the last change, never two at once: each <see cref="Schedule"/> restarts the wait, so a
/// burst of edits is saved once. Errors go to the callback; nothing is thrown at the caller of a scheduled save.
/// </summary>
public sealed class DebouncedSave : IDisposable
{
    private readonly Func<Task> _save;
    private readonly TimeSpan _delay;
    private readonly Action<Exception> _onError;
    private readonly SemaphoreSlim _gate = new(1, 1);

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
        CancelPending();
        var cts = new CancellationTokenSource();
        _pending = cts;
        _ = SaveAfterDelayAsync(cts);
    }

    /// <summary>Saves a pending change now and waits for every save to finish.</summary>
    public async Task FlushAsync()
    {
        bool hadPending = _pending != null;
        CancelPending();
        if (hadPending) await SaveNowAsync();
        await _running;
    }

    /// <summary>Drops a pending change and waits for a save already running.</summary>
    public async Task DiscardPendingAsync()
    {
        CancelPending();
        await _running;
    }

    /// <summary>Drops a pending change. The gate is not disposed: a save may still be finishing.</summary>
    public void Dispose() => CancelPending();

    private async Task SaveAfterDelayAsync(CancellationTokenSource cts)
    {
        try
        {
            await Task.Delay(_delay, cts.Token);
        }
        catch (OperationCanceledException)
        {
            return; // a newer change restarted the wait
        }

        if (!ReferenceEquals(_pending, cts)) return;
        _pending = null;
        cts.Dispose();
        await SaveNowAsync();
    }

    private Task SaveNowAsync()
    {
        var save = RunGatedAsync();
        _running = save;
        return save;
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

    private void CancelPending()
    {
        var pending = _pending;
        _pending = null;
        if (pending == null) return;
        pending.Cancel();
        pending.Dispose();
    }
}
