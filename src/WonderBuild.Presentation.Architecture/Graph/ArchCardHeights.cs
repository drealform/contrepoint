using System;
using System.Threading;
using WonderBuild.Core.Configuration;

namespace WonderBuild.Presentation.Architecture.Graph;

/// <summary>
/// One rule for room cards, ghosts and jumps: a title shows at most two lines at any font size, and the layout reserves
/// exactly that. <see cref="TextAllowance"/> is the height added to a card's one-line size; <see cref="TitleMaxHeightAt"/>
/// is the title's limit the WPF card applies (Godot caps the lines itself). A card that fits one line just has more room
/// around it. Set from the settings by <see cref="ArchTabViewModel"/>.
/// </summary>
public static class ArchCardHeights
{
    /// <summary>The card title's font size at offset 0 (WPF's ArchCardTitleStyle, AppFontSize.12.5).</summary>
    public const double TitleFontSize = 12.5;

    // A text line's height per point of font size (the default line spacing). Measured on the WPF cards: a second title
    // line adds 16.6 at offset 0, and each point of font size grows the one-line card by 2.66 (its title and meta lines).
    private const double LineSpacing = 1.33;
    private const int OneLineCardTextLines = 2;

    // The title's two-line limit at offset 0 (WPF's ArchCardTitleStyle): it grows with the font so a second line always
    // fits and a third never does.
    private const double TitleMaxHeight = 36;

    private static int _fontOffset;

    /// <summary>The font size setting (UserSettings.GlobalFontSizeOffset), clamped to its range.</summary>
    public static int FontOffset
    {
        get => Volatile.Read(ref _fontOffset);
        set => Volatile.Write(ref _fontOffset, Math.Clamp(value, UserSettings.MinimumGlobalFontSizeOffset, UserSettings.MaximumGlobalFontSizeOffset));
    }

    /// <summary>
    /// The second title line at the current font size, plus how much the one-line card grows (or shrinks) with it.
    /// 1 unit at offset -4, 17 at 0, 33 at +4.
    /// </summary>
    public static double TextAllowance => TextAllowanceAt(FontOffset);

    /// <summary><see cref="TextAllowance"/> at a given font offset, in whole units (positions are rounded too).</summary>
    public static double TextAllowanceAt(int fontOffset) =>
        Math.Ceiling(LineSpacing * (TitleFontSize + fontOffset) + OneLineCardTextLines * LineSpacing * fontOffset);

    /// <summary>The title's height limit at a given font offset: two lines fit, a third does not. 36 at offset 0.</summary>
    public static double TitleMaxHeightAt(int fontOffset) => TitleMaxHeight * (TitleFontSize + fontOffset) / TitleFontSize;
}
