using System.Net;
using System.Net.Sockets;
using WonderBuild.Hands.Host.Remote;

namespace WonderBuild.Hands.Host.Tests.Remote;

public sealed class JsonRpcPeerTests
{
    /// <summary>
    /// A side that stops reading used to hold the write lock for good: every later write, and every request (its timeout
    /// starts after the write), hung with it.
    /// </summary>
    [Fact]
    public async Task A_side_that_stops_reading_times_the_write_out_and_closes_the_connection()
    {
        using var peer = new JsonRpcPeer(new StalledStream(), writeTimeout: TimeSpan.FromMilliseconds(200));
        bool closed = false;
        peer.Closed += () => closed = true;

        var request = peer.RequestAsync(EditorProtocol.Hello, new { }, TimeSpan.FromMinutes(5), CancellationToken.None);
        var notification = peer.NotifyAsync("editor/x", new { });

        var both = Task.WhenAll(
            Assert.ThrowsAnyAsync<IOException>(() => request),
            Assert.ThrowsAnyAsync<IOException>(() => notification));
        Assert.Same(both, await Task.WhenAny(both, Task.Delay(TimeSpan.FromSeconds(30))));
        await both;
        Assert.True(closed);
        Assert.False(peer.IsOpen);
    }

    /// <summary>A peer that holds its notifications, reading <paramref name="count"/> of them and then the end of the stream.</summary>
    private static async Task<JsonRpcPeer> HoldingPeerAsync(int count)
    {
        var lines = string.Concat(Enumerable.Range(1, count).Select(i => $"{{\"jsonrpc\":\"2.0\",\"method\":\"editor/n{i}\"}}\n"));
        var peer = new JsonRpcPeer(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(lines))) { HoldsNotifications = true };
        peer.Start();
        for (int i = 0; i < 3000 && peer.IsOpen; i++) await Task.Delay(10);
        Assert.False(peer.IsOpen);
        return peer;
    }

    [Fact]
    public async Task Notifications_read_before_anything_subscribed_are_handed_on_at_release_in_order_and_closed_after_them()
    {
        using var peer = await HoldingPeerAsync(3);
        var seen = new List<string>();
        peer.Notified += (method, _) => seen.Add(method);
        peer.Closed += () => seen.Add("closed");
        Assert.Empty(seen);

        peer.Release();
        peer.Release(); // once only

        Assert.Equal(new[] { "editor/n1", "editor/n2", "editor/n3", "closed" }, seen);
    }

    [Fact]
    public async Task A_dispose_during_the_release_stops_delivery_and_closes_once_after_the_drain()
    {
        var peer = await HoldingPeerAsync(3);
        var seen = new List<string>();
        peer.Notified += (method, _) =>
        {
            seen.Add(method);
            if (method == "editor/n1") peer.Dispose(); // the editor's session ends while the first held one is handed on
        };
        peer.Closed += () => seen.Add("closed");

        peer.Release();

        Assert.Equal(new[] { "editor/n1", "closed" }, seen);
    }

    [Fact]
    public async Task A_second_release_during_the_drain_neither_delivers_nor_closes_ahead_of_it()
    {
        using var peer = await HoldingPeerAsync(3);
        var seen = new List<string>();
        peer.Notified += (method, _) =>
        {
            seen.Add(method);
            if (method == "editor/n1") peer.Release();
        };
        peer.Closed += () => seen.Add("closed");

        peer.Release();

        Assert.Equal(new[] { "editor/n1", "editor/n2", "editor/n3", "closed" }, seen);
    }

    [Fact]
    public async Task At_most_the_first_held_notifications_are_kept()
    {
        using var peer = await HoldingPeerAsync(JsonRpcPeer.MaxHeldNotifications + 6);
        var seen = new List<string>();
        peer.Notified += (method, _) => seen.Add(method);

        peer.Release();

        Assert.Equal(Enumerable.Range(1, JsonRpcPeer.MaxHeldNotifications).Select(i => $"editor/n{i}"), seen);
    }

    [Fact]
    public async Task A_peer_disposed_before_its_release_drops_what_it_held_and_still_says_it_closed()
    {
        var peer = await HoldingPeerAsync(2);
        var seen = new List<string>();
        peer.Notified += (method, _) => seen.Add(method);
        peer.Closed += () => seen.Add("closed");

        peer.Dispose();

        Assert.Equal(new[] { "closed" }, seen);
    }

    /// <summary>A line that never ends used to grow in memory without limit; past the limit the connection closes.</summary>
    [Fact]
    public async Task A_line_past_the_limit_closes_the_connection_says_why_and_shorter_lines_are_read()
    {
        var log = new List<string>();
        var notes = new List<string>();
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var input = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(
            "{\"jsonrpc\":\"2.0\",\"method\":\"editor/a\"}\r\n" +
            "{\"jsonrpc\":\"2.0\",\"method\":\"editor/b\",\"params\":{\"t\":\"" + new string('x', 60) + "\"}}\n" +
            new string('y', 500)));
        using var peer = new JsonRpcPeer(input, line => { lock (log) log.Add(line); }, maxLineLength: 200);
        peer.Notified += (method, _) => { lock (notes) notes.Add(method); };
        peer.Closed += () => closed.TrySetResult();
        peer.Start();

        Assert.Same(closed.Task, await Task.WhenAny(closed.Task, Task.Delay(TimeSpan.FromSeconds(30))));
        lock (notes) Assert.Equal(new[] { "editor/a", "editor/b" }, notes);
        lock (log) Assert.Contains(log, line => line.Contains("longer than 200 characters"));
        Assert.False(peer.IsOpen);
    }

    /// <summary>A line split over many reads, and a last line without a newline, arrive whole.</summary>
    [Fact]
    public async Task Lines_split_over_reads_arrive_whole()
    {
        string text = new string('z', 40_000);
        var input = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(
            "{\"jsonrpc\":\"2.0\",\"method\":\"editor/long\",\"params\":{\"t\":\"" + text + "\"}}\n" +
            "{\"jsonrpc\":\"2.0\",\"method\":\"editor/last\"}"));
        var seen = new List<(string, int)>();
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var peer = new JsonRpcPeer(input);
        peer.Notified += (method, p) =>
        {
            lock (seen) seen.Add((method, p.ValueKind == System.Text.Json.JsonValueKind.Object ? p.GetProperty("t").GetString()!.Length : 0));
        };
        peer.Closed += () => closed.TrySetResult();
        peer.Start();

        Assert.Same(closed.Task, await Task.WhenAny(closed.Task, Task.Delay(TimeSpan.FromSeconds(30))));
        lock (seen) Assert.Equal(new[] { ("editor/long", 40_000), ("editor/last", 0) }, seen);
    }

    /// <summary>A stream whose reads never end and whose writes wait until they are cancelled.</summary>
    private sealed class StalledStream : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return 0;
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return 0;
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            Task.Delay(Timeout.Infinite, cancellationToken);
    }
}

