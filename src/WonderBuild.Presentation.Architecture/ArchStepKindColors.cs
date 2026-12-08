namespace WonderBuild.Presentation.Architecture;

/// <summary>
/// The accent of a Level 1 step card by kind, shared by both shells (border, kind chip, glyph). A plain step keeps the
/// card's muted border.
/// </summary>
public static class ArchStepKindColors
{
    /// <summary>A step that branches: soft gold, paler than the amber of "needs an update".</summary>
    public const string Decision = "#E5C07B";

    /// <summary>
    /// A step where the flow leaves its own code (I/O, network, another process): periwinkle, so it does not blend into
    /// the teal arrows of the flow (it was cyan until 2026-12-05).
    /// </summary>
    public const string Boundary = "#8B9CF7";

    /// <summary>A step that runs only when something fails: the error-path rose.</summary>
    public const string ErrorHandler = ArchEdgeColors.ErrorBranch;

    /// <summary>The accent for <paramref name="kind"/>, or null for a plain step.</summary>
    public static string? For(WonderBuild.Architecture.ArchStepKind kind) => kind switch
    {
        WonderBuild.Architecture.ArchStepKind.Decision => Decision,
        WonderBuild.Architecture.ArchStepKind.Boundary => Boundary,
        WonderBuild.Architecture.ArchStepKind.ErrorHandler => ErrorHandler,
        _ => null
    };
}
