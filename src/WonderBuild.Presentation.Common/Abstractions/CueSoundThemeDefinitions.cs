using WonderBuild.Core.Audio;

namespace WonderBuild.Presentation.Common.Abstractions;

/// <summary>
/// Each theme's instrument and phrase for every <see cref="CueSound"/>. Themes keep each cue's contour (Locate rises,
/// Focus Return falls, Dictation End is two notes, Design Arrived stays open, Coding Done resolves home) so a cue
/// means the same in every theme.
/// </summary>
internal static class CueSoundThemeDefinitions
{
    private const int Tail = CueSoundTones.DictationStartTailMs;

    private static readonly CueVoice Sine = new(5, 5, 0, [new(1, 1)]);

    /// <summary>Fundamental, octave and twelfth with slow swells: soothing rather than a beep.</summary>
    private static readonly CueVoice Organ = new(45, 45, 0, [new(1, 1), new(2, 0.35), new(3, 0.15)]);

    /// <summary>
    /// A plucked gut string: near-instant attack, a fast decay that lets each pluck ring on under the next, upper
    /// harmonics dying first and slightly sharp (string stiffness), which gives the twang.
    /// </summary>
    private static readonly CueVoice Monochord = new(1, 30, 9.0,
        [new(1, 1, 1.0), new(2.002, 0.7, 1.5), new(3.007, 0.5, 2.1), new(4.013, 0.35, 2.8), new(5.02, 0.25, 3.6),
            new(6.03, 0.15, 4.5), new(7.04, 0.1, 5.5)],
        RingMs: 320);

    /// <summary>
    /// A bronze tower bell: struck hard, then hum (an octave below), prime, minor-third tierce, quint, nominal and
    /// superquint ring on for most of a second, overlapping the next strike. The two top partials are the clang of the
    /// strike and die within a few tenths of a second.
    /// </summary>
    private static readonly CueVoice Bell = new(1, 80, 1.6,
        [new(0.5, 0.55, 0.5), new(1, 1, 1.0), new(1.19, 0.6, 1.2), new(1.5, 0.3, 1.5), new(2, 0.65, 1.7),
            new(2.51, 0.3, 2.4), new(2.66, 0.2, 2.8), new(3.98, 0.35, 6.0), new(5.43, 0.25, 9.0)],
        RingMs: 900);

    /// <summary>
    /// Wet glass under a fingertip: a soft swell into a clear, nearly pure tone with a faint shimmer (a lightly detuned
    /// copy and a slow pulse), fading gently so notes overlap a little.
    /// </summary>
    private static readonly CueVoice Glass = new(35, 120, 0.8, [new(1, 1), new(1.003, 0.25), new(2, 0.15, 1.5)],
        RingMs: 260, TremoloHz: 4.0, TremoloDepth: 0.12);

    public static CueTone Get(CueSoundTheme theme, CueSound cue) => theme switch
    {
        CueSoundTheme.MusicaUniversalis => MusicaUniversalis(cue),
        CueSoundTheme.PythagoreanMonochord => PythagoreanMonochord(cue),
        CueSoundTheme.CampanileBells => CampanileBells(cue),
        CueSoundTheme.GlassArmonica => GlassArmonica(cue),
        _ => throw new ArgumentOutOfRangeException(nameof(theme), theme, "Unknown cue sound theme.")
    };

    // Pure tones in C, even and flowing: G4 392, Ab4 415, Bb4 466, B4 494, C5 523, D5 587, E5 659, G5 784, A5 880, C6 1047.
    private static CueTone MusicaUniversalis(CueSound cue) => cue switch
    {
        CueSound.Delete => new(Sine, 0.35, [(659, 90), (523, 90), (392, 180)]),
        CueSound.DictationStart => new(Sine, 0.35, [(880, 160), (0, Tail)]),
        CueSound.DictationEnd => new(Sine, 0.45, [(659, 110), (0, 60), (587, 140)]),
        CueSound.Locate => new(Sine, 0.35, [(523, 60), (784, 60), (1047, 120)]),
        CueSound.FocusReturn => new(Sine, 0.3, [(1047, 80), (784, 80), (659, 80), (523, 180)]),
        // C5 Bb4 Ab4 G4: descending minor lament tetrachord, resting open on the fifth.
        CueSound.ErrorsPillAppeared => new(Sine, 0.24, [(523, 120), (466, 120), (415, 140), (392, 260)]),
        // G4 D5 G5 A5: open fifths up, resting on the ninth.
        CueSound.DesignArrived => new(Organ, 0.2, [(392, 180), (587, 180), (784, 180), (880, 500)]),
        // E5 D5 B4 C5: the leading tone rising into the tonic, a full close.
        CueSound.CodingDone => new(Organ, 0.2, [(659, 200), (587, 200), (494, 200), (523, 600)]),
        _ => throw UnknownCue(cue)
    };

