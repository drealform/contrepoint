using System;

namespace WonderBuild.Presentation.Services.Audio;

/// <summary>A speech service refused a request or broke it off. The message is shown to the user.</summary>
public class SpeechServiceException : Exception
{
    public SpeechServiceException(string message, int? statusCode = null, TimeSpan? retryAfter = null, bool isPermanent = false, Exception? inner = null)
        : base(message, inner)
    {
        StatusCode = statusCode;
        RetryAfter = retryAfter;
        IsPermanent = isPermanent;
    }

    /// <summary>The HTTP status of the refusal (429 when rate-limited), when there was one.</summary>
    public int? StatusCode { get; }

    /// <summary>How long the service asked to wait (its Retry-After header), when it said.</summary>
    public TimeSpan? RetryAfter { get; }

    /// <summary>Trying again gives the same answer (a refused key, an unknown model or voice), so the reading ends.</summary>
    public bool IsPermanent { get; }
}
