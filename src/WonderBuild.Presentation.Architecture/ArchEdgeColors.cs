namespace WonderBuild.Presentation.Architecture;

/// <summary>
/// The colours the Architecture canvas draws edges in (#RRGGBB). The projector paints edges with them and both shells'
/// legends draw their swatches with them, so the legend always matches the canvas.
/// </summary>
public static class ArchEdgeColors
{
    /// <summary>A call / next step, a code dependency, a file reference.</summary>
    public const string Normal = "#4EC9B0";

    /// <summary>An error or fallback path.</summary>
    public const string ErrorBranch = "#E06C75";


    /// <summary>A call or dependency the map does not show.</summary>
    public const string Divergence = "#F59E0B";

    /// <summary>A dependency to avoid (an avoid rule the code breaks): a muted rose, a hint rather than an alarm.</summary>
    public const string Forbidden = "#C9828C";
}
