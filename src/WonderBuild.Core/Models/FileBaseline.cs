namespace WonderBuild.Core.Models;

/// <summary>
/// A change baseline: the text of a target file a change was generated from. Hands compares it with the live file and
/// refuses to apply when the lines the change replaces differ, so newer edits are never overwritten silently.
/// <see cref="MutationId"/> is the scoped id ("scope:id") of the one change the copy is for (a retry generated it from
/// newer text); null means the copy is for every change in the file.
/// </summary>
public sealed record FileBaseline(string FilePath, string Text, string? MutationId = null);
