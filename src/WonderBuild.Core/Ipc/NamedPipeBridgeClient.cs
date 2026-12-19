using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace WonderBuild.Core.Ipc;

public sealed class NamedPipeBridgeClient : IAsyncDisposable
{
    /// <summary>
    /// Host lines are read as deep as the host writes them (<see cref="IpcJsonDepth.Max"/>): a symbol map's outline adds
    /// two levels per symbol level, and the default depth of 64 failed one deeper than about 31 levels.
    /// </summary>
    internal static readonly JsonDocumentOptions ReadDocument = new() { MaxDepth = IpcJsonDepth.Max };

    /// <summary>The typed reading of a response, as deep as <see cref="ReadDocument"/>; otherwise the defaults, as before.</summary>
    internal static readonly JsonSerializerOptions ReadJson = new() { MaxDepth = IpcJsonDepth.Max };

    // Changed only by RetargetAsync, under the connection lock (a connection always uses the name it was opened with).
    private volatile string _pipeName;
    private NamedPipeClientStream? _pipeStream;
    private StreamReader? _reader;
    private StreamWriter? _writer;
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly SemaphoreSlim _lifecycleLock = new(1, 1);
    private CancellationTokenSource? _readerCts;
    private volatile bool _disposed;

    // Telemetry & metrics
    private long _lastRoundTripMs;
    private long _totalCommandsSent;
    private long _totalTimeouts;
    private long _totalErrors;
    private DateTime? _lastActivityUtc;

    // In-flight command responses waiting for specific request IDs
    private readonly ConcurrentDictionary<string, TaskCompletionSource<string>> _pendingRequests = new();

    // Event fired whenever an unsolicited event (such as FOCUS_BRAIN or ACTIVE_FILE_CHANGED) arrives
    public event Action<string, JsonElement>? NotificationReceived;

    // Event fired when the IPC connection terminates or the host drops the pipe
    public event Action? Disconnected;

    public NamedPipeBridgeClient(string pipeName = WonderBuild.Core.Configuration.BrainLaunchOptions.DefaultHandsPipeName)
    {
        _pipeName = pipeName;
    }

    public bool IsConnected => !_disposed && _pipeStream?.IsConnected == true;
    public string PipeName => _pipeName;
    public long LastRoundTripMs => Volatile.Read(ref _lastRoundTripMs);
    public long TotalCommandsSent => Volatile.Read(ref _totalCommandsSent);
    public long TotalTimeouts => Volatile.Read(ref _totalTimeouts);
    public long TotalErrors => Volatile.Read(ref _totalErrors);
    public int PendingRequestCount => _pendingRequests.Count;
    public DateTime? LastActivityUtc => _lastActivityUtc;

    public IpcHealthSnapshot GetHealthSnapshot() =>
        new(IsConnected, _pipeName, LastRoundTripMs, TotalCommandsSent, TotalTimeouts, TotalErrors, PendingRequestCount, LastActivityUtc);

