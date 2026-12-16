using System;

namespace WonderBuild.Presentation.Common;

/// <summary>
/// How wide the Linear Codex column is, the same in both apps: the view's width less its side margins, up to
/// <see cref="MaxWidth"/> screen pixels (centred beyond that), whatever the zoom.
/// </summary>
public static class LinearCodexWidth
{
    /// <summary>The widest the column gets, in screen pixels: wide enough for code, not a full-screen line of prose.</summary>
    public const float MaxWidth = 1600f;

    /// <summary>The margin kept on each side of the column.</summary>
    public const float MinSideMargin = 32f;

    /// <summary>The column's width in screen pixels for a view <paramref name="viewWidth"/> wide.</summary>
    public static float Content(float viewWidth) => Math.Max(0f, Math.Min(viewWidth - (2f * MinSideMargin), MaxWidth));
}
