using System;

namespace WonderBuild.Presentation.Common;

/// <summary>The rule for a note that asks for a revision (a plan's re-plan note, a change set's revision note).</summary>
public static class RevisionNotes
{
    /// <summary>
    /// Pushing back on a challenge: "About the challenge "…": " is added to the note already written, never in its place,
    /// and the same challenge twice is added once. The user writes what should change after it.
    /// </summary>
    public static string AddChallenge(string note, string challengeDescription)
    {
        ArgumentNullException.ThrowIfNull(note);
        ArgumentNullException.ThrowIfNull(challengeDescription);

        string about = $"About the challenge \"{challengeDescription.Trim()}\": ";
        string written = note.TrimEnd();
        if (written.Length == 0) return about;
        return written.Contains(about.TrimEnd(), StringComparison.Ordinal) ? note : $"{written} {about}";
    }
}
