using System;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace WonderBuild.Hands.Host.Rpc;

/// <summary>
/// Serves the Hands pipe (docs/hands-protocol.md: Transport, Framing): one JSON-RPC message per line, the Brain as the
/// client. The newest client wins: when a second Brain connects, the first connection is closed, since it would keep
/// sending commands without getting notifications. Requests are answered concurrently; responses carry their id.
/// </summary>
public sealed class HandsPipeServer : IDisposable
{
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    /// <summary>The notification that tells the Brain this window is leaving (docs/hands-protocol.md).</summary>
    public const string HostDetaching = "window/hostDetaching";

    private readonly string _pipeName;
    private readonly CommandRouter _router;
    private readonly Action<string> _log;
    private readonly CancellationTokenSource _stop = new();
    private readonly object _gate = new();
    private Connection? _active;
    private NamedPipeServerStream? _listening;
    private Task? _acceptLoop;
    private bool _stopped;

    public HandsPipeServer(string pipeName, CommandRouter router, Action<string> log)
    {
        _pipeName = pipeName;
        _router = router;
        _log = log;
    }

    public string PipeName => _pipeName;

    /// <summary>Raised when a Brain connects (it is then the active connection).</summary>
    public event Action? Connected;

    /// <summary>
    /// Raised when the active Brain's connection ends (it closed or failed); not for one a new connection replaced, nor
    /// when the server itself stops.
    /// </summary>
    public event Action? Disconnected;

    public bool IsConnected
    {
        get
        {
            lock (_gate) return _active is { IsOpen: true };
        }
    }

    /// <summary>
    /// Creates the pipe and starts accepting Brains. Throws <see cref="IOException"/> when the pipe cannot be created.
    /// The first instance exists before this returns, so a Brain may connect at once.
    /// </summary>
    public void Start()
    {
        _listening = CreateInstance();
        _log($"Pipe server listening on: {_pipeName}");
        _acceptLoop = Task.Run(AcceptLoopAsync);
    }

    /// <summary>Sends a notification to the connected Brain; dropped (and logged) when none is connected.</summary>
    public void Notify(string method, object? parameters)
    {
        Connection? active;
        lock (_gate) active = _active;
        if (active is not { IsOpen: true })
        {
            _log($"[IPC Outbound WARN] Cannot send '{method}': Brain not connected.");
            return;
        }
        _ = active.WriteLineAsync(CommandRouter.Notification(method, parameters));
    }

    /// <summary>
    /// Stops serving without closing the Brain, as VS Code Hands does when its window closes: a connected Brain is told
    /// this window is leaving (window/hostDetaching), so it stays open and waits for a window to ask for it. Waits at
    /// most <paramref name="timeout"/> for the Brain to take the notification (a Brain that does not read gets none),
    /// then closes the connection. Returns at once when no Brain is connected.
    /// </summary>
    public async Task DetachAsync(TimeSpan timeout)
    {
        if (!TryStopServing(out var active)) return;
        if (active is not { IsOpen: true })
        {
            active?.Dispose();
            _log("Pipe server closed.");
            return;
        }

        var written = active.WriteLineAsync(CommandRouter.Notification(HostDetaching, new { }));
        bool told = await Task.WhenAny(written, Task.Delay(timeout)).ConfigureAwait(false) == written;
        // Closed, not disconnected: disconnecting a pipe discards whatever the Brain has not read yet.
        active.Close();
        _log(told
            ? "Pipe server closed; the app was told this window is leaving and stays open."
            : $"Pipe server closed; the app could not be told this window is leaving within {timeout.TotalMilliseconds:0} ms.");
    }

    public void Dispose()
    {
        if (!TryStopServing(out var active)) return;
        active?.Dispose();
        _log("Pipe server closed.");
    }

    /// <summary>
    /// Stops accepting Brains and takes the active connection (null when none), left open for the caller to close.
    /// False when the server was already stopped.
    /// </summary>
    private bool TryStopServing(out Connection? active)
    {
        _stop.Cancel();
        lock (_gate)
        {
            active = _active;
            _active = null;
            if (_stopped) return false;
            _stopped = true;
            _listening?.Dispose();
            _listening = null;
            return true;
        }
    }

    // Only this user may open it (CurrentUserPipe): with the default security any user could read, and a reader that
    // connects becomes the active connection.
    private NamedPipeServerStream CreateInstance() => CurrentUserPipe.Create(_pipeName);

    private async Task AcceptLoopAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            NamedPipeServerStream? instance;
            lock (_gate) instance = _listening;
            if (instance == null) return;