    // Pythagorean tuning on D (pure 3:2 fifths): D4 294, E4 330, F4 348, F#4 372, A4 441, B4 496,
    // D5 588, E5 661. Quick strums and syncopated plucks.
    private static CueTone PythagoreanMonochord(CueSound cue) => cue switch
    {
        CueSound.Delete => new(Monochord, 0.45, [(588, 60), (441, 60), (294, 200)]),
        CueSound.DictationStart => new(Monochord, 0.4, [(588, 180), (0, Tail)]),
        CueSound.DictationEnd => new(Monochord, 0.45, [(441, 70), (0, 30), (294, 150)]),
        CueSound.Locate => new(Monochord, 0.42, [(294, 50), (372, 50), (441, 50), (588, 140)]),
        CueSound.FocusReturn => new(Monochord, 0.42, [(588, 50), (0, 20), (441, 50), (372, 50), (294, 180)]),
        // A4 F4 E4 D4: Pythagorean D minor descent through the narrow minor third and tight limma sigh.
        CueSound.ErrorsPillAppeared => new(Monochord, 0.3, [(441, 120), (348, 140), (330, 130), (294, 240)]),
        // D4 A4, a breath, then D5 E5: fifths stacked upward, resting on the open ninth.
        CueSound.DesignArrived => new(Monochord, 0.34, [(294, 80), (441, 80), (0, 60), (588, 80), (661, 380)]),
        // D5 B4 A4 F#4 E4 D4: a quick run down the scale, home to D.
        CueSound.CodingDone => new(Monochord, 0.34, [(588, 100), (496, 100), (441, 100), (372, 100), (330, 100), (294, 420)]),
        _ => throw UnknownCue(cue)
    };

    // Tower bells in C, a register below the other themes (the hum sounds an octave lower still): G3 196,
    // C4 262, D4 294, Eb4 311, E4 330, G4 392, A4 440, C5 523. Slow, heavy strikes left to ring.
    private static CueTone CampanileBells(CueSound cue) => cue switch
    {
        CueSound.Delete => new(Bell, 0.34, [(392, 180), (262, 140), (196, 300)]),
        CueSound.DictationStart => new(Bell, 0.36, [(523, 190), (0, Tail)]),
        CueSound.DictationEnd => new(Bell, 0.4, [(330, 200), (262, 240)]),
        CueSound.Locate => new(Bell, 0.34, [(262, 110), (330, 110), (392, 220)]),
        CueSound.FocusReturn => new(Bell, 0.3, [(523, 180), (392, 180), (330, 180), (262, 320)]),
        // Eb4 C4 G3: a solemn C minor bell toll settling down to the low fifth.
        CueSound.ErrorsPillAppeared => new(Bell, 0.28, [(311, 210), (262, 210), (196, 320)]),
        // C4 E4 D4 G4 A4: a peal climbing in changes, left on the sixth.
        CueSound.DesignArrived => new(Bell, 0.24, [(262, 220), (330, 220), (294, 220), (392, 220), (440, 500)]),
        // C5 G4 A4 E4 C4: rounds turning down to the tenor bell.
        CueSound.CodingDone => new(Bell, 0.24, [(523, 240), (392, 240), (440, 240), (330, 240), (262, 700)]),
        _ => throw UnknownCue(cue)
    };

    // High glass bowls in G, an octave above the other themes: G5 784, A5 880, Bb5 932, B5 988, C6 1047, D6 1175,
    // E6 1319, G6 1568. Lilting long-short rhythms and arpeggios rather than steps.
    private static CueTone GlassArmonica(CueSound cue) => cue switch
    {
        CueSound.Delete => new(Glass, 0.24, [(1319, 120), (880, 300)]),
        CueSound.DictationStart => new(Glass, 0.22, [(1568, 190), (0, Tail)]),
        CueSound.DictationEnd => new(Glass, 0.26, [(1175, 110), (0, 40), (988, 200)]),
        CueSound.Locate => new(Glass, 0.22, [(1175, 80), (1319, 80), (1568, 220)]),
        CueSound.FocusReturn => new(Glass, 0.22, [(1568, 110), (1175, 220), (988, 300)]),
        // D6 Bb5 G5: a lilting descending G minor arpeggio.
        CueSound.ErrorsPillAppeared => new(Glass, 0.2, [(1175, 220), (932, 160), (784, 340)]),
        // G5 B5 D6 E6: an arpeggio up to the open sixth.
        CueSound.DesignArrived => new(Glass, 0.18, [(784, 180), (988, 180), (1175, 360), (1319, 600)]),
        // D6 B5 C6 A5 G5: a turn around the cadence, settling on G.
        CueSound.CodingDone => new(Glass, 0.18, [(1175, 180), (988, 180), (1047, 180), (880, 180), (784, 700)]),
        _ => throw UnknownCue(cue)
    };

    private static ArgumentOutOfRangeException UnknownCue(CueSound cue) =>
        new(nameof(cue), cue, "Cue sound has no tone in this theme.");
}