    public async Task ConnectAsync(int timeoutMs = 5000, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        await _lifecycleLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            if (IsConnected)
            {
                Serilog.Log.Debug("[IPC-Pipe] ConnectAsync called while already connected to '{PipeName}'.", _pipeName);
                return;
            }

            // Clear any stale handles left by a previous disconnected pipe before opening a new one.
            await CleanupConnectionLockedAsync().ConfigureAwait(false);

            Serilog.Log.Information("[IPC-Pipe] Connecting to pipe '{PipeName}' with {TimeoutMs}ms timeout on Thread #{ThreadId}...",
                _pipeName, timeoutMs, Environment.CurrentManagedThreadId);

            var pipeStream = new NamedPipeClientStream(".", _pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);

            try
            {
                Serilog.Log.Debug("[IPC-Pipe] Connecting ({TimeoutMs}ms timeout, cancellable)...", timeoutMs);
                await pipeStream.ConnectAsync(timeoutMs, ct).ConfigureAwait(false);
                Serilog.Log.Information("[IPC-Pipe] Kernel successfully established pipe handle to '{PipeName}'. [{AppVersion}]", 
                    _pipeName, BuildInfo.GetDisplayString("Contrepoint"));
                _lastActivityUtc = DateTime.UtcNow;
            }
            catch (TimeoutException)
            {
                // No editor serves the pipe (none running yet, or one that uses another pipe): the usual case at start-up.
                Serilog.Log.Information("[IPC-Pipe] No editor is serving pipe '{PipeName}'.", _pipeName);
                await pipeStream.DisposeAsync().ConfigureAwait(false);
                throw;
            }
            catch (Exception ex)
            {
                Serilog.Log.Warning("[IPC-Pipe] Failed to connect to pipe '{PipeName}': {Message}", _pipeName, ex.Message);
                await pipeStream.DisposeAsync().ConfigureAwait(false);
                throw;
            }

            try
            {
                Serilog.Log.Debug("[IPC-Pipe] Initializing StreamReader and StreamWriter...");
                _pipeStream = pipeStream;
                _reader = new StreamReader(_pipeStream, new UTF8Encoding(false), detectEncodingFromByteOrderMarks: false, bufferSize: 4096, leaveOpen: true);
                _writer = new StreamWriter(_pipeStream, new UTF8Encoding(false), bufferSize: 4096, leaveOpen: true) { AutoFlush = true };

                Serilog.Log.Debug("[IPC-Pipe] Spawning ListenLoop task...");
                _readerCts = new CancellationTokenSource();
                var readerToken = _readerCts.Token;
                _ = Task.Run(() => ListenLoopAsync(pipeStream, readerToken));

                Serilog.Log.Information("[IPC-Pipe] ConnectAsync fully complete for '{PipeName}'. Returning to caller.", _pipeName);
            }
            catch (Exception ex)
            {
                Serilog.Log.Error(ex, "[IPC-Pipe] Error setting up reader/writer for pipe '{PipeName}'.", _pipeName);
                await CleanupConnectionLockedAsync().ConfigureAwait(false);
                await pipeStream.DisposeAsync().ConfigureAwait(false);
                throw;
            }
        }
        finally
        {
            _lifecycleLock.Release();
        }
    }

    private async Task ListenLoopAsync(NamedPipeClientStream ownStream, CancellationToken ct)
    {
        Serilog.Log.Information("[IPC-Pipe] JSON-RPC ListenLoop started on Thread #{ThreadId}.", Environment.CurrentManagedThreadId);

        while (!ct.IsCancellationRequested && IsConnected && _reader != null)
        {
            try
            {
                var line = await _reader.ReadLineAsync(ct).ConfigureAwait(false);
                if (line == null)
                {
                    Serilog.Log.Warning("[IPC-Pipe] ListenLoop encountered EOF (pipe disconnected by host).");
                    break;
                }

                if (string.IsNullOrWhiteSpace(line)) continue;
                _lastActivityUtc = DateTime.UtcNow;

                JsonElement root;
                try
                {
                    using var doc = JsonDocument.Parse(line, ReadDocument);
                    root = doc.RootElement.Clone();
                }
                catch (JsonException ex)
                {
                    // One bad line says nothing about the next; only a read failure ends the connection.
                    Interlocked.Increment(ref _totalErrors);
                    Serilog.Log.Warning("[IPC-Pipe] Skipped a malformed message ({Error}): {Line}", ex.Message, IpcLogText.Preview(line, IpcLogText.PreviewChars));
                    continue;
                }

                // 1. Response to a pending client request (contains 'id' and does NOT define 'method')
                if (root.TryGetProperty("id", out var idProp) &&
                    idProp.ValueKind == JsonValueKind.String &&
                    idProp.GetString() is { } id &&
                    !root.TryGetProperty("method", out _))
                {
                    if (_pendingRequests.TryRemove(id, out var tcs))
                    {
                        tcs.TrySetResult(line);
                    }
                }
                // 2. Unsolicited JSON-RPC 2.0 Notification (contains 'method' without 'id') or server request
                else if (root.TryGetProperty("method", out var methodProp))
                {
                    var method = methodProp.GetString() ?? string.Empty;
                    NotificationReceived?.Invoke(method, root.TryGetProperty("params", out var paramsProp) ? paramsProp : root);
                }
                else
                {
                    Serilog.Log.Warning("[IPC-Pipe] Unrecognized message structure received: {Line}", IpcLogText.Preview(line, IpcLogText.PreviewChars));
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                Serilog.Log.Error(ex, "[IPC-Pipe] Error inside ListenLoop: {Message}", ex.Message);
                break;
            }
        }

        Serilog.Log.Information("[IPC-Pipe] ListenLoop terminated.");
        if (!_disposed)
        {
            // Only its own connection: after a retarget the client may already be connected to another window's pipe.
            await DisconnectAndNotifyAsync(new IOException("The editor (the Contrepoint extension) disconnected before answering."), ownStream).ConfigureAwait(false);
        }
    }

    public Task<JsonRpcResponse<TResponse>?> SendCommandAsync<TPayload, TResponse>(
        string method,
        TPayload? parameters = default,
        CancellationToken ct = default)
    {
        return SendCommandAsync<TPayload, TResponse>(method, parameters, timeoutMs: 30000, ct: ct);
    }

    public async Task<JsonRpcResponse<TResponse>?> SendCommandAsync<TPayload, TResponse>(
        string method,
        TPayload? parameters,
        int timeoutMs,
        CancellationToken ct = default)
    {
        if (!IsConnected || _writer == null)
        {
            Serilog.Log.Warning("[IPC-Pipe] Cannot send '{Method}': Client not connected (IsConnected={IsConnected}, WriterIsNull={WriterNull}).",
                method, IsConnected, _writer == null);
            throw new InvalidOperationException("Not connected to the editor (the Contrepoint extension).");
        }

        Interlocked.Increment(ref _totalCommandsSent);
        _lastActivityUtc = DateTime.UtcNow;

        var requestId = Guid.NewGuid().ToString("N");
        var request = new JsonRpcRequest<TPayload>(requestId, method, parameters);
        var jsonPayload = JsonSerializer.Serialize(request);

        var tcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);

        if (Serilog.Log.IsEnabled(Serilog.Events.LogEventLevel.Debug))
        {
            Serilog.Log.Debug("[IPC-Pipe] Dispatching ReqId={ReqId}, Method='{Method}', {Bytes} bytes: {Payload:l}",
                requestId, method, Encoding.UTF8.GetByteCount(jsonPayload),
                method == HandsBridgeClient.ActivateWindowMethod ? "[activation token withheld]" : IpcLogText.ForLog(jsonPayload));
        }

        bool pipeBroken = false;
        Exception? writeException = null;
        NamedPipeClientStream? writtenTo = null;

        // INVARIANT: the timeout runs from here, over the wait for the write lock, the write and the answer. A write
        // blocks while Hands is not reading the pipe; timed only from after the write, it would block for good and
        // hold the write lock, and with it every other request and the editor operation waiting on this one.
        using var timeoutCts = new CancellationTokenSource(timeoutMs);
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct, timeoutCts.Token);

        try
        {
            await _writeLock.WaitAsync(linkedCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            Interlocked.Increment(ref _totalTimeouts);
            Serilog.Log.Error("[IPC-Pipe] Request '{Method}' [ReqId: {RequestId}] timed out after {TimeoutMs}ms waiting to be written.", method, requestId, timeoutMs);
            throw new TimeoutException($"IPC Request '{method}' timed out after {timeoutMs}ms waiting to be written.");
        }

        try
        {
            // Local copies: a disconnect clears both under the connection lock, not this one. The stream is read first,
            // so a reconnect between the two reads can only pair an old stream with the new writer, never the reverse.
            writtenTo = _pipeStream;
            var writer = _writer;
            if (writer == null || !IsConnected)
            {
                throw new InvalidOperationException("Not connected to the editor (the Contrepoint extension).");
            }
            // Registered here, not before the wait for the write lock: a wait that is cancelled never reaches the
            // clean-up below, and the entry would stay pending until the next disconnect. Still before the write, so
            // the response cannot arrive first.
            _pendingRequests[requestId] = tcs;
            // INVARIANT: only the timeout stops a write. A caller cancelling halfway would leave part of the line in
            // the pipe and the writer's buffer, glued to the next request; the caller's cancel is honoured after it.
            await writer.WriteLineAsync(jsonPayload.AsMemory(), timeoutCts.Token).ConfigureAwait(false);
            await writer.FlushAsync(timeoutCts.Token).ConfigureAwait(false);
            if (ct.IsCancellationRequested)
            {
                // The caller gave up (e.g. a new task started and cancelled the correction pass's check): not a pipe fault.
                _pendingRequests.TryRemove(requestId, out _);
                Serilog.Log.Debug("[IPC-Pipe] Request cancelled by the caller after writing ReqId={ReqId}, Method='{Method}'", requestId, method);
                ct.ThrowIfCancellationRequested();
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested && !timeoutCts.IsCancellationRequested)
        {
            _pendingRequests.TryRemove(requestId, out _);
            throw;
        }
        catch (OperationCanceledException)
        {
            // Hands read nothing for the whole timeout. Part of the line may be in the pipe, so the next request
            // would be read glued to it: the connection is dropped (and reconnected) rather than reused.
            _pendingRequests.TryRemove(requestId, out _);
            Interlocked.Increment(ref _totalTimeouts);
            Serilog.Log.Error("[IPC-Pipe] Writing ReqId={ReqId}, Method='{Method}' timed out after {TimeoutMs}ms: Hands is not reading the pipe.", requestId, method, timeoutMs);
            pipeBroken = true;
            writeException = new TimeoutException($"IPC Request '{method}' timed out after {timeoutMs}ms: the editor (the Contrepoint extension) is not reading.");
        }
        catch (Exception ex)
        {
            _pendingRequests.TryRemove(requestId, out _);
            Interlocked.Increment(ref _totalErrors);
            Serilog.Log.Error(ex, "[IPC-Pipe] Failed to write payload for ReqId={ReqId}, Method='{Method}'", requestId, method);
            if (ex is IOException or ObjectDisposedException)
            {
                pipeBroken = true;
                writeException = ex;
            }
            else
            {
                throw;
            }
        }
        finally
        {
            _writeLock.Release();
        }

        if (pipeBroken)
        {
            string what = writeException is TimeoutException ? "stopped reading the pipe" : "pipe broke during write";
            // INVARIANT: a failed write ends only the connection it was written on. The read loop may have seen the same
            // break first and a reconnect may already have opened a new connection, which must stay open.
            await DisconnectAndNotifyAsync(new IOException($"The Contrepoint extension {what}.", writeException), onlyIfCurrent: writtenTo).ConfigureAwait(false);
            // The read loop may close the stream while this write still runs (the editor went away): that is a
            // disconnect too, reported as one, not as the stream's ObjectDisposedException.
            if (writeException is ObjectDisposedException disposed)
            {
                throw new IOException("The editor (the Contrepoint extension) disconnected before answering.", disposed);
            }
            throw writeException!;
        }

        var registration = linkedCts.Token.Register(() =>
        {
            if (_pendingRequests.TryRemove(requestId, out var removedTcs))
            {
                removedTcs.TrySetCanceled();
            }
        });

        var sw = Stopwatch.StartNew();
        try
        {
            // INVARIANT: the answer is parsed on the thread pool, never on the caller's (often the UI) thread. With only
            // ConfigureAwait(false), an answer that arrived before this await (every step above finished synchronously)
            // would continue right here, on the caller's thread; ForceYielding always leaves it.
            var rawResponse = await tcs.Task.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
            sw.Stop();
            Volatile.Write(ref _lastRoundTripMs, sw.ElapsedMilliseconds);
            _lastActivityUtc = DateTime.UtcNow;

            if (Serilog.Log.IsEnabled(Serilog.Events.LogEventLevel.Debug))
            {
                Serilog.Log.Debug("[IPC-Pipe] Received response for ReqId={ReqId}, Method='{Method}' in {Elapsed}ms, {Bytes} bytes, thread {ThreadId}: {Response:l}",
                    requestId, method, sw.ElapsedMilliseconds, Encoding.UTF8.GetByteCount(rawResponse), Environment.CurrentManagedThreadId, IpcLogText.ForLog(rawResponse));
            }
            return JsonSerializer.Deserialize<JsonRpcResponse<TResponse>>(rawResponse, ReadJson);
        }
        catch (TaskCanceledException)
        {
            sw.Stop();
            if (ct.IsCancellationRequested)
            {
                Serilog.Log.Debug("[IPC-Pipe] Request '{Method}' [ReqId: {RequestId}] canceled by caller.", method, requestId);
                throw new OperationCanceledException(ct);
            }

            Interlocked.Increment(ref _totalTimeouts);
            Serilog.Log.Error("[IPC-Pipe] Request '{Method}' [ReqId: {RequestId}] timed out after {TimeoutMs}ms.", method, requestId, timeoutMs);
            throw new TimeoutException($"IPC Request '{method}' timed out after {timeoutMs}ms.");
        }
        catch (Exception)
        {
            sw.Stop();
            Interlocked.Increment(ref _totalErrors);
            throw;
        }
        finally
        {
            await registration.DisposeAsync().ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Points the client at another editor window's pipe: the current connection (if any) is closed first, with the
    /// usual <see cref="Disconnected"/>, and the next <see cref="ConnectAsync"/> opens the new pipe.
    /// </summary>
    public async Task RetargetAsync(string pipeName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pipeName);
        ObjectDisposedException.ThrowIf(_disposed, this);

        await DisconnectAndNotifyAsync(new IOException("The Brain switched to another editor window.")).ConfigureAwait(false);
        await _lifecycleLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!string.Equals(_pipeName, pipeName, StringComparison.Ordinal))
            {
                Serilog.Log.Information("[IPC-Pipe] Editor pipe changed from '{Old}' to '{New}'.", _pipeName, pipeName);
                _pipeName = pipeName;
            }
        }
        finally
        {
            _lifecycleLock.Release();
        }
    }

    /// <summary>Closes the current connection, with the usual <see cref="Disconnected"/>; nothing when not connected.</summary>
    public Task DisconnectAsync() =>
        _disposed ? Task.CompletedTask : DisconnectAndNotifyAsync(new IOException("The Brain closed the connection to the editor."));

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;

        await _lifecycleLock.WaitAsync().ConfigureAwait(false);
        try
        {
            await CleanupConnectionLockedAsync().ConfigureAwait(false);
        }
        finally
        {
            _lifecycleLock.Release();
        }

        FailPendingRequests(new ObjectDisposedException(nameof(NamedPipeBridgeClient)));
        // Neither lock is disposed: a write ended by the cleanup above may still be on its way to Release _writeLock, and
        // the read loop, woken by the pipe closing, still takes _lifecycleLock to disconnect (DisconnectAndNotifyAsync).
        // A SemaphoreSlim that never handed out its wait handle holds nothing that needs disposing.
    }

    private async Task DisconnectAndNotifyAsync(Exception failureReason, NamedPipeClientStream? onlyIfCurrent = null)
    {
        bool hadConnection;
        await _lifecycleLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (onlyIfCurrent != null && !ReferenceEquals(_pipeStream, onlyIfCurrent)) return;
            hadConnection = await CleanupConnectionLockedAsync().ConfigureAwait(false);
        }
        finally
        {
            _lifecycleLock.Release();
        }

        FailPendingRequests(failureReason);
        if (hadConnection && !_disposed)
        {
            Disconnected?.Invoke();
        }
    }

    private async Task<bool> CleanupConnectionLockedAsync()
    {
        bool hadConnection = _pipeStream != null || _reader != null || _writer != null || _readerCts != null;
        if (!hadConnection) return false;

        var cts = _readerCts;
        var reader = _reader;
        var writer = _writer;
        var pipeStream = _pipeStream;

        _readerCts = null;
        _reader = null;
        _writer = null;
        _pipeStream = null;

        try { cts?.Cancel(); } catch (ObjectDisposedException) { }
        cts?.Dispose();
        reader?.Dispose();

        try
        {
            if (writer != null) await writer.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
            // Hands already closed its end: disposing the writer flushes into a broken pipe, and there is nobody left to
            // receive anything, so the release goes on. InvalidOperationException: a write is still stuck in the writer
            // (Hands not reading); disposing the pipe below ends it. Either way the caller must still fail the pending
            // requests and raise Disconnected.
            Serilog.Log.Debug("[IPC-Pipe] Writer of '{PipeName}' disposed after the pipe broke: {Message}", _pipeName, ex.Message);
        }
        finally
        {
            if (pipeStream != null) await pipeStream.DisposeAsync().ConfigureAwait(false);
        }

        return true;
    }

    /// <summary>Requests still waiting when the pipe drops can never be answered; fail them now instead of at their timeout.</summary>
    private void FailPendingRequests(Exception reason)
    {
        foreach (var id in _pendingRequests.Keys)
        {
            if (_pendingRequests.TryRemove(id, out var tcs)) tcs.TrySetException(reason);
        }
    }
}
