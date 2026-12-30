namespace WonderBuild.Presentation.Common;

/// <summary>Hover text for change actions whose consequence is not visible on the button; every view uses these.</summary>
public static class MutationHints
{
    /// <summary>Mark Done counts the change as applied without checking the file.</summary>
    public const string MarkDone =
        "Counts this change as applied without checking the file. If you did not make it, or made something different, " +
        "the next tasks and later prompts still assume this code is there, which can break them.";

    /// <summary>Mark Done on a Manual change, where it is the normal end.</summary>
    public const string MarkDoneByHand =
        "You have done this change by hand (M). The next tasks and later prompts then count on its result.";

    /// <summary>Why a Manual change is not armed or applied, and what to do with it instead.</summary>
    public const string DoneByHand = "This change is done by hand: follow its steps, then mark it done (M).";
}
