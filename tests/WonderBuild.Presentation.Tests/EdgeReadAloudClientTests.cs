using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using WonderBuild.Presentation.Services.Audio.EdgeReadAloud;

namespace WonderBuild.Presentation.Tests;

public sealed class EdgeReadAloudProtocolTests
{
    [Fact]
    public void SecMsGec_HashesTheFileTimeRoundedDownToFiveMinutesWithTheClientToken()
    {
        // 2026-01-01 00:04:59Z rounds down to 00:00:00Z = file time 134116992000000000; vector computed with Python.
        var at = new DateTimeOffset(2026, 1, 1, 0, 4, 59, TimeSpan.Zero);

        Assert.Equal("42D1947403FD94975436C65DBFCA8003073F9CB5C3F1CE25AF8961A11D7C3DFE", EdgeReadAloudProtocol.SecMsGec(at));
        Assert.Equal(EdgeReadAloudProtocol.SecMsGec(at), EdgeReadAloudProtocol.SecMsGec(at.AddMinutes(-4)));
        Assert.NotEqual(EdgeReadAloudProtocol.SecMsGec(at), EdgeReadAloudProtocol.SecMsGec(at.AddSeconds(1)));
    }

    [Fact]
    public void BuildSynthesizeUri_CarriesTokenConnectionAndVersion()
    {
        var at = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

        string query = EdgeReadAloudProtocol.BuildSynthesizeUri("abc", at).Query;

        Assert.StartsWith("wss://api.msedgeservices.com/", EdgeReadAloudProtocol.BuildSynthesizeUri("abc", at).AbsoluteUri);
        Assert.Contains("Ocp-Apim-Subscription-Key=" + EdgeReadAloudProtocol.TrustedClientToken, query);
        Assert.Contains("ConnectionId=abc", query);
        Assert.Contains("Sec-MS-GEC=" + EdgeReadAloudProtocol.SecMsGec(at), query);
        Assert.Contains("Sec-MS-GEC-Version=1-" + EdgeReadAloudProtocol.EdgeVersion, query);
    }

    [Fact]
    public void SpeechConfigMessage_AsksForMp3WithoutBoundaries()
    {
        var at = new DateTimeOffset(2026, 3, 5, 7, 8, 9, TimeSpan.Zero);

        string message = EdgeReadAloudProtocol.SpeechConfigMessage(at);

        Assert.StartsWith("X-Timestamp:Thu Mar 05 2026 07:08:09 GMT+0000 (Coordinated Universal Time)\r\n", message);
        Assert.Contains("Path:speech.config\r\n\r\n", message);
        string body = message[(message.IndexOf("\r\n\r\n", StringComparison.Ordinal) + 4)..];
        using var json = System.Text.Json.JsonDocument.Parse(body);
        var audio = json.RootElement.GetProperty("context").GetProperty("synthesis").GetProperty("audio");
        Assert.Equal(EdgeReadAloudProtocol.OutputFormat, audio.GetProperty("outputFormat").GetString());
        Assert.Equal("false", audio.GetProperty("metadataoptions").GetProperty("wordBoundaryEnabled").GetString());
    }

    [Fact]
    public void BuildSsml_EscapesTextAndUsesTheServiceVoiceName()
    {
        var request = new EdgeSpeechRequest("a < b & \"c\"\u0001", "en-US-AriaNeural", "+10%", "-5Hz", "+0%");

        string ssml = EdgeReadAloudProtocol.BuildSsml(request);

        Assert.Contains("<voice name='Microsoft Server Speech Text to Speech Voice (en-US, AriaNeural)'>", ssml);
        Assert.Contains("<prosody pitch='-5Hz' rate='+10%' volume='+0%'>a &lt; b &amp; &quot;c&quot; </prosody>", ssml);
        System.Xml.Linq.XDocument.Parse(ssml.Replace('\'', '"'));
    }

