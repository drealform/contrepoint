namespace WonderBuild.Core.History;

/// <summary>
/// A git commit made from WonderBuild, shown on the session's task timeline (docs/workspace-commits.md). The commit
/// itself lives in git; this record ties it to the session's task runs.
/// </summary>
public sealed record WorkspaceCommitRecord(
    Guid Id,
    Guid SessionId,
    string Sha,
    string? ParentSha,
    string Branch,
    string Message,
    DateTime CreatedAtUtc,

    // The latest task run when the commit was made: the timeline draws the commit after it. Null: before any task.
    Guid? AfterTaskId,

    // The task runs since the previous commit of the session, which this commit is taken to hold.
    IReadOnlyList<Guid> CoveredTaskIds,
    IReadOnlyList<CommittedFile> Files,

    // A revert commit: the commit it undoes. On the undone commit: the revert that undid it.
    Guid? RevertsCommitId = null,
    Guid? RevertedByCommitId = null
)
{
    public WorkspaceCommitRecord() : this(
        Guid.Empty, Guid.Empty, string.Empty, null, string.Empty, string.Empty, DateTime.UtcNow, null,
        Array.Empty<Guid>(), Array.Empty<CommittedFile>())
    {
    }

    public string ShortSha => Sha.Length > 7 ? Sha[..7] : Sha;

    public bool IsReverted => RevertedByCommitId != null;

    public bool IsRevert => RevertsCommitId != null;
}

/// <summary>One file of a commit; <see cref="Path"/> is relative to the repository root.</summary>
public sealed record CommittedFile(string Status, string Path)
{
    public CommittedFile() : this(string.Empty, string.Empty)
    {
    }
}

/// <summary>Workspace commits in history. Implemented by the same store as <see cref="ISessionRepository"/>.</summary>
public interface IWorkspaceCommitRepository
{
    /// <summary>The session's commits, oldest first.</summary>
    Task<IReadOnlyList<WorkspaceCommitRecord>> ListCommitsAsync(Guid sessionId, CancellationToken ct = default);

    Task SaveCommitAsync(WorkspaceCommitRecord commit, CancellationToken ct = default);

    /// <summary>Saves <paramref name="commits"/> together: all of them or none (a revert and the commit it reverts point at each other).</summary>
    Task SaveCommitsAsync(IReadOnlyList<WorkspaceCommitRecord> commits, CancellationToken ct = default);
}
