using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using WonderBuild.Core.Configuration;

namespace WonderBuild.Core.Llm.Providers;

/// <summary>
/// Stands in for a profile whose stored API key cannot be read (a locked keyring, or a key saved by another Windows
/// user). Every call fails with the reason, so the profile never runs with an environment variable's key instead.
/// </summary>
public sealed class UnreadableKeyClient : ILlmClient
{
    private readonly string _message;

    public UnreadableKeyClient(ModelProviderConfig profile, string reason)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ProviderId = profile.ProviderId;
        DefaultModel = profile.ModelName;
        _message = $"The API key of profile '{profile.ProfileName}' is stored but cannot be read: {reason}";
    }

    public string ProviderId { get; }
    public string DefaultModel { get; }

    public Task<LlmResponse> GenerateAsync(LlmRequest request, CancellationToken ct = default) =>
        Task.FromException<LlmResponse>(new InvalidOperationException(_message));

    public async IAsyncEnumerable<string> GenerateStreamAsync(LlmRequest request, [EnumeratorCancellation] CancellationToken ct = default)
    {
        await Task.CompletedTask;
        throw new InvalidOperationException(_message);
#pragma warning disable CS0162 // An iterator needs a yield to be one.
        yield break;
#pragma warning restore CS0162
    }
}
