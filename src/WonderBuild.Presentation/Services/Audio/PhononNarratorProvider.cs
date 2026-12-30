using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using WonderBuild.Core.Audio;
using WonderBuild.Core.Audio.Phonon;
using WonderBuild.Core.Configuration;
using WonderBuild.Presentation.Abstractions;

namespace WonderBuild.Presentation.Services.Audio;

/// <summary>Reads with Phonon on this computer, once the user has installed it (<see cref="PhononInstall"/>).</summary>
public sealed class PhononNarratorProvider : ChunkedNarratorProvider, INarratorVoiceProvider
{
    private readonly IPhononVoice _phonon;
    private readonly IUserSettingsSource _settings;

    public PhononNarratorProvider(IUiDispatcher uiDispatcher, IAudioPlayer audioPlayer, IPhononVoice phonon, UserSettingsManager settings)
        : base(uiDispatcher, audioPlayer, Task.Delay)
    {
        _phonon = phonon ?? throw new ArgumentNullException(nameof(phonon));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
    }

    public override NarratorType ProviderType => NarratorType.Phonon;

    protected override string AudioExtension => ".wav";

    public string? NotReadyReason => _phonon.UnsupportedReason ?? (_phonon.IsInstalled ? null : "Phonon is not installed.");

    protected override async Task SynthesizeAsync(string text, Stream output, CancellationToken ct)
    {
        try
        {
            await _phonon.SpeakAsync(SpokenNames.InEnglish(text), _settings.Current.PhononVoice, output, ct).ConfigureAwait(false);
        }
        catch (PhononException ex)
        {
            throw new SpeechServiceException(ex.Message, isPermanent: true, inner: ex); // the same text fails the same way
        }
    }
}
