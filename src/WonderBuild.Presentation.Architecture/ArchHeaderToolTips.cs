namespace WonderBuild.Presentation.Architecture;

/// <summary>
/// The Architecture tab header's fixed tooltips (the Graph/List, All/Scope/Task and Flow/Files segments, Sort), one text
/// for both shells: WPF binds them with x:Static, Godot reads them.
/// </summary>
public static class ArchHeaderToolTips
{
    public const string Graph = "The map as a canvas";
    public const string List = "The map as a list, in reading order";

    // The Scope and Task filters leave out what they do not match (the projectors skip it); they do not dim it.
    public const string FilterAll = "Everything in this view";
    public const string FilterScope = "Only the pinned nodes and folder scopes";
    public const string FilterTask = "Only what the current task or plan touches";

    // Links: Level 0, an opened group and Files.
    public const string LinksAll = "Draw every link between the cards";
    public const string LinksBusyHidden = "A busy card (more than 5 links) shows only its 3 strongest — on large file grids, links wait for hover or select; a badge counts the rest";

    public const string Flow = "This project's flow: its steps and the calls between them";
    public const string Files = "This project's files and the references between them";

    /// <summary>The layout action, named Sort on every surface (the ⋯ menu, the canvas button, the canvas menu).</summary>
    public const string Sort = "Lays this view out again and saves the positions.";
}
