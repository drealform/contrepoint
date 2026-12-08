namespace WonderBuild.Presentation.Architecture.Graph;

/// <summary>
/// A card that can carry the "(+) ←2 →4" badge (a circled plus the front end draws, then this text): how many of its
/// links the canvas hides while the busy cards' minor links are hidden (<see cref="ArchBusyLinks"/>). Set by the
/// projection before the graph is published; hovering or selecting the card shows them.
/// </summary>
public interface IArchLinkBadgeVertex : IArchPositionedVertex
{
    /// <summary>The badge's fill on a dark theme: a solid blue no line, kind or status badge uses (see <see cref="ArchThemeColors.LinkBadgeColors"/>).</summary>
    public const string BadgeFillHex = "#2563EB";

    /// <summary>The badge's text on <see cref="BadgeFillHex"/>.</summary>
    public const string BadgeTextHex = "#FFFFFF";

    /// <summary>On a light theme: a pale blue tag with dark blue text, like the theme's own accent chips, not a heavy navy block.</summary>
    public const string LightBadgeFillHex = "#DCEBF8";
    public const string LightBadgeTextHex = "#0B5A9C";

    string? HiddenLinksText { get; set; }
    string? HiddenLinksToolTip { get; set; }
    bool HasHiddenLinks { get; }
}

public sealed partial class ArchSubsystemVertex : IArchLinkBadgeVertex
{
    public string? HiddenLinksText { get; set; }
    public string? HiddenLinksToolTip { get; set; }
    public bool HasHiddenLinks => !string.IsNullOrEmpty(HiddenLinksText);
}

public sealed partial class ArchGroupVertex : IArchLinkBadgeVertex
{
    public string? HiddenLinksText { get; set; }
    public string? HiddenLinksToolTip { get; set; }
    public bool HasHiddenLinks => !string.IsNullOrEmpty(HiddenLinksText);
}

public sealed partial class ArchPortalVertex : IArchLinkBadgeVertex
{
    public string? HiddenLinksText { get; set; }
    public string? HiddenLinksToolTip { get; set; }
    public bool HasHiddenLinks => !string.IsNullOrEmpty(HiddenLinksText);
}

public sealed partial class ArchStructuralFileVertex : IArchLinkBadgeVertex
{
    public string? HiddenLinksText { get; set; }
    public string? HiddenLinksToolTip { get; set; }
    public bool HasHiddenLinks => !string.IsNullOrEmpty(HiddenLinksText);
}
