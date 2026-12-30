using System.Text.Json.Serialization;

namespace WonderBuild.Core.Audio;

[JsonConverter(typeof(JsonStringEnumConverter<NarratorType>))]
public enum NarratorType
{
    Disabled,
    WindowsOffline,     // System.Speech (Local SAPI)
    EdgeNeural,          // Microsoft Edge's online read-aloud voices (unofficial use; opt-in only)
    LlmAudioApi,        // An OpenAI-compatible speech API (OpenRouter by default, or a local server; opt-in only)
    Phonon              // Gradium's local English voice, installed on request (PhononVoice)
}