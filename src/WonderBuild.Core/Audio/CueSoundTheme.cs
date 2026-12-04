using System.Text.Json.Serialization;

namespace WonderBuild.Core.Audio;

/// <summary>The instrument and tuning every cue sound is played with. Persisted by name in the user settings.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<CueSoundTheme>))]
public enum CueSoundTheme
{
    /// <summary>Kepler's harmony of the spheres: pure sine tones, with an organ voicing for the Design and Coding phrases.</summary>
    MusicaUniversalis,

    /// <summary>Pythagoras' one-string monochord: plucked string tones in Pythagorean tuning.</summary>
    PythagoreanMonochord,

    /// <summary>Giotto's bell tower in Florence: bronze bells with their inharmonic hum, tierce and nominal partials.</summary>
    CampanileBells,

    /// <summary>Benjamin Franklin's glass armonica: soft, swelling glass tones with a gentle shimmer.</summary>
    GlassArmonica
}
