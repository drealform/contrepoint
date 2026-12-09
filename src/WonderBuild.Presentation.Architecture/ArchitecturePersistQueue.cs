using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using WonderBuild.Architecture;

namespace WonderBuild.Presentation.Architecture;

/// <summary>
/// Saves the Architecture tab's record through one latest-wins slot per workspace, drained by a single background loop:
/// saves never overlap, a burst of edits is coalesced (after a short debounce) into one save, and the record written
/// last for a workspace is always the newest one enqueued for it. Failed saves are logged and the loop goes on with the
/// next record.
/// </summary>
internal sealed class ArchitecturePersistQueue : IDisposable
{
    public static readonly TimeSpan DefaultDebounce = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan DisposeFlushTimeout = TimeSpan.FromSeconds(5);

    private readonly IWorkspaceArchitectureRepository _repository;
    private readonly TimeSpan _debounce;
    private readonly object _gate = new();
    // INVARIANT: a record waiting to be saved is replaced only by a newer record of the same workspace. After a switch
    // the new workspace's first save comes within the debounce of the previous workspace's last edit, and one shared
    // slot would drop that edit.
    private readonly Dictionary<string, WorkspaceArchitectureRecord> _pending = new(StringComparer.OrdinalIgnoreCase);
    private readonly Queue<string> _pendingOrder = new();
    private Task _drainTask = Task.CompletedTask;
    private TaskCompletionSource _flushRequested = NewSignal();
    private bool _draining;
    private bool _disposed;

    public ArchitecturePersistQueue(IWorkspaceArchitectureRepository repository, TimeSpan? debounce = null)
    {
        _repository = repository ?? throw new ArgumentNullException(nameof(repository));
        _debounce = debounce ?? DefaultDebounce;
    }

    /// <summary>Replaces any record still waiting to be saved; starts the drain loop when it is idle.</summary>
    public void Enqueue(WorkspaceArchitectureRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        lock (_gate)
        {
            if (_disposed) return;
            string key = record.WorkspaceKey ?? string.Empty;
            if (!_pending.ContainsKey(key)) _pendingOrder.Enqueue(key);
            _pending[key] = record;
            if (_draining) return;

            _draining = true;
            if (_flushRequested.Task.IsCompleted) _flushRequested = NewSignal();
            _drainTask = Task.Run(DrainAsync);
        }
    }

    /// <summary>Skips the debounce and completes once every enqueued record has been written.</summary>
    public Task FlushAsync()
    {
        lock (_gate)
        {
            _flushRequested.TrySetResult();
            return _drainTask;
        }
    }

    private async Task DrainAsync()
    {
        while (true)
        {
            Task flushRequested;
            lock (_gate) flushRequested = _flushRequested.Task;

            if (_debounce > TimeSpan.Zero && !flushRequested.IsCompleted)
            {
                await Task.WhenAny(Task.Delay(_debounce), flushRequested).ConfigureAwait(false);
            }

            WorkspaceArchitectureRecord next;
            lock (_gate)
            {
                if (!_pendingOrder.TryDequeue(out var key))
                {
                    _draining = false;
                    return;
                }

                _pending.Remove(key, out next!);
            }

            try
            {
                await _repository.SaveArchitectureAsync(next).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Serilog.Log.Warning(ex, "[Architecture] Failed to save workspace architecture snapshot.");
            }
        }
    }

    /// <summary>Stops accepting records and waits (bounded) for the newest pending record to be written.</summary>
    public void Dispose()
    {
        Task drain;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _flushRequested.TrySetResult();
            drain = _drainTask;
        }

        try
        {
            if (!drain.Wait(DisposeFlushTimeout))
            {
                Serilog.Log.Warning("[Architecture] The last architecture save did not finish within {Seconds}s of closing.",
                    DisposeFlushTimeout.TotalSeconds);
            }
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "[Architecture] Flushing the architecture save queue failed.");
        }
    }

    private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
}
