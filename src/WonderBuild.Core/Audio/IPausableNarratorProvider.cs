namespace WonderBuild.Core.Audio;

/// <summary>A voice provider whose reading can be held and continued where it stopped.</summary>
public interface IPausableNarratorProvider : INarratorVoiceProvider
{
    void Pause();
    void Resume();
}
