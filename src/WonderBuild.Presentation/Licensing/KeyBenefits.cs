using System.Collections.Generic;
using System.Linq;
using WonderBuild.Core.Audio;
using WonderBuild.Core.Configuration;

namespace WonderBuild.Presentation.Licensing;

/// <summary>
/// What a licence key unlocks: two graph themes and two sound themes, for any key,
/// $0 included. They show from day one marked as key benefits; the trial does not include them, so nothing is ever taken
/// away. Nothing in the work (Direct Apply, modes, map, models) is ever locked. The free defaults are what an install
/// without a key starts on, and what a key benefit falls back to without one.
/// </summary>
public static class KeyBenefits
{
    /// <summary>The graph themes a key unlocks.</summary>
    public static IReadOnlyList<CelestialGraphTheme> GraphThemes { get; } = new[]
    {
        CelestialGraphTheme.CopernicanHeliocentric,
        // The persisted identifier for Spinoza's Conatus.
        CelestialGraphTheme.RenaissanceCodexDrafting
    };

    /// <summary>The sound themes a key unlocks.</summary>
    public static IReadOnlyList<CueSoundTheme> SoundThemes { get; } = new[]
    {
        CueSoundTheme.CampanileBells,
        CueSoundTheme.GlassArmonica
    };

    /// <summary>The graph theme an install without a key starts on (the default in <see cref="UserSettings.GraphTheme"/>).</summary>
    public const CelestialGraphTheme FreeGraphTheme = CelestialGraphTheme.CellariusHarmoniaMacrocosmica;

    /// <summary>The sound theme an install without a key starts on (the default in <see cref="UserSettings.SoundTheme"/>).</summary>
    public const CueSoundTheme FreeSoundTheme = CueSoundTheme.MusicaUniversalis;

    /// <summary>The words a theme picker adds after a key benefit's name.</summary>
    public const string Marker = "key benefit";

    /// <summary>The graph themes as the picker lists them: the free ones in their usual order, the key benefits last.</summary>
    public static IReadOnlyList<CelestialGraphTheme> PickerOrder(IEnumerable<CelestialGraphTheme> themes) =>
        themes.OrderBy(IsKeyBenefit).ToList(); // OrderBy is stable: each group keeps its order

    /// <summary>The sound themes as the picker lists them: the free ones first, the key benefits last.</summary>
    public static IReadOnlyList<CueSoundTheme> PickerOrder(IEnumerable<CueSoundTheme> themes) =>
        themes.OrderBy(IsKeyBenefit).ToList();

    public static bool IsKeyBenefit(CelestialGraphTheme theme) => GraphThemes.Contains(theme);

    public static bool IsKeyBenefit(CueSoundTheme theme) => SoundThemes.Contains(theme);

    /// <summary>The theme to use: the chosen one, or the free default when it is a key benefit and there is no key.</summary>
    public static CelestialGraphTheme Allowed(CelestialGraphTheme theme, bool licensed) =>
        licensed || !IsKeyBenefit(theme) ? theme : FreeGraphTheme;

    /// <inheritdoc cref="Allowed(CelestialGraphTheme, bool)"/>
    public static CueSoundTheme Allowed(CueSoundTheme theme, bool licensed) =>
        licensed || !IsKeyBenefit(theme) ? theme : FreeSoundTheme;

    /// <summary>The note a theme picker shows while a key benefit is picked without a key.</summary>
    public static string LockedNote(string themeName) =>
        $"{themeName} is a key benefit: get a licence key (pay what you want, $0 is fine) in Settings › Licence to use it. " +
        "Until then the free theme stays on.";
}
