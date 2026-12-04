namespace WonderBuild.Presentation.Common;

/// <summary>Hover text for change actions whose consequence is not visible on the button; every view uses these.</summary>
public static class MutationHints
{
    /// <summary>Mark Done counts the change as applied without checking the file.</summary>
    public const string MarkDone =
        "Counts this change as applied without checking the file. If you did not make it, or made something different, " +
        "the next tasks and later prompts still assume this code is there, which can break them.";
}
