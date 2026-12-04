using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace WonderBuild.Presentation.Services.Audio.EdgeReadAloud;

/// <summary>What to say and how: an Edge voice short name ("en-US-AriaNeural") and prosody offsets.</summary>
public sealed record EdgeSpeechRequest(string Text, string Voice, string Rate = "+0%", string Pitch = "+0Hz", string Volume = "+0%");

/// <summary>The speech service refused or broke off a request.</summary>
public sealed class EdgeReadAloudException : Exception
{
    public EdgeReadAloudException(string message, Exception? inner = null) : base(message, inner) { }

    public EdgeReadAloudException(string message, int? statusCode, DateTimeOffset? serverDate, Exception? inner, TimeSpan? retryAfter = null)
        : base(message, inner)
    {
        StatusCode = statusCode;
        ServerDate = serverDate;
        RetryAfter = retryAfter;
    }

    /// <summary>The HTTP status of a refused WebSocket handshake (403 for a token or clock problem, 429 when rate-limited).</summary>
    public int? StatusCode { get; }

    /// <summary>The server's clock from the refused handshake's Date header, when it sent one.</summary>
    public DateTimeOffset? ServerDate { get; }

    /// <summary>How long the service asked to wait (its Retry-After header), when it said.</summary>
    public TimeSpan? RetryAfter { get; }
}

/// <summary>
/// Synthesizes speech with Microsoft Edge's read-aloud service (one WebSocket per request) and writes the MP3 audio to
/// a stream. See <see cref="EdgeReadAloudProtocol"/> for the messages and the service's caveats.
/// </summary>
public sealed class EdgeReadAloudClient
{
    private static readonly TimeSpan DefaultIdleTimeout = TimeSpan.FromSeconds(30);

    // INVARIANT: shared by every client; a 403 with a server Date sets it so the next token matches the service's clock.
    private static long s_clockSkewTicks;

    private readonly TimeSpan _idleTimeout;
    private readonly Func<DateTimeOffset> _utcNow;
    private readonly Func<string, DateTimeOffset, Uri> _endpoint;

    public EdgeReadAloudClient(TimeSpan? idleTimeout = null)
        : this(idleTimeout, utcNow: null, endpoint: null)
    {
    }

