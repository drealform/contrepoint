using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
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
/// Requests from the other side go to the router it was given (the editor's methods on a plugin's side, the plugin's
/// few requests on the app's side); without one, or for a method it lacks, they answer -32601.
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

    /// <summary>
    /// The longest line taken before <see cref="Admit"/> has let one through, in characters: until then any local program
    /// may be on the other end, and the app's hello is a few hundred characters.
    /// </summary>
    public const int PreAdmissionMaxLineLength = 4096;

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
    private readonly CommandRouter? _requests;
    private long _nextId;
    private int _disposed;
    private Task? _readLoop;
    private int _admitted;

    /// <param name="writeTimeout">How long a write may take (default <see cref="DefaultWriteTimeout"/>): a side that stops
    /// reading would otherwise hold every later write, and every request, for good.</param>
    /// <param name="maxLineLength">The longest line taken (default <see cref="DefaultMaxLineLength"/>); a longer one closes
    /// the connection.</param>
    /// <param name="requests">Answers the other side's requests; null answers them all -32601.</param>
    public JsonRpcPeer(Stream stream, Action<string>? log = null, TimeSpan? writeTimeout = null, int maxLineLength = DefaultMaxLineLength, CommandRouter? requests = null)
    {
        _stream = stream;
        _requests = requests;
        _writeTimeout = writeTimeout ?? DefaultWriteTimeout;
        _maxLineLength = maxLineLength;
        _log = log ?? (_ => { });
        _reader = new StreamReader(stream, Utf8, detectEncodingFromByteOrderMarks: false, bufferSize: 64 * 1024, leaveOpen: true);
    }

    /// <summary>A notification from the other side: its method and params (an undefined element when it sent none).</summary>
    public event Action<string, JsonElement>? Notified;

    /// <summary>
    /// An answer to one of the other side's requests went out (written and flushed): its method. Raised on the writing
    /// thread; a side that must not act before the other side has its answer (a plugin's hello) waits for this.
    /// </summary>
    public event Action<string>? Answered;

    /// <summary>The connection ended (the other side closed it, it failed, or this side was disposed). Raised once.</summary>
    public event Action? Closed;

    /// <summary>The most notifications held before <see cref="Release"/>; later ones are dropped (and logged).</summary>
    public const int MaxHeldNotifications = 64;

    /// <summary>
    /// Set before <see cref="Start"/> when the side's handlers are wired only after the handshake (the app's editor
    /// session: the editor host and the app subscribe once the hello is answered). Notifications are then held, in order,
    /// and <see cref="Closed"/> deferred, until <see cref="Release"/>: a plugin's <c>editor/attach</c> or
    /// <c>editor/leaving</c> sent right after its hello answer was dropped while nothing was subscribed yet.
    /// </summary>
    /// <remarks>
    /// INVARIANT: subscribers see the notifications in the order they were read, and <see cref="Closed"/> after every one
    /// read before the connection ended (a plugin's <c>editor/leaving</c> comes before its disconnect). At most
    /// <see cref="MaxHeldNotifications"/> are held: the oldest are kept. <see cref="Dispose"/> drops what is held and
    /// raises a deferred <see cref="Closed"/>, so a side that never got to release holds nothing for good.
    /// </remarks>
    public bool HoldsNotifications { get; set; }

    private readonly object _holdGate = new();
    private readonly Queue<(string Method, JsonElement Params)> _held = new();
    private bool _released;

    // A release is handing held notifications on (outside the gate). INVARIANT: one drainer at a time; a second Release
    // or the Dispose meanwhile leaves the end (the switch to direct delivery, and a pending Closed) to that drainer.
    private bool _draining;
    private bool _closePending;
    private bool _heldFullLogged;
    private int _closedRaised;

    public bool IsOpen => !_closed.IsCancellationRequested;

    /// <summary>
    /// Set before <see cref="Start"/> when the other side must prove itself first (an editor plugin on the Windows editor
    /// pipe: the app's hello with its token). Until it has returned true once, it sees every line read before anything
    /// else does: the JSON object, or null for a line that is not one. False disposes the peer at once, the line and
    /// everything after it unhandled and unanswered (requests, notifications and responses alike). Lines are taken up to
    /// <see cref="PreAdmissionMaxLineLength"/> characters until then.
    /// </summary>
    public Func<JsonElement?, bool>? Admit { get; set; }

    /// <summary>Starts reading. Call once, after subscribing to the events (or after setting <see cref="HoldsNotifications"/>).</summary>
    public void Start() => _readLoop ??= Task.Run(ReadLoopAsync);

    /// <summary>
    /// Hands the held notifications to <see cref="Notified"/> in order, then raises <see cref="Closed"/> if the connection
    /// ended meanwhile; from then on each is handed on as it is read. Call once the handlers are subscribed; later calls
    /// do nothing.
    /// </summary>
    public void Release() => Release(deliver: true);

    /// <param name="deliver">False when disposing: the held notifications are dropped (their handlers may be gone),
    /// and only a pending <see cref="Closed"/> is raised.</param>
    private void Release(bool deliver)
    {
        while (true)
        {
            List<(string Method, JsonElement Params)> batch;
            lock (_holdGate)
            {
                if (_released) return;
                if (!deliver || Volatile.Read(ref _disposed) != 0) _held.Clear();
                if (_draining) return;
                if (_held.Count == 0)
                {
                    // Nothing left: later notifications go straight on (the read loop, one at a time, after these).
                    _released = true;
                    batch = new List<(string Method, JsonElement Params)>();
                }
                else
                {
                    batch = new List<(string Method, JsonElement Params)>(_held);
                    _held.Clear();
                    _draining = true;
                }
            }
            if (batch.Count == 0)
            {
                if (Volatile.Read(ref _closePending)) RaiseClosed();
                return;
            }
            // Delivered outside the lock; one read meanwhile is held and taken by the next round, after these.
            try
            {
                foreach (var (method, parameters) in batch)
                {
                    if (Volatile.Read(ref _disposed) != 0) break; // disposed meanwhile: its handlers may be gone
                    Deliver(method, parameters);
                }
            }
            finally
            {
                lock (_holdGate) _draining = false;
            }
        }
    }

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
        Release(deliver: false);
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
        lock (_holdGate)
        {
            // Held notifications go first: Closed follows them at Release.
            if (HoldsNotifications && !_released)
            {
                _closePending = true;
                return;
            }
        }
        RaiseClosed();
    }

    private void RaiseClosed()
    {
        if (Interlocked.Exchange(ref _closedRaised, 1) != 0) return;
        try
        {
            Closed?.Invoke();
        }
        catch (Exception ex)
        {
            _log($"Handling the editor's disconnect failed: {ex.Message}");
        }
    }

    private Task WriteAsync(object message) => WriteLineAsync(JsonSerializer.Serialize(message, CommandRouter.Json));

    private async Task WriteLineAsync(string json)
    {
        byte[] bytes = Utf8.GetBytes(json + "\n");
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
            // Stops once closed: lines already read into the buffer are not handled after a Dispose.
            while (IsOpen)
            {
                string? line = await ReadLineAsync().ConfigureAwait(false);
                if (line == null) break;
                if (line.Trim().Length == 0 || !IsOpen) continue;
                Handle(line);
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or ObjectDisposedException or InvalidOperationException)
        {
            // InvalidDataException: a line past the limit.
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
            int limit = Admit != null && Volatile.Read(ref _admitted) == 0 ? Math.Min(PreAdmissionMaxLineLength, _maxLineLength) : _maxLineLength;
            if (_line.Length + (end - _chunkStart) > limit)
            {
                _line.Clear();
                throw new InvalidDataException($"The editor sent a line longer than {limit} characters.");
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
            // As deep as a symbol tree goes (CommandRouter.MaxJsonDepth): past the default 64, an answer with a deep
            // outline was dropped here, and its request timed out.
            document = JsonDocument.Parse(line, CommandRouter.Document);
        }
        catch (JsonException ex)
        {
            if (!Admitted(null)) return;
            _log($"The editor sent a line that is not JSON: {ex.Message}");
            return;
        }

        using (document)
        {
            var root = document.RootElement;
            if (!Admitted(root.ValueKind == JsonValueKind.Object ? root : null)) return;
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
                if (_requests != null)
                {
                    // Answered without holding up the read loop: a request may wait on the user (a confirmation) while
                    // others come and go.
                    _ = AnswerSafelyAsync(_requests, method, line);
                    return;
                }
                _ = WriteSafelyAsync(new ErrorMessage
                {
                    Id = id.Clone(),
                    Error = new ErrorBody { Code = RpcException.MethodNotFound, Message = $"Method not found: {method}" },
                });
                return;
            }

            var parameters = root.TryGetProperty("params", out var p) ? p.Clone() : default;
            lock (_holdGate)
            {
                if (HoldsNotifications && !_released)
                {
                    if (_held.Count < MaxHeldNotifications) _held.Enqueue((method, parameters));
                    else if (!_heldFullLogged)
                    {
                        _heldFullLogged = true;
                        _log($"More than {MaxHeldNotifications} notifications before the handlers were ready; '{method}' and later ones are dropped until then.");
                    }
                    return;
                }
            }
            Deliver(method, parameters);
        }
    }

    private void Deliver(string method, JsonElement parameters)
    {
        try
        {
            Notified?.Invoke(method, parameters);
        }
        catch (Exception ex)
        {
            _log($"Handling the editor's '{method}' failed: {ex.Message}");
        }
    }

    /// <summary>
    /// True when the line may be handled: no <see cref="Admit"/>, or it has let a line through (this one, or one before).
    /// A refused line disposes the peer, so nothing after it is read either.
    /// </summary>
    private bool Admitted(JsonElement? message)
    {
        if (Admit is not { } admit || Volatile.Read(ref _admitted) != 0) return true;
        bool admitted;
        try
        {
            admitted = admit(message);
        }
        catch (Exception ex)
        {
            _log($"Checking the other side's first message failed: {ex.Message}");
            admitted = false;
        }
        if (admitted)
        {
            Volatile.Write(ref _admitted, 1);
            return true;
        }
        Dispose();
        return false;
    }

    /// <summary>The router's answer to one request line (it never throws; its errors are JSON-RPC errors).</summary>
    private async Task AnswerSafelyAsync(CommandRouter router, string method, string line)
    {
        string? answer = await router.AnswerAsync(line, _closed.Token).ConfigureAwait(false);
        if (answer == null || !IsOpen) return;
        try
        {
            await WriteLineAsync(answer).ConfigureAwait(false);
        }
        catch (IOException)
        {
            // Logged by WriteLineAsync.
            return;
        }
        try
        {
            Answered?.Invoke(method);
        }
        catch (Exception ex)
        {
            _log($"Handling the answer to '{method}' failed: {ex.Message}");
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
