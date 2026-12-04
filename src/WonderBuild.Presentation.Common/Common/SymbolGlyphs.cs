namespace WonderBuild.Presentation.Common;

/// <summary>
/// The text symbols the app uses inside labels and badges, where a drawn <see cref="LineIcons"/> icon cannot go: planetary,
/// aspect and alchemical signs, never color emoji. Each means one thing across both front ends.
/// INVARIANT: a sign that Unicode also lists as an emoji (♂ ☄ ✒ ⚱ ⏸ ⏹) carries U+FE0E, the text-presentation selector,
/// so a font fallback that reaches a color emoji font (Segoe UI Emoji, Noto Color Emoji) still draws the plain sign.
/// </summary>
public static class SymbolGlyphs
{
    /// <summary>Conjunction: joined to the prompt (the prompt scope, a step pinned into it).</summary>
    public const string Scope = "☌";

    /// <summary>A fixed star: kept as is when the plan is redone.</summary>
    public const string Kept = "✶";

    /// <summary>A manicule, the margin hand pointing at a passage: locate the change in the code.</summary>
    public const string Locate = "☞";

    /// <summary>Mars, the deed: a Task prompt.</summary>
    public const string Task = "♂\uFE0E";

    /// <summary>A comet, the flaw in the heavens' order: a Bug prompt.</summary>
    public const string Bug = "☄\uFE0E";

    /// <summary>Jupiter, whose attribute is the thunderbolt: Quick mode.</summary>
    public const string Quick = "♃";

    /// <summary>Opposition: a task it relies on turned against it since it ran (stale).</summary>
    public const string Stale = "☍";

    /// <summary>Saturn, the binder: locked behind a prerequisite.</summary>
    public const string Locked = "♄";

    /// <summary>Caput mortuum, the dead remains: delete.</summary>
    public const string Discard = "🝎";

    /// <summary>The page-with-a-tab sign: files or assets attached (the drawn icon is <see cref="LineIcons.Scroll"/>).</summary>
    public const string Attached = "⎘";

    /// <summary>Salt, the fixed and solid principle: a shared foundation tier.</summary>
    public const string Foundation = "🜔";

    /// <summary>The crucible, trial by fire: a test suite tier.</summary>
    public const string Tests = "🝥";

    /// <summary>The scribe's nib: the model writes the text for you.</summary>
    public const string Scribe = "✒\uFE0E";

    /// <summary>An urn: the hydration files poured into the prompt's context.</summary>
    public const string Hydration = "⚱\uFE0E";

    /// <summary>A printer's fleuron: the Manifesto.</summary>
    public const string Manifesto = "❦";

    /// <summary>Sextile, the harmonious aspect: configuration.</summary>
    public const string Config = "⚹";

    /// <summary>Reading aloud, where only text fits (menus); the drawn icon is <see cref="LineIcons.Lyre"/>.</summary>
    public const string Read = "♪";

    /// <summary>Paused reading, in text presentation so no font draws it as a color emoji.</summary>
    public const string Pause = "⏸︎";

    /// <summary>Stopped, in text presentation.</summary>
    public const string Stop = "⏹︎";
}
