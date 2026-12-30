namespace WonderBuild.Core.Models;

/// <summary>
/// One applied change as a file's change baseline (<see cref="FileBaseline"/>) sees it: the text the change was checked
/// against and the same text with the change in it. Edits the user made meanwhile are in neither.
/// </summary>
public sealed record AppliedEdit(ScopedMutationId ChangeId, string FilePath, string Before, string After);
