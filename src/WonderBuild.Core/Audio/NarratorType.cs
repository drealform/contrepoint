using System.Text.Json.Serialization;

namespace WonderBuild.Core.Audio;

[JsonConverter(typeof(JsonStringEnumConverter<NarratorType>))]
public enum NarratorType
{
    Disabled,
    WindowsOffline,     // System.Speech (Local SAPI)
    EdgeNeural,          // Microsoft Edge's online read-aloud voices (unofficial use; opt-in only)
    LlmAudioApi         // OpenAI / custom speech API: not implemented yet (reads nothing)
}