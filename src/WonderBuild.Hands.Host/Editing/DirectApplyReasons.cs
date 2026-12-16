using System;

namespace WonderBuild.Hands.Host.Editing;

/// <summary>
/// The reasons a direct apply gives its Applied status event (VS Code Hands: core/applyReasons.ts). The Brain started a
/// direct apply and the user stayed there (or chose to leave), so, unlike a paste the user saved in the editor, it does
/// not ask for the Brain window.
/// </summary>
public static class DirectApplyReasons
{
    public const string Applied = "Applied directly";
    public const string FileCreated = "File created and saved directly";
    public const string FileDeleted = "File deleted directly";

    /// <summary>Whether an Applied status event with <paramref name="reason"/> came from a direct apply (not a saved paste).</summary>
    public static bool IsDirect(string? reason) =>
        string.Equals(reason, Applied, StringComparison.Ordinal) ||
        string.Equals(reason, FileCreated, StringComparison.Ordinal) ||
        string.Equals(reason, FileDeleted, StringComparison.Ordinal);
}