    [Theory]
    [InlineData("en-US-EmmaMultilingualNeural", "Microsoft Server Speech Text to Speech Voice (en-US, EmmaMultilingualNeural)")]
    [InlineData("zh-CN-liaoning-XiaobeiNeural", "Microsoft Server Speech Text to Speech Voice (zh-CN-liaoning, XiaobeiNeural)")]
    [InlineData("Microsoft Server Speech Text to Speech Voice (en-GB, RyanNeural)", "Microsoft Server Speech Text to Speech Voice (en-GB, RyanNeural)")]
    public void ServiceVoiceName_ExpandsShortNames(string voice, string expected) =>
        Assert.Equal(expected, EdgeReadAloudProtocol.ServiceVoiceName(voice));

    [Theory]
    [InlineData("fast", "+0Hz", "+0%")]
    [InlineData("+0%", "+0%", "+0%")]
    [InlineData("+0%", "+0Hz", "+0%' onload='x")]
    public void BuildSsml_RejectsProsodyOutsideTheServiceForm(string rate, string pitch, string volume) =>
        Assert.Throws<ArgumentException>(() => EdgeReadAloudProtocol.BuildSsml(new EdgeSpeechRequest("hi", "en-US-AriaNeural", rate, pitch, volume)));

    [Fact]
    public void ParseBinaryFrame_SplitsHeaderAndPayload()
    {
        byte[] frame = EdgeReadAloudTestServer.AudioFrame([1, 2, 3]);

        var (headers, offset) = EdgeReadAloudProtocol.ParseBinaryFrame(frame);

        Assert.Equal("audio", headers["Path"]);
        Assert.Equal(new byte[] { 1, 2, 3 }, frame[offset..]);
    }

    [Fact]
    public void ParseBinaryFrame_RejectsAHeaderLongerThanTheFrame() =>
        Assert.Throws<EdgeReadAloudException>(() => EdgeReadAloudProtocol.ParseBinaryFrame(new byte[] { 0, 9, 1 }));
}

public sealed class EdgeReadAloudClientTests
{
    private static EdgeReadAloudClient ClientFor(EdgeReadAloudTestServer server, TimeSpan? idle = null) =>
        new(idle ?? TimeSpan.FromSeconds(10), utcNow: null, endpoint: (id, _) => server.WebSocketUri);

    [Fact]
    public async Task SynthesizeAsync_SendsConfigAndSsmlThenWritesAudioUntilTurnEnd()
    {
        await using var server = EdgeReadAloudTestServer.Start(async (socket, received) =>
        {
            received.Add(await EdgeReadAloudTestServer.ReceiveTextAsync(socket));
            received.Add(await EdgeReadAloudTestServer.ReceiveTextAsync(socket));
            await EdgeReadAloudTestServer.SendTextAsync(socket, "X-RequestId:1\r\nPath:turn.start\r\n\r\n{}");
            // One audio frame split over two WebSocket fragments, then the empty closing audio frame.
            byte[] frame = EdgeReadAloudTestServer.AudioFrame([10, 20, 30, 40]);
            await socket.SendAsync(frame.AsMemory(0, 5), WebSocketMessageType.Binary, endOfMessage: false, default);
            await socket.SendAsync(frame.AsMemory(5), WebSocketMessageType.Binary, endOfMessage: true, default);
            await socket.SendAsync(EdgeReadAloudTestServer.AudioFrame([]), WebSocketMessageType.Binary, true, default);
            await socket.SendAsync(EdgeReadAloudTestServer.AudioFrame([50]), WebSocketMessageType.Binary, true, default);
            await EdgeReadAloudTestServer.SendTextAsync(socket, "X-RequestId:1\r\nPath:turn.end\r\n\r\n{}");
        });
        using var output = new MemoryStream();

        await ClientFor(server).SynthesizeAsync(new EdgeSpeechRequest("Hello & bye", "en-US-AriaNeural"), output);

        Assert.Equal(new byte[] { 10, 20, 30, 40, 50 }, output.ToArray());
        Assert.Contains("Path:speech.config", server.Received[0]);
        Assert.Contains("Path:ssml", server.Received[1]);
        Assert.Contains("Hello &amp; bye", server.Received[1]);
    }

    [Fact]
    public async Task SynthesizeAsync_ReportsTheStatusOfARefusedHandshake()
    {
        await using var server = EdgeReadAloudTestServer.Start(handler: null, refuseWithStatus: 429);

        var ex = await Assert.ThrowsAsync<EdgeReadAloudException>(() =>
            ClientFor(server).SynthesizeAsync(new EdgeSpeechRequest("hi", "en-US-AriaNeural"), new MemoryStream()));

        Assert.Equal(429, ex.StatusCode);
    }

