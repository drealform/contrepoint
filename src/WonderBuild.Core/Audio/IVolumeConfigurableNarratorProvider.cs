namespace WonderBuild.Core.Audio;

/// <summary>
/// Capability interface for narrator providers that support playback volume control (0–100%).
/// </summary>
public interface IVolumeConfigurableNarratorProvider : INarratorVoiceProvider
{
    int VolumePercent { get; set; }
}
