using System;

namespace WonderBuild.Presentation.Common;

/// <summary>
/// Shortens a long text for a card or panel: at most <see cref="MaxLines"/> lines (and <see cref="MaxChars"/> characters,
/// so one long paragraph is cut too), ending in "…"; the views then offer Copy for the whole text.
/// </summary>
public static class TextClamp
{
    public const int MaxLines = 15;

    /// <summary>About 15 wrapped lines of a card's width.</summary>
    public const int MaxChars = 1800;

    public const string CopyAllLabel = "Copy all";

    public const string CopyAllToolTip = "The text is cut at 15 lines here: copy all of it to the clipboard";

    public static (string Shown, bool IsClamped) Clamp(string? text, int maxLines = MaxLines, int maxChars = MaxChars)
    {
        if (string.IsNullOrEmpty(text)) return (string.Empty, false);

        string normalized = text.Replace("\r\n", "\n").TrimEnd();
        string[] lines = normalized.Split('\n');
        bool clamped = false;
        string shown = normalized;

        if (lines.Length > maxLines)
        {
            shown = string.Join("\n", lines, 0, maxLines).TrimEnd();
            clamped = true;
        }

        if (shown.Length > maxChars)
        {
            int cut = shown.LastIndexOfAny(new[] { ' ', '\n' }, maxChars);
            shown = shown[..(cut > maxChars / 2 ? cut : maxChars)].TrimEnd();
            clamped = true;
        }

        return clamped ? (shown + " …", true) : (normalized, false);
    }
}
