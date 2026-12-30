using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using WonderBuild.Core.Audio;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.Configuration.Secrets;
using WonderBuild.Presentation.Abstractions;

namespace WonderBuild.Presentation.Services.Audio;

/// <summary>
/// Reads with the OpenAI-compatible speech service set in Settings › Audio &amp; Notifications. The settings and the key
/// are read for each part, so a saved change holds from the next one on.
/// </summary>
public sealed class LlmAudioApiNarratorProvider : ChunkedNarratorProvider, INarratorVoiceProvider
{
    private readonly UserSettingsManager _settings;
    private readonly SpeechApiClient _client;

    public override NarratorType ProviderType => NarratorType.LlmAudioApi;

    public LlmAudioApiNarratorProvider(IUiDispatcher uiDispatcher, IAudioPlayer audioPlayer, UserSettingsManager settings)
        : this(uiDispatcher, audioPlayer, settings, new SpeechApiClient(), Task.Delay)
    {
    }

    /// <summary>Tests replace the network and the waits.</summary>
    internal LlmAudioApiNarratorProvider(
        IUiDispatcher uiDispatcher, IAudioPlayer audioPlayer, UserSettingsManager settings,
        SpeechApiClient client, Func<TimeSpan, CancellationToken, Task> delay)
        : base(uiDispatcher, audioPlayer, delay)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _client = client ?? throw new ArgumentNullException(nameof(client));
    }

    public string? NotReadyReason
    {
        get
        {
            var settings = _settings.Current;
            if (SpeechApiClient.EndpointOf(settings.SpeechApiBaseUrl) == null) return "The speech API's base URL is missing or not a web address.";
            return string.IsNullOrWhiteSpace(settings.SpeechApiModel) ? "The speech API has no model set." : null;
        }
    }

    protected override Task SynthesizeAsync(string text, Stream output, CancellationToken ct)
    {
        var settings = _settings.Current;
        string key;
        try
        {
            key = _settings.GetSpeechApiKey();
        }
        catch (SecretStoreException ex)
        {
            throw new SpeechServiceException($"The narrator's API key could not be read: {ex.Message}", isPermanent: true, inner: ex);
        }
        return _client.SynthesizeAsync(
            new SpeechApiOptions(settings.SpeechApiBaseUrl, settings.SpeechApiModel, settings.SpeechApiVoice, key), text, output, ct);
    }

    public override void Dispose()
    {
        base.Dispose();
        _client.Dispose();
    }
}
