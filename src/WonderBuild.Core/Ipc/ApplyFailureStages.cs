namespace WonderBuild.Core.Ipc;

/// <summary>
/// Failure stages of a direct apply the Brain reads by name. Hands sends its own (ApplyFailureStage in
/// editorDirectApply.ts); the Brain sets <see cref="Unconfirmed"/> itself.
/// </summary>
public static class ApplyFailureStages
{
    /// <summary>Hands did not answer in time: the edit may still land, and Hands' status event then settles the change.</summary>
    public const string Unconfirmed = "Unconfirmed";

    /// <summary>
    /// The edit was made and could not be undone: the file may still hold it, unchecked or unsaved. Written by both
    /// editor hosts: 'Revert' in WonderBuild.Hands/src/commands/editorDirectApply.ts (revertedFailure, undoDirectEdit)
    /// and "Revert" in src/WonderBuild.Hands.Host/Editing/EditCommands.cs.
    /// </summary>
    public const string Revert = "Revert";
}