/// <summary>
/// .NET reports unobserved task exceptions for the whole process, so this test runs after the others, alone: beside them
/// it counted theirs and failed now and then in CI.
/// </summary>
[Collection(Name)]
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class JsonRpcPeerUnobservedTests
{
    public const string Name = "UnobservedTaskExceptions";

    /// <summary>
    /// Seen live: a connection that closed during the handshake left the hello request failed by Close() after nobody
    /// awaited it any more, and the app logged an unobserved task exception.
    /// </summary>
    [Fact]
    public async Task A_request_on_a_connection_that_drops_leaves_no_unobserved_exception()
    {
        // What earlier tests left behind is reported before the handler listens.
        CollectGarbage();
        var unobserved = new System.Collections.Concurrent.ConcurrentQueue<Exception>();
        EventHandler<UnobservedTaskExceptionEventArgs> handler = (_, e) =>
        {
            if (e.Exception.InnerExceptions.Any(x => x is IOException)) unobserved.Enqueue(e.Exception);
        };
        TaskScheduler.UnobservedTaskException += handler;
        try
        {
            for (int i = 0; i < 5; i++) await FailOneRequestAsync();
            CollectGarbage();
            Assert.True(unobserved.IsEmpty, string.Join(Environment.NewLine, unobserved));
        }
        finally
        {
            TaskScheduler.UnobservedTaskException -= handler;
        }
    }

    private static void CollectGarbage()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
    }

    private static async Task FailOneRequestAsync()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var accept = listener.AcceptTcpClientAsync();
        using var app = new TcpClient();
        await app.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port);
        // The plugin side goes away at once, as a probe does.
        (await accept).Dispose();
        listener.Stop();

        using var peer = new JsonRpcPeer(app.GetStream());
        peer.Start();
        await Assert.ThrowsAnyAsync<Exception>(() => peer.RequestAsync(EditorProtocol.Hello, new { }, TimeSpan.FromSeconds(5), CancellationToken.None));
    }
}
