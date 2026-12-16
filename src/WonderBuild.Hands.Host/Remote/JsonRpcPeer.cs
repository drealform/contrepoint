using System;
using System.Collections.Concurrent;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using WonderBuild.Hands.Host.Rpc;

namespace WonderBuild.Hands.Host.Remote;

/// <summary>
/// One side of a JSON-RPC 2.0 connection with one message per line (docs/editor-protocol.md, Transport): sends requests
/// and notifications, matches responses by id, and hands the other side's notifications to <see cref="Notified"/>.
/// Requests from the other side answer -32601: in the editor protocol only the app asks.
/// </summary>
public sealed class JsonRpcPeer : IDisposable
{
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    /// <summary>How long one write may wait for the lock and the other side; past it the connection is closed.</summary>
    public static readonly TimeSpan DefaultWriteTimeout = TimeSpan.FromSeconds(10);

    /// <summary>
    /// The longest line taken, in characters (default 64 Mi): documents come whole in <c>editor/documentSaved</c> and
    /// watched changes, so the limit is far above any source file, yet a line that never ends cannot fill the memory.
    /// </summary>
    public const int DefaultMaxLineLength = 64 * 1024 * 1024;

    private readonly Stream _stream;
    private readonly TimeSpan _writeTimeout;
    private readonly int _maxLineLength;
    private readonly char[] _chunk = new char[16 * 1024];
    private readonly StringBuilder _line = new();
    private int _chunkStart;
    private int _chunkEnd;
    private readonly StreamReader _reader;
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly ConcurrentDictionary<long, TaskCompletionSource<JsonElement>> _pending = new();
    private readonly CancellationTokenSource _closed = new();
    private readonly Action<string> _log;
    private long _nextId;
    private int _disposed;
    private Task? _readLoop;

    /// <param name="writeTimeout">How long a write may take (default <see cref="DefaultWriteTimeout"/>): a side that stops
    /// reading would otherwise hold every later write, and every request, for good.</param>
    /// <param name="maxLineLength">The longest line taken (default <see cref="DefaultMaxLineLength"/>); a longer one closes
    /// the connection.</param>
    public JsonRpcPeer(Stream stream, Action<string>? log = null, TimeSpan? writeTimeout = null, int maxLineLength = DefaultMaxLineLength)
    {
        _stream = stream;
        _writeTimeout = writeTimeout ?? DefaultWriteTimeout;
        _maxLineLength = maxLineLength;
        _log = log ?? (_ => { });
        _reader = new StreamReader(stream, Utf8, detectEncodingFromByteOrderMarks: false, bufferSize: 64 * 1024, leaveOpen: true);
    }

    /// <summary>A notification from the other side: its method and params (an undefined element when it sent none).</summary>
    public event Action<string, JsonElement>? Notified;

    /// <summary>The connection ended (the other side closed it, it failed, or this side was disposed). Raised once.</summary>
    public event Action? Closed;

    public bool IsOpen => !_closed.IsCancellationRequested;

    /// <summary>Starts reading. Call once, after subscribing to the events.</summary>
    public void Start() => _readLoop ??= Task.Run(ReadLoopAsync);

    /// <summary>
    /// Sends a request and waits for its result. Throws <see cref="RpcException"/> with the other side's code for an error
    /// answer, <see cref="TimeoutException"/> when none comes in time, and <see cref="IOException"/> when the connection
    /// ends first.
    /// </summary>
    public async Task<JsonElement> RequestAsync(string method, object? parameters, TimeSpan timeout, CancellationToken cancellationToken)
    {
        long id = Interlocked.Increment(ref _nextId);
        var answer = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        // A request whose write fails is failed again by Close() after this method has stopped awaiting it: observe it,
        // or the finalizer reports it as an unobserved task exception (seen live when a connection dropped mid-hello).
        _ = answer.Task.ContinueWith(t => _ = t.Exception, CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        _pending[id] = answer;
        try
        {
            if (!IsOpen) throw new IOException("The editor is not connected.");
            await WriteAsync(new RequestMessage { Id = id, Method = method, Params = parameters }).ConfigureAwait(false);
            using var timer = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _closed.Token);
            timer.CancelAfter(timeout);
            using (timer.Token.Register(() => answer.TrySetCanceled()))
            {
                try
                {
                    return await answer.Task.ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    if (!IsOpen) throw new IOException("The editor disconnected.");
                    throw new TimeoutException($"The editor did not answer '{method}' within {timeout.TotalSeconds:0.#} s.");
                }
            }
        }
        finally
        {
            _pending.TryRemove(id, out _);
        }
    }

