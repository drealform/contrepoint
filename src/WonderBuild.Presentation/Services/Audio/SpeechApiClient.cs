using System;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace WonderBuild.Presentation.Services.Audio;

/// <summary>Which speech service to ask, and with what. <paramref name="BaseUrl"/> ends before <c>/audio/speech</c>.</summary>
public sealed record SpeechApiOptions(string BaseUrl, string Model, string Voice, string ApiKey);

/// <summary>
/// Synthesizes speech with OpenAI's <c>POST {base URL}/audio/speech</c>, which OpenRouter and local servers such as
/// Kokoro answer too. Asks for MP3, the one format every app's player reads.
/// </summary>
public sealed class SpeechApiClient : IDisposable
{
    private const string Endpoint = "/audio/speech";
    private const int MaxErrorText = 300;
    private const int MaxErrorBytes = 64 * 1024;
    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(90);

    private readonly HttpClient _http;
    private readonly TimeSpan _timeout;

    public SpeechApiClient() : this(handler: null, timeout: null) { }

    /// <summary>Tests replace the network and the time limit of one request.</summary>
    internal SpeechApiClient(HttpMessageHandler? handler, TimeSpan? timeout)
    {
        // No redirects: the key and the text go to the address the user typed, and nowhere else.
        _http = new HttpClient(handler ?? new SocketsHttpHandler { AllowAutoRedirect = false }) { Timeout = Timeout.InfiniteTimeSpan };
        _timeout = timeout ?? DefaultTimeout;
    }

    /// <summary>The address the base URL stands for, or null when it is not an http or https address.</summary>
    public static Uri? EndpointOf(string? baseUrl)
    {
        string address = (baseUrl ?? string.Empty).Trim().TrimEnd('/');
        if (!address.EndsWith(Endpoint, StringComparison.OrdinalIgnoreCase)) address += Endpoint;
        return Uri.TryCreate(address, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp) ? uri : null;
    }

    /// <exception cref="SpeechServiceException">The service could not be reached, refused, or sent no audio.</exception>
    public async Task SynthesizeAsync(SpeechApiOptions options, string text, Stream output, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(output);
        var endpoint = EndpointOf(options.BaseUrl)
            ?? throw new SpeechServiceException("The speech API's base URL is not a web address.", isPermanent: true);
        string key = options.ApiKey.Trim();

        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint);
        request.Content = JsonContent.Create(new SpeechRequest(
            options.Model.Trim(), text, string.IsNullOrWhiteSpace(options.Voice) ? null : options.Voice.Trim(), "mp3"));
        // Checked here: HttpClient would send a line break inside the key as it is.
        if (key.AsSpan().ContainsAnyExceptInRange('!', '~'))
            throw new SpeechServiceException("The narrator's API key has characters a key cannot have.", isPermanent: true);
        if (key.Length > 0) request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + key);

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(_timeout);
        try
        {
            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token).ConfigureAwait(false);
            string? mediaType = response.Content.Headers.ContentType?.MediaType;
            if (!response.IsSuccessStatusCode) throw await RefusalAsync(response, key, limit.Token).ConfigureAwait(false);
            if (mediaType != null && (mediaType.StartsWith("text/", StringComparison.OrdinalIgnoreCase) || mediaType.Contains("json", StringComparison.OrdinalIgnoreCase)))
                throw new SpeechServiceException($"{endpoint.Host} answered with {mediaType} instead of audio. Check the base URL.", isPermanent: true);

            await using var audio = await response.Content.ReadAsStreamAsync(limit.Token).ConfigureAwait(false);
            var buffer = new byte[64 * 1024];
            long total = 0;
            int read;
            while ((read = await audio.ReadAsync(buffer, limit.Token).ConfigureAwait(false)) > 0)
            {
                await output.WriteAsync(buffer.AsMemory(0, read), limit.Token).ConfigureAwait(false);
                total += read;
            }
            if (total == 0) throw new SpeechServiceException($"{endpoint.Host} finished without sending audio.");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            // Not tried again: the listener has already waited the whole limit in silence.
            throw new SpeechServiceException($"{endpoint.Host} sent no complete answer within {_timeout.TotalSeconds:0} seconds.", isPermanent: true);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException)
        {
            throw new SpeechServiceException($"The request to {endpoint.Host} failed: {ex.Message}", inner: ex);
        }
    }

    private static async Task<SpeechServiceException> RefusalAsync(HttpResponseMessage response, string key, CancellationToken ct)
    {
        int status = (int)response.StatusCode;
        string said = await ErrorTextAsync(response, ct).ConfigureAwait(false);
        // INVARIANT: the message reaches the log and a dialog, so a service that repeats the key does not put it there.
        // Before the text is cut: half a key would not be found.
        if (key.Length > 0) said = said.Replace(key, "[key]", StringComparison.Ordinal);
        if (said.Length > MaxErrorText) said = said[..MaxErrorText] + "…";

        string message = $"{response.RequestMessage?.RequestUri?.Host ?? "The speech service"} refused the request (HTTP {status})";
        message += said.Length > 0 ? $": {said}" : ".";
        if (status is 401 or 403 && key.Length == 0) message += " No API key is set for the narrator.";

        bool retry = status is 408 or 429 || status >= 500;
        return new SpeechServiceException(message, status, RetryAfter(response.Headers.RetryAfter), isPermanent: !retry);
    }

    private static TimeSpan? RetryAfter(RetryConditionHeaderValue? header)
    {
        if (header?.Delta is { } delta) return delta;
        if (header?.Date is not { } at) return null;
        var wait = at - DateTimeOffset.UtcNow;
        return wait > TimeSpan.Zero ? wait : TimeSpan.Zero;
    }

    /// <summary>The service's own words: <c>error.message</c>, <c>error</c>, <c>message</c> or <c>detail</c> of a JSON answer, else its plain text.</summary>
    private static async Task<string> ErrorTextAsync(HttpResponseMessage response, CancellationToken ct)
    {
        var bytes = new byte[MaxErrorBytes];
        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        int length = await stream.ReadAtLeastAsync(bytes, bytes.Length, throwOnEndOfStream: false, ct).ConfigureAwait(false);
        string body = System.Text.Encoding.UTF8.GetString(bytes, 0, length).Trim();
        string text = body;
        try
        {
            using var json = JsonDocument.Parse(body);
            text = MessageIn(json.RootElement) ?? string.Empty;
        }
        catch (JsonException)
        {
            if (body.StartsWith('<')) text = string.Empty; // a web page says nothing useful here
        }
        return string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }

    private static string? MessageIn(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.String) return element.GetString();
        if (element.ValueKind != JsonValueKind.Object) return null;
        foreach (string name in new[] { "error", "message", "detail" })
        {
            if (element.TryGetProperty(name, out var inner) && MessageIn(inner) is { Length: > 0 } text) return text;
        }
        return null;
    }

    public void Dispose() => _http.Dispose();

    private sealed record SpeechRequest(
        [property: JsonPropertyName("model")] string Model,
        [property: JsonPropertyName("input")] string Input,
        [property: JsonPropertyName("voice"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Voice,
        [property: JsonPropertyName("response_format")] string ResponseFormat);
}
