using System.Diagnostics;
using System.IO.Pipes;
using WonderBuild.Core.Ipc;
using WonderBuild.Tests.Shared;

namespace WonderBuild.Core.Tests.Ipc;

public sealed class NamedPipeBridgeClientTests
{
    private static async Task<(NamedPipeServerStream Server, NamedPipeBridgeClient Client, StreamReader ServerReader)> ConnectAsync()
    {
        string name = "wbt-" + Guid.NewGuid().ToString("N")[..12];
        var server = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        var client = new NamedPipeBridgeClient(name);
        await Task.WhenAll(server.WaitForConnectionAsync(), client.ConnectAsync(5000));
        return (server, client, new StreamReader(server));
    }

    [Fact]
    public async Task APendingRequest_FailsAsSoonAsHandsDisconnects_NotAtItsTimeout()
    {
        var (server, client, reader) = await ConnectAsync();
        await using var _ = client;
        var stopwatch = Stopwatch.StartNew();

        var send = client.SendCommandAsync<object, object>("test/never", new { }, timeoutMs: 20000);
        await reader.ReadLineAsync();
        server.Dispose();

        await Assert.ThrowsAsync<IOException>(() => send);
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(10), $"took {stopwatch.Elapsed}");
    }

    [Fact]
    public async Task ARequest_CancelledBeforeItIsWritten_LeavesNothingPending()
    {
        var (server, client, _) = await ConnectAsync();
        await using var __ = client;
        using var ___ = server;
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => client.SendCommandAsync<object, object>("test/cancelled", new { }, timeoutMs: 10000, ct: cancelled.Token));

        Assert.Equal(0, client.PendingRequestCount);
    }

    [Fact]
    public async Task AMalformedLine_IsSkipped_AndTheNextResponseStillArrives()
    {
        var (server, client, reader) = await ConnectAsync();
        await using var _ = client;
        using var __ = server;
        var writer = new StreamWriter(server) { AutoFlush = true };

        var send = client.SendCommandAsync<object, string>("test/echo", new { }, timeoutMs: 10000);
        string request = (await reader.ReadLineAsync())!;
        string id = System.Text.Json.JsonDocument.Parse(request).RootElement.GetProperty("id").GetString()!;

        await writer.WriteLineAsync("{ this is not json");
        await writer.WriteLineAsync($$"""{"jsonrpc":"2.0","id":"{{id}}","result":"ok"}""");

        var response = await send;
        Assert.NotNull(response);
        Assert.Equal("ok", response.Result);
        Assert.True(client.IsConnected);
        Assert.Equal(1, client.TotalErrors);
    }

    [Fact]
    public async Task AResponse_ToARequestSentFromTheUiThread_IsParsedOffIt()
    {
        var (server, client, reader) = await ConnectAsync();
        await using var _ = client;
        using var __ = server;
        using var ui = new UiThreadContext();
        var writer = new StreamWriter(server) { AutoFlush = true };

        var send = ui.RunAsync(() => client.SendCommandAsync<object, ThreadProbe>("test/probe", new { }, timeoutMs: 10000));
        string request = (await reader.ReadLineAsync())!;
        string id = System.Text.Json.JsonDocument.Parse(request).RootElement.GetProperty("id").GetString()!;
        await writer.WriteLineAsync($$$"""{"jsonrpc":"2.0","id":"{{{id}}}","result":{}}""");

        var response = await send;
        Assert.NotNull(response?.Result);
        Assert.NotEqual(ui.ThreadId, response.Result.ParsedOnThread);
    }

    /// <summary>Records the thread its JSON was read on.</summary>
    [System.Text.Json.Serialization.JsonConverter(typeof(ThreadProbeConverter))]
    public sealed record ThreadProbe(int ParsedOnThread);

    private sealed class ThreadProbeConverter : System.Text.Json.Serialization.JsonConverter<ThreadProbe>
    {
        public override ThreadProbe Read(ref System.Text.Json.Utf8JsonReader reader, Type typeToConvert, System.Text.Json.JsonSerializerOptions options)
        {
            using var _ = System.Text.Json.JsonDocument.ParseValue(ref reader);
            return new ThreadProbe(Environment.CurrentManagedThreadId);
        }

        public override void Write(System.Text.Json.Utf8JsonWriter writer, ThreadProbe value, System.Text.Json.JsonSerializerOptions options) =>
            throw new NotSupportedException();
    }

    [Fact]
    public async Task Connecting_CanBeCancelled_BeforeItsTimeout()
    {
        await using var client = new NamedPipeBridgeClient("wbt-abs-" + Guid.NewGuid().ToString("N")[..12]);
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));
        var stopwatch = Stopwatch.StartNew();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.ConnectAsync(20000, cts.Token));
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(5), $"took {stopwatch.Elapsed}");
    }

    [Fact]
    public async Task CallerCancellation_ThrowsAndIsNotCountedAsATimeout()
    {
        var (server, client, reader) = await ConnectAsync();
        await using var _ = client;
        using var __ = server;
        using var cts = new CancellationTokenSource();

        var send = client.SendCommandAsync<object, object>("test/never", new { }, timeoutMs: 20000, ct: cts.Token);
        await reader.ReadLineAsync();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => send);
        Assert.Equal(0, client.TotalTimeouts);
    }

    [Fact]
    public async Task AWrite_HandsNeverReads_TimesOutAndDropsTheConnection_InsteadOfBlocking()
    {
        string name = "wbt-" + Guid.NewGuid().ToString("N")[..12];
        // Small buffers and a server that never reads: a large request cannot be written.
        using var server = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 4096, 4096);
        await using var client = new NamedPipeBridgeClient(name);
        await Task.WhenAll(server.WaitForConnectionAsync(), client.ConnectAsync(5000));
        var stopwatch = Stopwatch.StartNew();

        var stuck = client.SendCommandAsync<object, object>("test/big", new { text = new string('x', 4_000_000) }, timeoutMs: 500);
        var queued = client.SendCommandAsync<object, object>("test/small", new { }, timeoutMs: 500);

        await Assert.ThrowsAsync<TimeoutException>(() => stuck);
        await Assert.ThrowsAnyAsync<Exception>(() => queued); // timed out waiting, or failed on the dropped connection
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(10), $"took {stopwatch.Elapsed}");
        Assert.False(client.IsConnected);
        Assert.Equal(0, client.PendingRequestCount);
    }

    [Fact]
    public async Task ACallerCancellingHalfwayThroughAWrite_LeavesTheNextRequestReadable()
    {
        string name = "wbt-" + Guid.NewGuid().ToString("N")[..12];
        // Small buffers and a server that is not reading yet: the large request is stuck partly written.
        using var server = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 4096, 4096);
        await using var client = new NamedPipeBridgeClient(name);
        await Task.WhenAll(server.WaitForConnectionAsync(), client.ConnectAsync(5000));
        using var cts = new CancellationTokenSource();

        var big = client.SendCommandAsync<object, object>("test/big", new { text = new string('x', 200_000) }, timeoutMs: 10000, ct: cts.Token);
        var wait = TimeSpan.FromSeconds(5);
        // The first byte arriving proves the write has begun; 200 KB through a 4 KB pipe is then stuck partway. (A fixed
        // pause here let a slow runner cancel before the write started.) The byte goes back in front of the first line.
        var firstByte = new byte[1];
        Assert.Equal(1, await server.ReadAsync(firstByte).AsTask().WaitAsync(wait));
        cts.Cancel();

        var reader = new StreamReader(server);
        var firstLine = reader.ReadLineAsync().ContinueWith(t => (char)firstByte[0] + t.Result, TaskScheduler.Default);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => big.WaitAsync(wait));
        var small = client.SendCommandAsync<object, object>("test/small", new { }, timeoutMs: 150);
        string[] lines = { (await firstLine.WaitAsync(wait))!, (await reader.ReadLineAsync().WaitAsync(wait))! };

        foreach (string line in lines) System.Text.Json.JsonDocument.Parse(line).Dispose();
        Assert.Contains("test/small", lines[1]);
        await Assert.ThrowsAsync<TimeoutException>(() => small);
    }

    /// <summary>
    /// A disconnect while a write is stuck (Hands not reading) disposes the writer mid-write: the release must still
    /// fail the requests waiting for an answer and raise Disconnected, or the UI shows connected and nothing reconnects.
    /// </summary>
    [Fact]
    public async Task ADisconnect_DuringAStuckWrite_StillFailsPendingRequestsAndRaisesDisconnected()
    {
        string name = "wbt-" + Guid.NewGuid().ToString("N")[..12];
        using var server = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 4096, 4096);
        await using var client = new NamedPipeBridgeClient(name);
        await Task.WhenAll(server.WaitForConnectionAsync(), client.ConnectAsync(5000));
        var disconnected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        client.Disconnected += () => disconnected.TrySetResult();
        var wait = TimeSpan.FromSeconds(5);

        var answered = client.SendCommandAsync<object, object>("test/waits", new { }, timeoutMs: 20000);
        for (int i = 0; i < 200 && client.PendingRequestCount == 0; i++) await Task.Delay(10);
        var stuck = client.SendCommandAsync<object, object>("test/big", new { text = new string('x', 400_000) }, timeoutMs: 20000);
        await Task.Delay(150); // the big write fills the pipe and blocks

        var disconnect = client.DisconnectAsync();
        var error = await Record.ExceptionAsync(() => disconnect.WaitAsync(wait));

        Assert.Null(error);
        await disconnected.Task.WaitAsync(wait);
        await Assert.ThrowsAsync<IOException>(() => answered.WaitAsync(wait));
        await Assert.ThrowsAnyAsync<Exception>(() => stuck.WaitAsync(wait));
        Assert.False(client.IsConnected);
        Assert.Equal(0, client.PendingRequestCount);
    }

    [Fact]
    public async Task Disconnect_ClearsState_AndAllowsReconnect()
    {
        var pipeName = "wbt-rc-" + Guid.NewGuid().ToString("N")[..12];
        await using var client = new NamedPipeBridgeClient(pipeName);
        var disconnected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        client.Disconnected += () => disconnected.TrySetResult();

        using (var server1 = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous))
        {
            var accept1 = server1.WaitForConnectionAsync();
            await client.ConnectAsync(5000);
            await accept1;
            Assert.True(client.IsConnected);
        }

        await disconnected.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(client.IsConnected);

        using var server2 = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        var accept2 = server2.WaitForConnectionAsync();
        await client.ConnectAsync(5000);
        await accept2;
        Assert.True(client.IsConnected);
    }
}
