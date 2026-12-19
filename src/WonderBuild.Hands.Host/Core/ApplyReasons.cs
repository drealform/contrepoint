using System;

namespace WonderBuild.Hands.Host.Core;

/// <summary>
/// The reasons a direct apply gives its Applied status event (core/applyReasons.ts). The Brain started a direct apply
/// and the user stayed there (or chose to leave), so, unlike a paste the user saved in the editor, it does not ask for
/// the Brain window.
/// </summary>
public static class ApplyReasons
{
    public const string Applied = "Applied directly";
    public const string FileCreated = "File created and saved directly";
    public const string FileDeleted = "File deleted directly";

    /// <summary>Whether an Applied status event with this reason came from a direct apply (not from a paste the user saved).</summary>
    public static bool IsDirectApplyReason(string? reason) =>
        string.Equals(reason, Applied, StringComparison.Ordinal) ||
        string.Equals(reason, FileCreated, StringComparison.Ordinal) ||
        string.Equals(reason, FileDeleted, StringComparison.Ordinal);
}
