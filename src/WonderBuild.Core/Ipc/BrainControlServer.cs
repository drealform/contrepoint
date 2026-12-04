using System;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace WonderBuild.Core.Ipc;

/// <summary>
/// Serves the Brain's control pipe (docs/hands-protocol.md, "Control pipe"): an editor window asks whether a Brain runs
/// and, if so, asks it to connect. One JSON-RPC request per connection, answered with the Brain's
/// <see cref="BrainControlStatus"/>; the Brain connects (or asks the user) after answering.
/// </summary>
public sealed class BrainControlServer : IAsyncDisposable
{
    private const int RequestTimeoutMs = 5_000;
    private const int PipeBusyRetryMs = 5_000;

    private readonly string _pipeName;
    private readonly Func<BrainControlStatus> _status;
    private readonly Action<BrainAttachRequest> _attach;
    private readonly CancellationTokenSource _cts = new();
    private Task? _loop;

    /// <param name="pipeName">The control pipe (<see cref="BrainControlProtocol.ControlPipeName"/>).</param>
    /// <param name="status">The Brain's status; called on a background thread, so it must be safe to read from one.</param>
    /// <param name="attach">Takes an attach request; called on a background thread and must return at once.</param>
    public BrainControlServer(string pipeName, Func<BrainControlStatus> status, Action<BrainAttachRequest> attach)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pipeName);
        _pipeName = pipeName;
        _status = status ?? throw new ArgumentNullException(nameof(status));
        _attach = attach ?? throw new ArgumentNullException(nameof(attach));
    }

    public string PipeName => _pipeName;

    public void Start()
    {
        if (_loop != null) return;
        _loop = Task.Run(() => RunAsync(_cts.Token));
    }

    private async Task RunAsync(CancellationToken ct)
    {
        Serilog.Log.Information("[BrainControl] Listening on control pipe '{PipeName}'.", _pipeName);
        bool first = true;
        // Linux and macOS: an instance that holds the listening socket while the waiting one accepts (see below).
        NamedPipeServerStream? standby = null;
        while (!ct.IsCancellationRequested)
        {
            NamedPipeServerStream server;
            try
            {
                // INVARIANT: a new instance listens as soon as one is connected (the previous one is served on the side).
                // With one instance at a time the name is missing between two requests, and Hands' status-then-attach
                // pair would find no Brain. The first instance claims the name, so no other process serves it beside us.
                // On Linux and macOS the instances share one Unix socket, closed when no instance is left waiting; an
                // accepted instance stops waiting at once, so a standby keeps the socket open until the next one waits
                // (without it back-to-back requests time out or are reset; BrainControlServerTests.RealPipe_…).
                var options = PipeOptions.Asynchronous | (first && OperatingSystem.IsWindows() ? PipeOptions.FirstPipeInstance : PipeOptions.None);
                server = standby ?? CreateInstance(options);
                standby = null;
                if (!OperatingSystem.IsWindows())
                {
                    try { standby = CreateInstance(PipeOptions.Asynchronous); }
                    catch { await server.DisposeAsync().ConfigureAwait(false); throw; }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Only one Brain per profile runs (BrainInstanceLockService), so this is a Brain still closing.
                Serilog.Log.Warning("[BrainControl] Control pipe '{PipeName}' is in use ({Message}); trying again.", _pipeName, ex.Message);
                try { await Task.Delay(PipeBusyRetryMs, ct).ConfigureAwait(false); } catch (OperationCanceledException) { break; }
                continue;
            }

            try
            {
                await server.WaitForConnectionAsync(ct).ConfigureAwait(false);
                first = false;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                await server.DisposeAsync().ConfigureAwait(false);
                break;
            }
            catch (Exception ex)
            {
                Serilog.Log.Debug("[BrainControl] Waiting for a control request failed: {Message}", ex.Message);
                await server.DisposeAsync().ConfigureAwait(false);
                continue;
            }

            _ = ServeAndCloseAsync(server, ct);
        }
        if (standby != null) await standby.DisposeAsync().ConfigureAwait(false);
        Serilog.Log.Information("[BrainControl] Control pipe '{PipeName}' closed.", _pipeName);
    }

    private NamedPipeServerStream CreateInstance(PipeOptions options) =>
        new(_pipeName, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte, options);

    private async Task ServeAndCloseAsync(NamedPipeServerStream server, CancellationToken ct)
    {
        try
        {
            await ServeAsync(server, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Serilog.Log.Debug("[BrainControl] A control request failed: {Message}", ex.Message);
        }
        finally
        {
            await server.DisposeAsync().ConfigureAwait(false);
        }
    }

    /// <summary>Reads one request line from <paramref name="stream"/> and writes its answer.</summary>
    internal async Task ServeAsync(Stream stream, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(RequestTimeoutMs);
        using var reader = new StreamReader(stream, new UTF8Encoding(false), detectEncodingFromByteOrderMarks: false, bufferSize: 1024, leaveOpen: true);
        var line = await reader.ReadLineAsync(timeout.Token).ConfigureAwait(false);
        var answer = Handle(line);
        var bytes = Encoding.UTF8.GetBytes(answer + "\n");
        await stream.WriteAsync(bytes, timeout.Token).ConfigureAwait(false);
        await stream.FlushAsync(timeout.Token).ConfigureAwait(false);
    }

    /// <summary>The answer line for one request line (JSON-RPC 2.0).</summary>
    internal string Handle(string? line)
    {
        JsonNode? id = null;
        try
        {
            if (string.IsNullOrWhiteSpace(line)) return Error(null, -32700, "Empty request.");
            var request = JsonNode.Parse(line) as JsonObject;
            if (request == null) return Error(null, -32700, "The request is not a JSON object.");
            id = request["id"]?.DeepClone();
            string? method = request["method"]?.GetValue<string>();

            switch (method)
            {
                case BrainControlProtocol.MethodStatus:
                    return Result(id, _status());

                case BrainControlProtocol.MethodAttach:
                    var attach = request["params"]?.Deserialize<BrainAttachRequest>();
                    if (attach == null || !IsBarePipeName(attach.PipeName))
                    {
                        return Error(id, -32602, "brain/attach needs the window's pipe name (letters, digits, '.', '_' or '-').");
                    }
                    if (attach.Reason is not (BrainControlProtocol.ReasonStartup or BrainControlProtocol.ReasonCommand))
                    {
                        return Error(id, -32602, $"brain/attach reason must be '{BrainControlProtocol.ReasonStartup}' or '{BrainControlProtocol.ReasonCommand}'.");
                    }
                    // The status before the request is acted on: the attach itself happens after this answer.
                    var status = _status();
                    _attach(attach);
                    return Result(id, status);

                default:
                    return Error(id, -32601, $"Unknown method '{method}'.");
            }
        }
        catch (JsonException ex)
        {
            return Error(id, -32700, $"The request is not valid JSON: {ex.Message}");
        }
        catch (InvalidOperationException ex)
        {
            return Error(id, -32602, $"The request has a field of the wrong type: {ex.Message}");
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "[BrainControl] Handling a control request failed.");
            return Error(id, -32603, $"The app could not handle the request: {ex.Message}");
        }
    }

    internal static bool IsBarePipeName(string? name)
    {
        if (string.IsNullOrEmpty(name)) return false;
        foreach (char c in name)
        {
            if (!(char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-')) return false;
        }
        return true;
    }

    private static string Result(JsonNode? id, BrainControlStatus status) =>
        new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = id,
            ["result"] = JsonSerializer.SerializeToNode(status)
        }.ToJsonString();

    private static string Error(JsonNode? id, int code, string message) =>
        new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = id ?? "unknown",
            ["error"] = new JsonObject { ["code"] = code, ["message"] = message }
        }.ToJsonString();

    public async ValueTask DisposeAsync()
    {
        try { _cts.Cancel(); } catch (ObjectDisposedException) { return; }
        if (_loop != null)
        {
            try { await _loop.ConfigureAwait(false); } catch { /* logged in the loop */ }
        }
        _cts.Dispose();
    }
}
