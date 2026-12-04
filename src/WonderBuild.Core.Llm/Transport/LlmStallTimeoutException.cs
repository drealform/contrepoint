using System;

namespace WonderBuild.Core.Llm.Transport;

/// <summary>
/// A streaming attempt received no first chunk within the profile's <see cref="ModelProviderConfig.StallTimeoutSeconds"/>.
/// A stage with a fallback profile switches to it instead of retrying the stalled one.
/// </summary>
public sealed class LlmStallTimeoutException : TimeoutException
{
    public LlmStallTimeoutException(string profileName, TimeSpan timeout)
        : base($"No response from '{profileName}' within {timeout.TotalSeconds:0} s (stall timeout).")
    {
        ProfileName = profileName;
        Timeout = timeout;
    }

    public string ProfileName { get; }

    public TimeSpan Timeout { get; }
}
