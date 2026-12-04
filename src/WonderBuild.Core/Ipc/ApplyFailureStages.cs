namespace WonderBuild.Core.Ipc;

/// <summary>Failure stages of a direct apply that the Brain sets itself; Hands sends its own (ApplyFailureStage in editorCommands.ts).</summary>
public static class ApplyFailureStages
{
    /// <summary>Hands did not answer in time: the edit may still land, and Hands' status event then settles the change.</summary>
    public const string Unconfirmed = "Unconfirmed";
}
