using System;
using System.Collections.Generic;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace WonderBuild.Presentation.Services.Audio.EdgeReadAloud;

/// <summary>
/// The messages of Microsoft Edge's read-aloud speech service, kept free of I/O so they can be tested.
/// Written for WonderBuild from the service's observed wire format. The service is undocumented: Microsoft can change
/// it at any time (the token, the version or the message shapes), and then the Edge narrator stops until this follows.
/// </summary>
internal static partial class EdgeReadAloudProtocol
{
    public const string TrustedClientToken = "6A5AA1D4EAFF4E9FB37E23D68491D6F4";

    /// <summary>The Edge version the service is told it talks to; it rejects versions it considers too old.</summary>
    public const string EdgeVersion = "143.0.3650.75";

    public const string Origin = "chrome-extension://jdiccldimpdaibmpdkjnbmckianbfold";
    public const string OutputFormat = "audio-24khz-48kbitrate-mono-mp3";
    public static readonly Uri CookieUri = new("https://api.msedgeservices.com/");

    private const string SynthesizeEndpoint = "wss://api.msedgeservices.com/tts/cognitiveservices/websocket/v1";

    // 100 ns ticks in five minutes: the token changes once per window.
    private const long TokenWindowTicks = 5L * 60 * 10_000_000;

    public static string UserAgent
    {
        get
        {
            string major = EdgeVersion.Split('.')[0];
            return $"Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/{major}.0.0.0 Safari/537.36 Edg/{major}.0.0.0";
        }
    }

    public static Uri BuildSynthesizeUri(string connectionId, DateTimeOffset utcNow) =>
        new($"{SynthesizeEndpoint}?Ocp-Apim-Subscription-Key={TrustedClientToken}&ConnectionId={connectionId}" +
            $"&Sec-MS-GEC={SecMsGec(utcNow)}&Sec-MS-GEC-Version=1-{EdgeVersion}");

