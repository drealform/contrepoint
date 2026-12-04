namespace WonderBuild.Core.Audio;

/// <summary>
/// Capability interface for narrator providers that support selectable speech synthesis voices (e.g. EdgeNeural).
/// </summary>
public interface IVoiceConfigurableNarratorProvider : INarratorVoiceProvider
{
    string Voice { get; set; }
}
