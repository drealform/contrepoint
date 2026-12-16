using System.Net;
using System.Net.Sockets;
using WonderBuild.Hands.Host.Remote;

namespace WonderBuild.Hands.Host.Tests.Remote;

public sealed class JsonRpcPeerTests
{
    /// <summary>
    /// Seen live: a connection that closed during the handshake left the hello request failed by Close() after nobody
    /// awaited it any more, and the app logged an unobserved task exception.
    /// </summary>
    [Fact]
    public async Task A_request_on_a_connection_that_drops_leaves_no_unobserved_exception()
    {
        int unobserved = 0;
        EventHandler<UnobservedTaskExceptionEventArgs> handler = (_, e) =>
        {
            if (e.Exception.InnerExceptions.Any(x => x is IOException)) Interlocked.Increment(ref unobserved);
        };
        TaskScheduler.UnobservedTaskException += handler;
        try
        {
            for (int i = 0; i < 5; i++) await FailOneRequestAsync();
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            Assert.Equal(0, Volatile.Read(ref unobserved));
        }
        finally
        {
            TaskScheduler.UnobservedTaskException -= handler;
        }
    }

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
        Assert.Same(both, await Task.WhenAny(both, Task.Delay(TimeSpan.FromSeconds(10))));
        await both;
        Assert.True(closed);
        Assert.False(peer.IsOpen);
    }

    /// <summary>A line that never ends used to grow in memory without limit; past the limit the connection closes.</summary>
    [Fact]
    public async Task A_line_past_the_limit_closes_the_connection_and_shorter_lines_are_read()
    {
        var notes = new List<string>();
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var input = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(
            "{\"jsonrpc\":\"2.0\",\"method\":\"editor/a\"}\r\n" +
            "{\"jsonrpc\":\"2.0\",\"method\":\"editor/b\",\"params\":{\"t\":\"" + new string('x', 60) + "\"}}\n" +
            new string('y', 500)));
        using var peer = new JsonRpcPeer(input, maxLineLength: 200);
        peer.Notified += (method, _) => { lock (notes) notes.Add(method); };
        peer.Closed += () => closed.TrySetResult();
        peer.Start();

        Assert.Same(closed.Task, await Task.WhenAny(closed.Task, Task.Delay(TimeSpan.FromSeconds(5))));
        lock (notes) Assert.Equal(new[] { "editor/a", "editor/b" }, notes);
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

        Assert.Same(closed.Task, await Task.WhenAny(closed.Task, Task.Delay(TimeSpan.FromSeconds(5))));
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