    /// <summary>Tests point the client at a local server and a fixed clock.</summary>
    internal EdgeReadAloudClient(TimeSpan? idleTimeout, Func<DateTimeOffset>? utcNow, Func<string, DateTimeOffset, Uri>? endpoint)
    {
        _idleTimeout = idleTimeout ?? DefaultIdleTimeout;
        _utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);
        _endpoint = endpoint ?? EdgeReadAloudProtocol.BuildSynthesizeUri;
    }

    /// <summary>
    /// Writes the MP3 audio for <paramref name="request"/> to <paramref name="output"/>. A 403 on the handshake that
    /// comes with the server's clock is retried once with the clock corrected; nothing is written before the handshake.
    /// </summary>
    /// <exception cref="EdgeReadAloudException">The service refused the request, broke off, or sent no audio.</exception>
    /// <exception cref="TimeoutException">The service sent nothing for the idle timeout.</exception>
    public async Task SynthesizeAsync(EdgeSpeechRequest request, Stream output, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(output);
        string ssml = EdgeReadAloudProtocol.BuildSsml(request);

        try
        {
            await SynthesizeOnceAsync(ssml, output, ct).ConfigureAwait(false);
        }
        catch (EdgeReadAloudException ex) when (ex.StatusCode == 403 && ex.ServerDate is DateTimeOffset serverDate)
        {
            Interlocked.Exchange(ref s_clockSkewTicks, (serverDate - _utcNow()).Ticks);
            await SynthesizeOnceAsync(ssml, output, ct).ConfigureAwait(false);
        }
    }

    private DateTimeOffset ServiceNow() => _utcNow().AddTicks(Interlocked.Read(ref s_clockSkewTicks));

    private async Task SynthesizeOnceAsync(string ssml, Stream output, CancellationToken ct)
    {
        using var idle = CancellationTokenSource.CreateLinkedTokenSource(ct);
        using var socket = new ClientWebSocket();
        ConfigureHandshake(socket.Options);

        try
        {
            DateTimeOffset now = ServiceNow();
            idle.CancelAfter(_idleTimeout);
            await ConnectAsync(socket, _endpoint(NewId(), now), idle.Token).ConfigureAwait(false);

            await SendTextAsync(socket, EdgeReadAloudProtocol.SpeechConfigMessage(now), idle.Token).ConfigureAwait(false);
            await SendTextAsync(socket, EdgeReadAloudProtocol.SsmlMessage(NewId(), now, ssml), idle.Token).ConfigureAwait(false);

            long audioBytes = await ReceiveAudioAsync(socket, output, idle).ConfigureAwait(false);
            if (audioBytes == 0)
                throw new EdgeReadAloudException("The speech service finished without sending audio.");

            await CloseQuietlyAsync(socket).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException($"The speech service sent nothing for {_idleTimeout.TotalSeconds:0} seconds.");
        }
        catch (WebSocketException ex)
        {
            // After the handshake (ConnectAsync wraps its own): the connection dropped while sending or receiving,
            // with or without a close frame first. Callers handle one exception for every way the service breaks off.
            throw new EdgeReadAloudException($"The speech service broke off the connection ({ex.Message}).", ex);
        }
    }

    private static void ConfigureHandshake(ClientWebSocketOptions options)
    {
        options.CollectHttpResponseDetails = true;
        options.SetRequestHeader("Pragma", "no-cache");
        options.SetRequestHeader("Cache-Control", "no-cache");
        options.SetRequestHeader("Origin", EdgeReadAloudProtocol.Origin);
        options.SetRequestHeader("User-Agent", EdgeReadAloudProtocol.UserAgent);
        options.SetRequestHeader("Accept-Language", "en-US,en;q=0.9");
        options.Cookies = new CookieContainer();
        options.Cookies.Add(EdgeReadAloudProtocol.CookieUri, new Cookie("muid", Convert.ToHexString(RandomNumberGenerator.GetBytes(16))));
    }

    private static async Task ConnectAsync(ClientWebSocket socket, Uri uri, CancellationToken ct)
    {
        try
        {
            await socket.ConnectAsync(uri, ct).ConfigureAwait(false);
        }
        catch (WebSocketException ex)
        {
            int? status = socket.HttpStatusCode == 0 ? null : (int)socket.HttpStatusCode;
            DateTimeOffset? serverDate = ParseDate(Header(socket, "Date"));
            TimeSpan? retryAfter = ParseRetryAfter(Header(socket, "Retry-After"), serverDate ?? DateTimeOffset.UtcNow);

            string reason = status is int code ? $"HTTP {code}" : ex.Message;
            throw new EdgeReadAloudException($"The speech service refused the connection ({reason}).", status, serverDate, ex, retryAfter);
        }
    }

    private static string? Header(ClientWebSocket socket, string name) =>
        socket.HttpResponseHeaders?.TryGetValue(name, out var values) == true ? values.FirstOrDefault() : null;

    private static DateTimeOffset? ParseDate(string? value) =>
        DateTimeOffset.TryParse(value, System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.AssumeUniversal, out var parsed) ? parsed : null;

    /// <summary>Retry-After is either whole seconds or an HTTP date.</summary>
    internal static TimeSpan? ParseRetryAfter(string? value, DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        if (int.TryParse(value.Trim(), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int seconds))
            return TimeSpan.FromSeconds(seconds);
        return ParseDate(value) is DateTimeOffset at ? (at > now ? at - now : TimeSpan.Zero) : null;
    }

    /// <summary>Reads until the service ends the turn; returns how many audio bytes were written.</summary>
    private async Task<long> ReceiveAudioAsync(ClientWebSocket socket, Stream output, CancellationTokenSource idle)
    {
        var buffer = new byte[16 * 1024];
        using var message = new MemoryStream();
        long audioBytes = 0;

        while (true)
        {
            message.SetLength(0);
            WebSocketReceiveResult result;
            do
            {
                idle.CancelAfter(_idleTimeout);
                result = await socket.ReceiveAsync(buffer, idle.Token).ConfigureAwait(false);
                if (result.MessageType == WebSocketMessageType.Close)
                {
                    throw new EdgeReadAloudException(
                        $"The speech service closed the connection before the end of the speech ({result.CloseStatus} {result.CloseStatusDescription}).".TrimEnd());
                }
                message.Write(buffer, 0, result.Count);
            }
            while (!result.EndOfMessage);

            if (result.MessageType == WebSocketMessageType.Text)
            {
                string text = Encoding.UTF8.GetString(message.GetBuffer(), 0, (int)message.Length);
                var headers = EdgeReadAloudProtocol.ParseTextHeaders(text);
                if (headers.TryGetValue("Path", out var path) && path == "turn.end")
                    return audioBytes;
                continue;
            }

            var frame = new ReadOnlyMemory<byte>(message.GetBuffer(), 0, (int)message.Length);
            var (frameHeaders, payloadOffset) = EdgeReadAloudProtocol.ParseBinaryFrame(frame.Span);
            if (!frameHeaders.TryGetValue("Path", out var framePath) || framePath != "audio") continue;

            // The last audio frame of a turn carries no payload.
            var payload = frame[payloadOffset..];
            if (payload.Length == 0) continue;

            await output.WriteAsync(payload, idle.Token).ConfigureAwait(false);
            audioBytes += payload.Length;
        }
    }

    private static Task SendTextAsync(ClientWebSocket socket, string message, CancellationToken ct) =>
        socket.SendAsync(Encoding.UTF8.GetBytes(message), WebSocketMessageType.Text, endOfMessage: true, ct);

    private static async Task CloseQuietlyAsync(ClientWebSocket socket)
    {
        try
        {
            using var closeTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, string.Empty, closeTimeout.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or ObjectDisposedException)
        {
            // The audio is complete; a failed goodbye changes nothing.
        }
    }

    private static string NewId() => Guid.NewGuid().ToString("N");
}
