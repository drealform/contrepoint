using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace WonderBuild.Hands.Conformance;

/// <summary>The host's answer to one request: a result or a JSON-RPC error.</summary>
public sealed record HandsResponse(JsonElement? Result, int? ErrorCode, string? ErrorMessage)
{
    public bool IsError => ErrorCode != null;

    public JsonElement RequireResult(string method) =>
        IsError ? throw new Xunit.Sdk.XunitException($"{method} failed ({ErrorCode}): {ErrorMessage}") : Result!.Value;
}

/// <summary>
/// A bare JSON-RPC client over the Hands pipe, as docs/hands-protocol.md describes it: one JSON object per line,
/// responses matched by id, notifications collected as they arrive.
/// </summary>
public sealed class HandsConnection : IAsyncDisposable
{
    private readonly NamedPipeClientStream _pipe;
    private readonly StreamWriter _writer;
    private readonly ConcurrentDictionary<string, TaskCompletionSource<HandsResponse>> _pending = new();
    private readonly ConcurrentQueue<(string Method, JsonElement Params)> _notifications = new();
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _readLoop;

    private HandsConnection(NamedPipeClientStream pipe)
    {
        _pipe = pipe;
        _writer = new StreamWriter(pipe, new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };
        _readLoop = Task.Run(ReadLoopAsync);
    }

    public static async Task<HandsConnection> ConnectAsync(string pipeName, TimeSpan timeout)
    {
        var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        await pipe.ConnectAsync((int)timeout.TotalMilliseconds);
        return new HandsConnection(pipe);
    }

    public async Task<HandsResponse> CallAsync(string method, object? parameters = null, TimeSpan? timeout = null)
    {
        string id = Guid.NewGuid().ToString("N");
        var tcs = new TaskCompletionSource<HandsResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = tcs;

        var request = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = method };
        if (parameters != null) request["params"] = JsonSerializer.SerializeToNode(parameters);
        await SendLineAsync(request.ToJsonString());

        var answered = await Task.WhenAny(tcs.Task, Task.Delay(timeout ?? TimeSpan.FromSeconds(60)));
        _pending.TryRemove(id, out _);
        if (answered != tcs.Task) throw new TimeoutException($"No answer to '{method}' in time.");
        return await tcs.Task;
    }

    /// <summary>Sends a raw line, for framing tests.</summary>
    public async Task SendLineAsync(string line)
    {
        await _writer.WriteAsync(line + "\n");
    }

    /// <summary>Waits for a notification of this method whose params satisfy the condition.</summary>
    public async Task<JsonElement> WaitForNotificationAsync(string method, Func<JsonElement, bool> condition, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            foreach (var (m, p) in _notifications)
            {
                if (m == method && condition(p)) return p;
            }
            await Task.Delay(50);
        }
        throw new TimeoutException($"No '{method}' notification in time.");
    }

    /// <summary>Responses that arrived for no pending request (e.g. a parse error, answered with id "unknown").</summary>
    public ConcurrentQueue<HandsResponse> UnmatchedResponses { get; } = new();

    private async Task ReadLoopAsync()
    {
        using var reader = new StreamReader(_pipe, new UTF8Encoding(false));
        try
        {
            while (!_cts.IsCancellationRequested && await reader.ReadLineAsync(_cts.Token) is { } line)
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                using var doc = JsonDocument.Parse(line);
                var root = doc.RootElement.Clone();

                if (root.TryGetProperty("method", out var method) && !root.TryGetProperty("id", out _))
                {
                    _notifications.Enqueue((method.GetString()!, root.TryGetProperty("params", out var p) ? p : default));
                    continue;
                }

                var response = new HandsResponse(
                    root.TryGetProperty("result", out var result) ? result : null,
                    root.TryGetProperty("error", out var error) ? error.GetProperty("code").GetInt32() : null,
                    root.TryGetProperty("error", out var err2) ? err2.GetProperty("message").GetString() : null);

                string? id = root.TryGetProperty("id", out var idProp) && idProp.ValueKind == JsonValueKind.String ? idProp.GetString() : null;
                if (id != null && _pending.TryGetValue(id, out var tcs)) tcs.TrySetResult(response);
                else UnmatchedResponses.Enqueue(response);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (IOException)
        {
        }
    }

    public async ValueTask DisposeAsync()
    {
        _cts.Cancel();
        await _pipe.DisposeAsync();
        try { await _readLoop; } catch { }
        _cts.Dispose();
    }
}
