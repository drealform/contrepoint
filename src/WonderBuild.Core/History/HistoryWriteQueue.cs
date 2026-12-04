using System;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Serilog;

namespace WonderBuild.Core.History;

public enum WriteQueueFlushReason
{
    DebounceTimeout,
    LifecycleBoundary,
    Shutdown
}

public sealed class HistoryWriteQueue : IAsyncDisposable
{
    private readonly Func<WriteQueueFlushReason, CancellationToken, Task> _flushHandler;
    private readonly TimeSpan _debounceWindow;

    /// <summary>The shutdown flush's share of the app's 3 s exit budget (see TaskSnapshotCoordinator.LifecycleDrainBudget).</summary>
    private static readonly TimeSpan ShutdownFlushTimeout = TimeSpan.FromMilliseconds(500);
    private readonly Channel<int> _signalChannel;
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _processLoopTask;
    private bool _isDisposed;

    public HistoryWriteQueue(
        Func<WriteQueueFlushReason, CancellationToken, Task> flushHandler,
        int debounceMs = 750)
    {
        _flushHandler = flushHandler ?? throw new ArgumentNullException(nameof(flushHandler));
        _debounceWindow = TimeSpan.FromMilliseconds(Math.Max(100, debounceMs));

        _signalChannel = Channel.CreateBounded<int>(new BoundedChannelOptions(1)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
            SingleWriter = false
        });

        _processLoopTask = Task.Run(ProcessLoopAsync);
    }

    public void RequestDebouncedFlush()
    {
        _signalChannel.Writer.TryWrite(1);
    }

    public async Task FlushImmediatelyAsync(CancellationToken ct = default)
    {
        try
        {
            await _flushHandler(WriteQueueFlushReason.LifecycleBoundary, ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            Log.Warning(ex, "[HistoryWriteQueue] Error during immediate flush.");
        }
    }

    private async Task ProcessLoopAsync()
    {
        var reader = _signalChannel.Reader;
        var token = _cts.Token;

        try
        {
            while (await reader.WaitToReadAsync(token))
            {
                while (reader.TryRead(out _)) { }

                // Debounce window
                try
                {
                    await Task.Delay(_debounceWindow, token);
                }
                catch (OperationCanceledException)
                {
                    break;
                }

                // Drain any signals that arrived during delay
                while (reader.TryRead(out _)) { }

                try
                {
                    await _flushHandler(WriteQueueFlushReason.DebounceTimeout, token);
                }
                catch (Exception ex) when (!token.IsCancellationRequested)
                {
                    Log.Error(ex, "[HistoryWriteQueue] Error flushing dirty history state.");
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Graceful shutdown
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_isDisposed) return;
        _isDisposed = true;

        _cts.Cancel();
        _signalChannel.Writer.TryComplete();

        try
        {
            await _processLoopTask;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Warning(ex, "[HistoryWriteQueue] Exception awaiting worker termination.");
        }

        // Final shutdown flush, within its share of the app's exit budget: it waits for a running write, which may not end.
        using var shutdownFlush = new CancellationTokenSource(ShutdownFlushTimeout);
        try
        {
            await _flushHandler(WriteQueueFlushReason.Shutdown, shutdownFlush.Token);
        }
        catch (OperationCanceledException) when (shutdownFlush.IsCancellationRequested)
        {
            Log.Warning("[HistoryWriteQueue] The shutdown flush did not finish within {Timeout}: a history write was still running.", ShutdownFlushTimeout);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "[HistoryWriteQueue] Error during shutdown flush.");
        }

        _cts.Dispose();
    }
}