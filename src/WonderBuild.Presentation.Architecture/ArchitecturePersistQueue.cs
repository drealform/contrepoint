using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using WonderBuild.Architecture;

namespace WonderBuild.Presentation.Architecture;

/// <summary>
/// Saves the Architecture tab's record through one latest-wins slot per workspace, drained by a single background loop:
/// saves never overlap, a burst of edits is coalesced (after a short debounce) into one save, and the record written
/// last for a workspace is always the newest one enqueued for it. A failed save is logged and its record stays waiting
/// (unless a newer one of its workspace replaced it): the loop goes on with the other records, and the failed one is
/// tried again by the next enqueue, flush or dispose. A flush that ends with a record still unsaved fails.
/// </summary>
internal sealed class ArchitecturePersistQueue : IDisposable
{
    public static readonly TimeSpan DefaultDebounce = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan DisposeFlushTimeout = TimeSpan.FromSeconds(5);
    // Between the tries a close makes of a save that keeps failing (within DisposeFlushTimeout).
    private static readonly TimeSpan DisposeRetryPause = TimeSpan.FromMilliseconds(250);

    private readonly IWorkspaceArchitectureRepository _repository;
    private readonly TimeSpan _debounce;
    private readonly object _gate = new();
    // INVARIANT: a record waiting to be saved is replaced only by a newer record of the same workspace. After a switch
    // the new workspace's first save comes within the debounce of the previous workspace's last edit, and one shared
    // slot would drop that edit.
    private readonly Dictionary<string, WorkspaceArchitectureRecord> _pending = new(StringComparer.OrdinalIgnoreCase);
    private readonly Queue<string> _pendingOrder = new();
    // The drain loop: its result is the error of a save that left its record unsaved, null when everything was written.
    private Task<Exception?> _drainTask = Task.FromResult<Exception?>(null);
    private TaskCompletionSource _flushRequested = NewSignal();
    private bool _draining;
    private bool _disposed;
    // A flush or dispose came while a pass was running: the records that pass already failed to save get one more try.
    private bool _retryFailed;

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

            StartDrainLocked();
        }
    }

    /// <summary>
    /// Skips the debounce and completes once every enqueued record has been written. Records a save failed for are tried
    /// again first; when one still cannot be saved, the returned task fails (<see cref="IOException"/>) and it stays waiting.
    /// </summary>
    public Task FlushAsync()
    {
        lock (_gate)
        {
            if (!_draining)
            {
                if (_pendingOrder.Count == 0) return Task.CompletedTask;
                StartDrainLocked();
            }
            else
            {
                _retryFailed = true;
            }
            _flushRequested.TrySetResult();
            return ThrowIfUnsavedAsync(_drainTask);
        }
    }

    private static async Task ThrowIfUnsavedAsync(Task<Exception?> drain)
    {
        if (await drain.ConfigureAwait(false) is { } failure)
        {
            throw new IOException("The architecture could not be saved: " + failure.Message, failure);
        }
    }

    private void StartDrainLocked()
    {
        _draining = true;
        _retryFailed = false; // a new pass tries every record anyway
        if (_flushRequested.Task.IsCompleted) _flushRequested = NewSignal();
        _drainTask = Task.Run(DrainAsync);
    }

    private async Task<Exception?> DrainAsync()
    {
        // Records whose save failed in this pass (by reference): when only they are left, the pass ends with the error.
        var failed = new HashSet<WorkspaceArchitectureRecord>(ReferenceEqualityComparer.Instance);
        Exception? lastFailure = null;
        while (true)
        {
            Task flushRequested;
            lock (_gate)
            {
                if (_retryFailed)
                {
                    _retryFailed = false;
                    failed.Clear();
                }
                // Only failed records left: the pass ends now, without waiting out another debounce.
                if (_pending.Count > 0 && _pending.Values.All(failed.Contains))
                {
                    _draining = false;
                    return lastFailure;
                }
                flushRequested = _flushRequested.Task;
            }

            if (_debounce > TimeSpan.Zero && !flushRequested.IsCompleted)
            {
                await Task.WhenAny(Task.Delay(_debounce), flushRequested).ConfigureAwait(false);
            }

            WorkspaceArchitectureRecord next;
            string key;
            lock (_gate)
            {
                if (!_pendingOrder.TryDequeue(out key!))
                {
                    _draining = false;
                    return null;
                }

                _pending.Remove(key, out next!);
                if (failed.Contains(next))
                {
                    // Already failed in this pass: it waits at the back while other records are tried, and ends the
                    // pass once only failed records are left.
                    _pending[key] = next;
                    _pendingOrder.Enqueue(key);
                    if (_pending.Values.All(failed.Contains))
                    {
                        _draining = false;
                        return lastFailure;
                    }
                    continue;
                }
            }

            try
            {
                await _repository.SaveArchitectureAsync(next).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Serilog.Log.Warning(ex, "[Architecture] Failed to save workspace architecture snapshot; it stays waiting to be saved.");
                lock (_gate)
                {
                    failed.Add(next);
                    lastFailure = ex;
                    // A newer record of the workspace enqueued meanwhile replaces it, as an enqueue would.
                    if (!_pending.ContainsKey(key))
                    {
                        _pending[key] = next;
                        _pendingOrder.Enqueue(key);
                    }
                }
            }
        }
    }

    /// <summary>
    /// Stops accepting records and waits (bounded) for the newest pending record to be written. A save that fails is tried
    /// again while the time allows; a record still unsaved at the end is logged as an error, with its workspace.
    /// </summary>
    public void Dispose()
    {
        Task<Exception?> drain;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            // A record whose save failed earlier gets one more try.
            if (!_draining && _pendingOrder.Count > 0) StartDrainLocked();
            else if (_draining) _retryFailed = true;
            _flushRequested.TrySetResult();
            drain = _drainTask;
        }

        var closing = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            while (true)
            {
                var left = DisposeFlushTimeout - closing.Elapsed;
                if (left <= TimeSpan.Zero || !drain.Wait(left))
                {
                    Serilog.Log.Warning("[Architecture] The last architecture save did not finish within {Seconds}s of closing.",
                        DisposeFlushTimeout.TotalSeconds);
                    return;
                }
                if (drain.Result is not { } failure) return;

                if (closing.Elapsed + DisposeRetryPause >= DisposeFlushTimeout)
                {
                    LogUnsaved(failure);
                    return;
                }
                Thread.Sleep(DisposeRetryPause);
                lock (_gate)
                {
                    if (_draining || _pendingOrder.Count == 0) return;
                    StartDrainLocked();
                    _flushRequested.TrySetResult();
                    drain = _drainTask;
                }
            }
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "[Architecture] Flushing the architecture save queue failed.");
        }
    }

    private void LogUnsaved(Exception failure)
    {
        string[] workspaces;
        lock (_gate) workspaces = _pending.Keys.ToArray();
        Serilog.Log.Error(failure, "[Architecture] The architecture of {Workspaces} could not be saved before closing; its last changes are lost.",
            string.Join(", ", workspaces));
    }

    private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
}