    [Fact]
    public async Task SynthesizeAsync_FailsWhenTheServiceClosesBeforeTurnEnd()
    {
        await using var server = EdgeReadAloudTestServer.Start(async (socket, _) =>
        {
            await EdgeReadAloudTestServer.ReceiveTextAsync(socket);
            await EdgeReadAloudTestServer.ReceiveTextAsync(socket);
            await socket.SendAsync(EdgeReadAloudTestServer.AudioFrame([1]), WebSocketMessageType.Binary, true, default);
            await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "bye", default);
        });

        await Assert.ThrowsAsync<EdgeReadAloudException>(() =>
            ClientFor(server).SynthesizeAsync(new EdgeSpeechRequest("hi", "en-US-AriaNeural"), new MemoryStream()));
    }

    [Fact]
    public async Task SynthesizeAsync_FailsWhenTheConnectionDropsWithoutAClose()
    {
        await using var server = EdgeReadAloudTestServer.Start(async (socket, _) =>
        {
            await EdgeReadAloudTestServer.ReceiveTextAsync(socket);
            await EdgeReadAloudTestServer.ReceiveTextAsync(socket);
            await socket.SendAsync(EdgeReadAloudTestServer.AudioFrame([1]), WebSocketMessageType.Binary, true, default);
            socket.Abort();
        });

        var ex = await Assert.ThrowsAsync<EdgeReadAloudException>(() =>
            ClientFor(server).SynthesizeAsync(new EdgeSpeechRequest("hi", "en-US-AriaNeural"), new MemoryStream()));
        Assert.IsAssignableFrom<WebSocketException>(ex.InnerException);
    }

    [Fact]
    public async Task SynthesizeAsync_FailsWhenTheTurnEndsWithoutAudio()
    {
        await using var server = EdgeReadAloudTestServer.Start(async (socket, _) =>
        {
            await EdgeReadAloudTestServer.ReceiveTextAsync(socket);
            await EdgeReadAloudTestServer.ReceiveTextAsync(socket);
            await EdgeReadAloudTestServer.SendTextAsync(socket, "Path:turn.end\r\n\r\n{}");
        });

        var ex = await Assert.ThrowsAsync<EdgeReadAloudException>(() =>
            ClientFor(server).SynthesizeAsync(new EdgeSpeechRequest("hi", "en-US-AriaNeural"), new MemoryStream()));
        Assert.Contains("without sending audio", ex.Message);
    }

    [Fact]
    public async Task SynthesizeAsync_TimesOutWhenTheServiceGoesQuiet()
    {
        await using var server = EdgeReadAloudTestServer.Start(async (socket, _) =>
        {
            await EdgeReadAloudTestServer.ReceiveTextAsync(socket);
            await EdgeReadAloudTestServer.ReceiveTextAsync(socket);
            await EdgeReadAloudTestServer.ReceiveTextAsync(socket); // quiet until the client gives up
        });

        await Assert.ThrowsAsync<TimeoutException>(() =>
            ClientFor(server, TimeSpan.FromMilliseconds(80)).SynthesizeAsync(new EdgeSpeechRequest("hi", "en-US-AriaNeural"), new MemoryStream()));
    }

    [Fact]
    public async Task SynthesizeAsync_CancelledByTheCallerThrowsOperationCanceled()
    {
        using var cts = new CancellationTokenSource();
        await using var server = EdgeReadAloudTestServer.Start(async (socket, _) =>
        {
            await EdgeReadAloudTestServer.ReceiveTextAsync(socket);
            await EdgeReadAloudTestServer.ReceiveTextAsync(socket);
            cts.Cancel();
            await EdgeReadAloudTestServer.ReceiveTextAsync(socket);
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            ClientFor(server).SynthesizeAsync(new EdgeSpeechRequest("hi", "en-US-AriaNeural"), new MemoryStream(), cts.Token));
    }
}