    /// <summary>Sends a notification; dropped when the connection has ended.</summary>
    public Task NotifyAsync(string method, object? parameters) =>
        IsOpen ? WriteAsync(new NotificationMessage { Method = method, Params = parameters }) : Task.CompletedTask;

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        Close();
        try
        {
            _stream.Dispose();
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            // Already gone.
        }
        _reader.Dispose();
    }

    private void Close()
    {
        if (_closed.IsCancellationRequested) return;
        try
        {
            _closed.Cancel();
        }
        catch (ObjectDisposedException)
        {
            return;
        }
        foreach (var pending in _pending.Values) pending.TrySetException(new IOException("The editor disconnected."));
        try
        {
            Closed?.Invoke();
        }
        catch (Exception ex)
        {
            _log($"Handling the editor's disconnect failed: {ex.Message}");
        }
    }

    private async Task WriteAsync(object message)
    {
        byte[] bytes = Utf8.GetBytes(JsonSerializer.Serialize(message, CommandRouter.Json) + "\n");
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(_closed.Token);
        limit.CancelAfter(_writeTimeout);
        try
        {
            await _writeLock.WaitAsync(limit.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // The write holding the lock times out on its own and closes the connection.
            throw new IOException(IsOpen ? "Writing to the editor timed out." : "The editor disconnected.");
        }
        try
        {
            await _stream.WriteAsync(bytes, 0, bytes.Length, limit.Token).ConfigureAwait(false);
            await _stream.FlushAsync(limit.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException ex)
        {
            // Half a line may be out: the connection cannot be used again.
            if (IsOpen) _log($"The editor did not take a message within {_writeTimeout.TotalSeconds:0.#} s; closing the connection.");
            Close();
            throw new IOException("The editor disconnected.", ex);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException or NotSupportedException)
        {
            _log($"Could not write to the editor: {ex.Message}");
            Close();
            throw new IOException("The editor disconnected.", ex);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    private async Task ReadLoopAsync()
    {
        try
        {
            while (true)
            {
                string? line = await ReadLineAsync().ConfigureAwait(false);
                if (line == null) break;
                if (line.Trim().Length == 0) continue;
                Handle(line);
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
            // InvalidDataException (an IOException): a line past the limit.
            if (IsOpen) _log($"Editor connection error: {ex.Message}");
        }
        finally
        {
            Close();
        }
    }

    /// <summary>
    /// The next line without its <c>\n</c> (and a <c>\r</c> before it), or null at the end of the stream. Unlike
    /// <see cref="StreamReader.ReadLineAsync()"/>, a line longer than the limit throws <see cref="InvalidDataException"/>
    /// instead of growing without end.
    /// </summary>
    private async Task<string?> ReadLineAsync()
    {
        while (true)
        {
            if (_chunkStart == _chunkEnd)
            {
                _chunkEnd = await _reader.ReadAsync(_chunk, 0, _chunk.Length).ConfigureAwait(false);
                _chunkStart = 0;
                if (_chunkEnd == 0)
                {
                    if (_line.Length == 0) return null;
                    return TakeLine();
                }
            }
            int newline = Array.IndexOf(_chunk, '\n', _chunkStart, _chunkEnd - _chunkStart);
            int end = newline < 0 ? _chunkEnd : newline;
            if (_line.Length + (end - _chunkStart) > _maxLineLength)
            {
                _line.Clear();
                throw new InvalidDataException($"The editor sent a line longer than {_maxLineLength} characters.");
            }
            _line.Append(_chunk, _chunkStart, end - _chunkStart);
            _chunkStart = end;
            if (newline >= 0)
            {
                _chunkStart++;
                return TakeLine();
            }
        }
    }

    private string TakeLine()
    {
        if (_line.Length > 0 && _line[_line.Length - 1] == '\r') _line.Length--;
        string line = _line.ToString();
        _line.Clear();
        return line;
    }

    private void Handle(string line)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(line);
        }
        catch (JsonException ex)
        {
            _log($"The editor sent a line that is not JSON: {ex.Message}");
            return;
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return;
            bool hasId = root.TryGetProperty("id", out var id) && id.ValueKind is not JsonValueKind.Null;
            string? method = root.TryGetProperty("method", out var m) && m.ValueKind == JsonValueKind.String ? m.GetString() : null;

            if (method == null)
            {
                if (hasId && TryReadId(id, out long number) && _pending.TryGetValue(number, out var answer)) Complete(answer, root);
                return;
            }

            if (hasId)
            {
                // Only the app asks in this protocol.
                _ = WriteSafelyAsync(new ErrorMessage
                {
                    Id = id.Clone(),
                    Error = new ErrorBody { Code = RpcException.MethodNotFound, Message = $"Method not found: {method}" },
                });
                return;
            }

            var parameters = root.TryGetProperty("params", out var p) ? p.Clone() : default;
            try
            {
                Notified?.Invoke(method, parameters);
            }
            catch (Exception ex)
            {
                _log($"Handling the editor's '{method}' failed: {ex.Message}");
            }
        }
    }

    private async Task WriteSafelyAsync(object message)
    {
        try
        {
            await WriteAsync(message).ConfigureAwait(false);
        }
        catch (IOException)
        {
            // Logged by WriteAsync.
        }
    }

    private static bool TryReadId(JsonElement id, out long number)
    {
        if (id.ValueKind == JsonValueKind.Number && id.TryGetInt64(out number)) return true;
        if (id.ValueKind == JsonValueKind.String && long.TryParse(id.GetString(), out number)) return true;
        number = 0;
        return false;
    }

    private static void Complete(TaskCompletionSource<JsonElement> answer, JsonElement root)
    {
        if (root.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.Object)
        {
            int code = error.TryGetProperty("code", out var c) && c.TryGetInt32(out int n) ? n : RpcException.InternalError;
            string message = error.TryGetProperty("message", out var msg) && msg.ValueKind == JsonValueKind.String ? msg.GetString()! : "The editor reported an error.";
            answer.TrySetException(new RpcException(code, message));
            return;
        }
        answer.TrySetResult(root.TryGetProperty("result", out var result) ? result.Clone() : default);
    }

    private sealed class RequestMessage
    {
        public string Jsonrpc { get; set; } = "2.0";
        public long Id { get; set; }
        public string Method { get; set; } = "";
        public object? Params { get; set; }
    }

    private sealed class NotificationMessage
    {
        public string Jsonrpc { get; set; } = "2.0";
        public string Method { get; set; } = "";
        public object? Params { get; set; }
    }

    private sealed class ErrorMessage
    {
        public string Jsonrpc { get; set; } = "2.0";
        public JsonElement Id { get; set; }
        public ErrorBody Error { get; set; } = new();
    }

    private sealed class ErrorBody
    {
        public int Code { get; set; }
        public string Message { get; set; } = "";
    }
}