            try
            {
                await instance.WaitForConnectionAsync(_stop.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException)
            {
                return;
            }
            catch (IOException ex)
            {
                _log($"Pipe error while waiting for the Brain: {ex.Message}");
                instance.Dispose();
                if (!TryReplaceListening()) return;
                continue;
            }

            // The next instance exists before this one is handed over, so the pipe name never lapses.
            if (!TryReplaceListening())
            {
                instance.Dispose();
                return;
            }

            var connection = new Connection(instance, _log);
            Connection? previous;
            lock (_gate)
            {
                // Stopped (closed or detached) while this Brain connected: it is not served.
                if (_stopped)
                {
                    connection.Dispose();
                    return;
                }
                previous = _active;
                _active = connection;
            }
            if (previous != null)
            {
                _log("Closing the previous Brain connection: a new one replaced it.");
                previous.Dispose();
            }

            _log("Brain connected via Named Pipe!");
            try
            {
                Connected?.Invoke();
            }
            catch (Exception ex)
            {
                // A handler's failure must not stop this Brain from being served (nor end the accept loop).
                _log($"Handling the Brain's connect failed: {ex.Message}");
            }
            _ = Task.Run(() => ServeAsync(connection));
        }
    }

    private bool TryReplaceListening()
    {
        try
        {
            var next = CreateInstance();
            lock (_gate)
            {
                if (_stop.IsCancellationRequested)
                {
                    next.Dispose();
                    return false;
                }
                _listening = next;
            }
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log($"Could not create the next pipe instance: {ex.Message}");
            return false;
        }
    }

    private async Task ServeAsync(Connection connection)
    {
        try
        {
            while (true)
            {
                string? line = await connection.ReadLineAsync().ConfigureAwait(false);
                if (line == null) break;
                if (line.Trim().Length == 0) continue;
                _ = Task.Run(async () =>
                {
                    string? response = await _router.AnswerAsync(line, _stop.Token).ConfigureAwait(false);
                    if (response != null) await connection.WriteLineAsync(response).ConfigureAwait(false);
                });
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException or OperationCanceledException)
        {
            // A read pending when the server closes its end ends with one of these.
            _log($"Brain connection error: {ex.Message}");
        }
        finally
        {
            bool wasActive;
            lock (_gate)
            {
                wasActive = ReferenceEquals(_active, connection);
                if (wasActive) _active = null;
            }
            connection.Dispose();
            _log("Brain disconnected.");
            if (wasActive)
            {
                try
                {
                    Disconnected?.Invoke();
                }
                catch (Exception ex)
                {
                    _log($"Handling the Brain's disconnect failed: {ex.Message}");
                }
            }
        }
    }

    /// <summary>One Brain's connection: lines in, lines out, writes one at a time.</summary>
    private sealed class Connection : IDisposable
    {
        private readonly NamedPipeServerStream _pipe;
        private readonly StreamReader _reader;
        private readonly SemaphoreSlim _writeLock = new(1, 1);
        private readonly Action<string> _log;
        private int _disposed;

        public Connection(NamedPipeServerStream pipe, Action<string> log)
        {
            _pipe = pipe;
            _log = log;
            _reader = new StreamReader(pipe, Utf8, detectEncodingFromByteOrderMarks: false, bufferSize: 64 * 1024, leaveOpen: true);
        }

        public bool IsOpen => Volatile.Read(ref _disposed) == 0 && _pipe.IsConnected;

        public Task<string?> ReadLineAsync() => _reader.ReadLineAsync();

        public async Task WriteLineAsync(string line)
        {
            byte[] bytes = Utf8.GetBytes(line + "\n");
            await _writeLock.WaitAsync().ConfigureAwait(false);
            try
            {
                if (!IsOpen) return;
                await _pipe.WriteAsync(bytes, 0, bytes.Length).ConfigureAwait(false);
                await _pipe.FlushAsync().ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException or OperationCanceledException)
            {
                // A write still pending when the connection closes (a detach that timed out) ends with one of these.
                _log($"Could not write to the Brain: {ex.Message}");
            }
            finally
            {
                _writeLock.Release();
            }
        }

        /// <summary>Ends the connection at once: the Brain's end is forced closed and what it has not read is dropped.</summary>
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            try
            {
                if (_pipe.IsConnected) _pipe.Disconnect();
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
            {
                // Already gone.
            }
            _reader.Dispose();
            _pipe.Dispose();
        }

        /// <summary>Closes this end only: the Brain still reads what was written, then sees the pipe end.</summary>
        public void Close()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            _reader.Dispose();
            _pipe.Dispose();
        }
    }
}