/// <summary>A one-connection WebSocket server on localhost standing in for the speech service.</summary>
internal sealed class EdgeReadAloudTestServer : IAsyncDisposable
{
    private readonly HttpListener _listener;
    private readonly Task _serving;

    private EdgeReadAloudTestServer(HttpListener listener, int port, Func<WebSocket, List<string>, Task>? handler, int? refuseWithStatus)
    {
        _listener = listener;
        WebSocketUri = new Uri($"ws://localhost:{port}/");
        _serving = ServeAsync(handler, refuseWithStatus);
    }

    public Uri WebSocketUri { get; }
    public List<string> Received { get; } = [];

    public static EdgeReadAloudTestServer Start(Func<WebSocket, List<string>, Task>? handler, int? refuseWithStatus = null)
    {
        for (int tries = 1; ; tries++)
        {
            int port = FreePort();
            var listener = new HttpListener();
            listener.Prefixes.Add($"http://localhost:{port}/");
            try
            {
                listener.Start();
            }
            catch (HttpListenerException) when (tries < 20)
            {
                continue; // another program took the port in between
            }
            return new EdgeReadAloudTestServer(listener, port, handler, refuseWithStatus);
        }
    }

    public static byte[] AudioFrame(byte[] payload)
    {
        byte[] header = Encoding.UTF8.GetBytes("X-RequestId:1\r\nContent-Type:audio/mpeg\r\nPath:audio\r\n");
        var frame = new byte[2 + header.Length + payload.Length];
        frame[0] = (byte)(header.Length >> 8);
        frame[1] = (byte)header.Length;
        header.CopyTo(frame, 2);
        payload.CopyTo(frame, 2 + header.Length);
        return frame;
    }

    public static async Task<string> ReceiveTextAsync(WebSocket socket)
    {
        var buffer = new byte[64 * 1024];
        using var message = new MemoryStream();
        WebSocketReceiveResult result;
        do
        {
            result = await socket.ReceiveAsync(buffer, default);
            message.Write(buffer, 0, result.Count);
        }
        while (!result.EndOfMessage);
        return Encoding.UTF8.GetString(message.ToArray());
    }

    public static Task SendTextAsync(WebSocket socket, string text) =>
        socket.SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, true, default);

    private async Task ServeAsync(Func<WebSocket, List<string>, Task>? handler, int? refuseWithStatus)
    {
        HttpListenerContext context;
        try
        {
            context = await _listener.GetContextAsync();
        }
        catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException)
        {
            return;
        }

        if (refuseWithStatus is int status || handler is null)
        {
            context.Response.StatusCode = refuseWithStatus ?? 400;
            context.Response.Close();
            return;
        }

        var webSocketContext = await context.AcceptWebSocketAsync(subProtocol: null);
        using WebSocket socket = webSocketContext.WebSocket;
        try
        {
            await handler(socket, Received);

            // WebSocket.Abort drops the connection on Windows (http.sys), but the managed HttpListener on Linux and macOS
            // keeps it open, so the client only gave up at its idle timeout: drop it here, as a lost network would.
            if (socket.State == WebSocketState.Aborted)
            {
                context.Response.Abort();
                return;
            }

            // Disposing at once would reset the connection and drop what the client has not read yet.
            if (socket.State == WebSocketState.Open)
            {
                using var wait = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                var buffer = new byte[1024];
                while ((await socket.ReceiveAsync(buffer, wait.Token)).MessageType != WebSocketMessageType.Close) { }
            }
        }
        catch (Exception ex) when (ex is WebSocketException or OperationCanceledException)
        {
            // The client went away (timeout and cancellation tests).
        }
    }

    private static int FreePort()
    {
        using var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        return ((IPEndPoint)probe.LocalEndpoint).Port;
    }

    public async ValueTask DisposeAsync()
    {
        // Close alone: it stops the listener and ends the pending GetContextAsync. On Linux and macOS the managed
        // HttpListener unregisters its port in both Stop and Close, and the second time it binds the port again to
        // look it up, which fails with "Address already in use" while the last connection still holds it (macOS).
        _listener.Close();
        try
        {
            await _serving.WaitAsync(TimeSpan.FromSeconds(30));
        }
        catch (Exception)
        {
            // The server task only matters while a test runs.
        }
    }
}
