using System;
using System.ClientModel;
using System.IO;
using System.Text.Json;

namespace WonderBuild.Core.Llm.Transport;

/// <summary>
/// A provider rejected the HTTP request. Carries the provider's own explanation (e.g. "Please pass a valid API key")
/// as the message, because SDK exceptions expose only the status line and some fail to parse the error payload.
/// </summary>
public sealed class LlmProviderRequestException : Exception
{
    private const int MaxRawBodyChars = 2000;

    public int StatusCode { get; }
    public string? ProviderMessage { get; }
    public string? RawBody { get; }

    public LlmProviderRequestException(int statusCode, string? providerMessage, string? rawBody, Exception innerException)
        : base(BuildMessage(statusCode, providerMessage, innerException), innerException)
    {
        StatusCode = statusCode;
        ProviderMessage = providerMessage;
        RawBody = rawBody;
    }

    public static LlmProviderRequestException FromClientResult(ClientResultException exception)
    {
        ArgumentNullException.ThrowIfNull(exception);

        string? body = ReadBody(exception);
        return new LlmProviderRequestException(exception.Status, ExtractProviderMessage(body), Truncate(body), exception);
    }

    /// <summary>
    /// For providers called over plain HTTP: the status line becomes the inner exception, the body the explanation.
    /// </summary>
    public static LlmProviderRequestException FromHttpResponse(int statusCode, string? reasonPhrase, string? body) =>
        new(statusCode, ExtractProviderMessage(body), Truncate(body),
            new System.Net.Http.HttpRequestException($"HTTP {statusCode} ({reasonPhrase})", null, (System.Net.HttpStatusCode)statusCode));

    /// <summary>
    /// Finds <c>error.message</c> (or a top-level <c>message</c> or <c>detail</c>) in an error payload shaped as an object or as an array
    /// of objects (Google's OpenAI-compatible endpoint). Returns null for non-JSON or unrecognized payloads.
    /// </summary>
    public static string? ExtractProviderMessage(string? body)
    {
        if (string.IsNullOrWhiteSpace(body)) return null;

        try
        {
            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;
            if (root.ValueKind == JsonValueKind.Array)
            {
                if (root.GetArrayLength() == 0) return null;
                root = root[0];
            }

            if (root.ValueKind != JsonValueKind.Object) return null;
            if (root.TryGetProperty("error", out var error))
            {
                if (error.ValueKind == JsonValueKind.String) return NullIfBlank(error.GetString());
                if (error.ValueKind == JsonValueKind.Object && error.TryGetProperty("message", out var nested) && nested.ValueKind == JsonValueKind.String)
                {
                    return NullIfBlank(nested.GetString());
                }
            }

            if (root.TryGetProperty("message", out var message) && message.ValueKind == JsonValueKind.String)
            {
                return NullIfBlank(message.GetString());
            }

            // An error body of the form {"detail": "..."} (a local proxy may answer so).
            return root.TryGetProperty("detail", out var detail) && detail.ValueKind == JsonValueKind.String
                ? NullIfBlank(detail.GetString())
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? ReadBody(ClientResultException exception)
    {
        var response = exception.GetRawResponse();
        if (response is null) return null;

        try
        {
            // Streaming calls leave the error response unbuffered; reading it here is the only chance to see it.
            return response.BufferContent()?.ToString();
        }
        catch (Exception readError) when (readError is InvalidOperationException or ObjectDisposedException or IOException)
        {
            return null;
        }
    }

    private static string BuildMessage(int statusCode, string? providerMessage, Exception innerException)
    {
        string status = statusCode > 0 ? $"HTTP {statusCode}" : "no HTTP status";
        return providerMessage is null
            ? $"Provider request failed ({status}): {FirstLine(innerException.Message)}"
            : $"Provider rejected the request ({status}): {providerMessage}";
    }

    private static string FirstLine(string text)
    {
        int newline = text.IndexOfAny(new[] { '\r', '\n' });
        return (newline < 0 ? text : text[..newline]).Trim();
    }

    private static string? Truncate(string? body) =>
        body is { Length: > MaxRawBodyChars } ? body[..MaxRawBodyChars] + "…" : body;

    private static string? NullIfBlank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
