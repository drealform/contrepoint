using System;

namespace WonderBuild.Presentation.Services;

/// <summary>
/// The prompt of a revised change set: the task's prompt with the user's revision note after it. The change set being
/// revised reaches the model through the conversation journal (the latest code task), so only the note is added. An
/// earlier revision section is replaced: the change set revised now already answered it.
/// </summary>
public static class ChangeSetRevisionPrompt
{
    public const string Heading = "REVISION OF THE PREVIOUS CHANGE SET";

    public static string Compose(string prompt, string note)
    {
        ArgumentNullException.ThrowIfNull(prompt);
        ArgumentException.ThrowIfNullOrWhiteSpace(note);

        int earlier = prompt.IndexOf(Heading, StringComparison.Ordinal);
        string task = (earlier >= 0 ? prompt[..earlier] : prompt).TrimEnd();
        return $"{task}\n\n{Heading}: the user did not apply the change set produced for this task. "
               + $"Produce it again, changed as follows:\n{note.Trim()}";
    }
}