    /// <summary>
    /// SHA-256 (upper-case hex) of the Windows file time rounded down to five minutes, followed by the client token.
    /// The service checks it against its own clock, so a skewed local clock fails the handshake with 403.
    /// </summary>
    public static string SecMsGec(DateTimeOffset utcNow)
    {
        long fileTime = utcNow.UtcDateTime.ToFileTimeUtc();
        fileTime -= fileTime % TokenWindowTicks;
        string input = fileTime.ToString(CultureInfo.InvariantCulture) + TrustedClientToken;
        return Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(input)));
    }

    /// <summary>The timestamp in the form a browser's <c>Date.toString()</c> gives, in UTC.</summary>
    public static string Timestamp(DateTimeOffset utcNow) =>
        utcNow.UtcDateTime.ToString("ddd MMM dd yyyy HH:mm:ss", CultureInfo.InvariantCulture) +
        " GMT+0000 (Coordinated Universal Time)";

    public static string SpeechConfigMessage(DateTimeOffset utcNow) =>
        $"X-Timestamp:{Timestamp(utcNow)}\r\n" +
        "Content-Type:application/json; charset=utf-8\r\n" +
        "Path:speech.config\r\n\r\n" +
        "{\"context\":{\"synthesis\":{\"audio\":{\"metadataoptions\":{\"sentenceBoundaryEnabled\":\"false\",\"wordBoundaryEnabled\":\"false\"}," +
        $"\"outputFormat\":\"{OutputFormat}\"}}}}}}}}\r\n";

    public static string SsmlMessage(string requestId, DateTimeOffset utcNow, string ssml) =>
        $"X-RequestId:{requestId}\r\n" +
        "Content-Type:application/ssml+xml\r\n" +
        $"X-Timestamp:{Timestamp(utcNow)}Z\r\n" +
        "Path:ssml\r\n\r\n" +
        ssml;

    public static string BuildSsml(EdgeSpeechRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        Require(PercentPattern(), request.Rate, nameof(request.Rate), "+0%");
        Require(HertzPattern(), request.Pitch, nameof(request.Pitch), "+0Hz");
        Require(PercentPattern(), request.Volume, nameof(request.Volume), "+0%");

        return "<speak version='1.0' xmlns='http://www.w3.org/2001/10/synthesis' xml:lang='en-US'>" +
               $"<voice name='{EscapeXml(ServiceVoiceName(request.Voice))}'>" +
               $"<prosody pitch='{request.Pitch}' rate='{request.Rate}' volume='{request.Volume}'>" +
               EscapeXml(RemoveControlCharacters(request.Text)) +
               "</prosody></voice></speak>";
    }

    /// <summary>
    /// The service names voices "Microsoft Server Speech Text to Speech Voice (en-US, AriaNeural)"; settings keep the
    /// short name "en-US-AriaNeural". A name in neither short form is passed through as given.
    /// </summary>
    public static string ServiceVoiceName(string voice)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(voice);
        Match match = ShortVoicePattern().Match(voice);
        if (!match.Success) return voice;

        string language = match.Groups[1].Value;
        string region = match.Groups[2].Value;
        string name = match.Groups[3].Value;
        int dash = name.IndexOf('-');
        if (dash >= 0)
        {
            // "zh-CN-liaoning-XiaobeiNeural": the dialect belongs to the region part.
            region += "-" + name[..dash];
            name = name[(dash + 1)..];
        }
        return $"Microsoft Server Speech Text to Speech Voice ({language}-{region}, {name})";
    }

    /// <summary>Control characters other than tab and line breaks make the service drop the request.</summary>
    public static string RemoveControlCharacters(string text)
    {
        var builder = new StringBuilder(text.Length);
        foreach (char c in text)
        {
            builder.Append(c < 32 && c is not ('\t' or '\n' or '\r') ? ' ' : c);
        }
        return builder.ToString();
    }

    public static string EscapeXml(string text) =>
        text.Replace("&", "&amp;", StringComparison.Ordinal)
            .Replace("<", "&lt;", StringComparison.Ordinal)
            .Replace(">", "&gt;", StringComparison.Ordinal)
            .Replace("'", "&apos;", StringComparison.Ordinal)
            .Replace("\"", "&quot;", StringComparison.Ordinal);

    /// <summary>A text message: header lines, a blank line, then the body.</summary>
    public static IReadOnlyDictionary<string, string> ParseTextHeaders(string message)
    {
        int end = message.IndexOf("\r\n\r\n", StringComparison.Ordinal);
        return ParseHeaderLines(end < 0 ? message : message[..end]);
    }

    /// <summary>
    /// A binary message: a two-byte big-endian header length, the header lines, then the payload (audio bytes).
    /// </summary>
    public static (IReadOnlyDictionary<string, string> Headers, int PayloadOffset) ParseBinaryFrame(ReadOnlySpan<byte> frame)
    {
        if (frame.Length < 2)
            throw new EdgeReadAloudException("The speech service sent a binary message too short to hold its header length.");

        int headerLength = (frame[0] << 8) | frame[1];
        if (headerLength > frame.Length - 2)
            throw new EdgeReadAloudException($"The speech service sent a binary message whose header ({headerLength} bytes) is longer than the message.");

        string header = Encoding.UTF8.GetString(frame.Slice(2, headerLength));
        return (ParseHeaderLines(header), 2 + headerLength);
    }

    private static IReadOnlyDictionary<string, string> ParseHeaderLines(string block)
    {
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string line in block.Split("\r\n", StringSplitOptions.RemoveEmptyEntries))
        {
            int colon = line.IndexOf(':');
            if (colon <= 0) continue;
            headers[line[..colon].Trim()] = line[(colon + 1)..].Trim();
        }
        return headers;
    }

    private static void Require(Regex pattern, string value, string name, string example)
    {
        if (value is null || !pattern.IsMatch(value))
            throw new ArgumentException($"{name} '{value}' is not in the form the speech service accepts, such as '{example}'.", name);
    }

    [GeneratedRegex(@"^[+-]\d{1,3}%$")]
    private static partial Regex PercentPattern();

    [GeneratedRegex(@"^[+-]\d{1,4}Hz$")]
    private static partial Regex HertzPattern();

    [GeneratedRegex(@"^([a-z]{2,})-([A-Z]{2,})-(.+Neural)$")]
    private static partial Regex ShortVoicePattern();
}
