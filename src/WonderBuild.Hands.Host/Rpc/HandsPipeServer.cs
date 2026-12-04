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

    private readonly string _pipeName;
    private readonly CommandRouter _router;
    private readonly Action<string> _log;
    private readonly CancellationTokenSource _stop = new();
    private readonly object _gate = new();
    private Connection? _active;
    private NamedPipeServerStream? _listening;
    private Task? _acceptLoop;

    public HandsPipeServer(string pipeName, CommandRouter router, Action<string> log)
    {
        _pipeName = pipeName;
        _router = router;
        _log = log;
    }

    public string PipeName => _pipeName;

    /// <summary>Raised when a Brain connects (it is then the active connection).</summary>
    public event Action? Connected;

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

    public void Dispose()
    {
        _stop.Cancel();
        lock (_gate)
        {
            _active?.Dispose();
            _active = null;
            _listening?.Dispose();
            _listening = null;
        }
        _log("Pipe server closed.");
    }

    // No PipeOptions.CurrentUserOnly: this host is netstandard2.0 (it runs in Visual Studio on .NET Framework), which
    // lacks it. The default pipe security already keeps other users from writing to the pipe.
    private NamedPipeServerStream CreateInstance() =>
        new(_pipeName, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);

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
                previous = _active;
                _active = connection;
            }
            if (previous != null)
            {
                _log("Closing the previous Brain connection: a new one replaced it.");
                previous.Dispose();
            }

            _log("Brain connected via Named Pipe!");
            Connected?.Invoke();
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
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
            _log($"Brain connection error: {ex.Message}");
        }
        finally
        {
            lock (_gate)
            {
                if (ReferenceEquals(_active, connection)) _active = null;
            }
            connection.Dispose();
            _log("Brain disconnected.");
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
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
            {
                _log($"Could not write to the Brain: {ex.Message}");
            }
            finally
            {
                _writeLock.Release();
            }
        }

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
    }
}
