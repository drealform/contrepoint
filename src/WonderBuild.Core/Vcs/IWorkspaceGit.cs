namespace WonderBuild.Core.Vcs;

/// <summary>
/// Git for a workspace folder (docs/workspace-commits.md). Every command is limited to the files under
/// <c>workspaceRoot</c>, also when the repository root is a parent folder. Commits go to the current branch only,
/// pushes target the current branch's configured upstream only (no force-push), and no branch is created or switched.
/// </summary>
public interface IWorkspaceGit
{
    /// <summary>Throws <see cref="GitCommandException"/> when git is missing or the folder is not in a repository.</summary>
    Task<GitWorkspaceStatus> GetStatusAsync(string workspaceRoot, CancellationToken ct = default);

    /// <summary>
    /// Stages every change under the folder (tracked and untracked, as .gitignore allows) and commits it to the current
    /// branch. Changes staged outside the folder stay staged and out of the commit. Throws on a detached HEAD or when
    /// there is nothing to commit.
    /// </summary>
    Task<GitCommitInfo> CommitAllAsync(string workspaceRoot, string message, CancellationToken ct = default);

    /// <summary>
    /// The uncommitted changes as text for a commit-message prompt: a stat, the untracked file names and the diff
    /// against HEAD, capped at <paramref name="maxChars"/>. The content of files that look like secrets is left out.
    /// </summary>
    Task<string> DescribeChangesAsync(string workspaceRoot, int maxChars, CancellationToken ct = default);

    /// <summary>The files a commit changed, limited to the folder.</summary>
    Task<IReadOnlyList<GitFileChange>> GetCommitFilesAsync(string workspaceRoot, string sha, CancellationToken ct = default);

    /// <summary>
    /// Reverts the commit with a new commit on the current branch. The folder must have no uncommitted changes. A
    /// conflict aborts the revert and is returned, not thrown.
    /// </summary>
    Task<GitRevertResult> RevertAsync(string workspaceRoot, string sha, CancellationToken ct = default);

    /// <summary>
    /// The newest commit in HEAD's history that reverts <paramref name="sha"/> (its message carries git revert's own
    /// "This reverts commit &lt;sha&gt;."), or null when there is none or the branch has no commits.
    /// </summary>
    Task<GitCommitInfo?> FindRevertOfAsync(string workspaceRoot, string sha, CancellationToken ct = default);

    /// <summary>Reads the current branch, its configured upstream, and how many commits are ahead of upstream.</summary>
    Task<GitPushPreview> GetPushPreviewAsync(string workspaceRoot, CancellationToken ct = default);

    /// <summary>
    /// Pushes the commit <paramref name="approved"/> names to the upstream it names, without force-pushing. Refuses
    /// (<see cref="GitCommandException"/>) and pushes nothing when the branch, its HEAD or its upstream changed since that
    /// preview was read, so what is sent is what the user confirmed.
    /// </summary>
    Task<GitPushResult> PushAsync(string workspaceRoot, GitPushPreview approved, CancellationToken ct = default);

    /// <summary>The full commit SHA of HEAD, or null when the repository has no commits yet.</summary>
    Task<string?> GetHeadShaAsync(string workspaceRoot, CancellationToken ct = default) =>
        Task.FromResult<string?>(null);

    /// <summary>The current git branch name, or null on detached HEAD or non-git folders.</summary>
    Task<string?> GetCurrentBranchAsync(string workspaceRoot, CancellationToken ct = default) =>
        Task.FromResult<string?>(null);

    /// <summary>
    /// Whether <paramref name="sha"/> is HEAD or one of its ancestors: false when it resolves but is not in HEAD's history
    /// (rebased or amended away), null when unknown (the SHA does not resolve, the branch has no commits, or git fails).
    /// </summary>
    Task<bool?> IsAncestorOfHeadAsync(string workspaceRoot, string sha, CancellationToken ct = default) =>
        Task.FromResult<bool?>(null);

    /// <summary>
    /// Workspace-relative POSIX paths of files changed between <paramref name="baseCommitSha"/> and the current working
    /// tree (including staged, unstaged, and untracked changes), plus whether <paramref name="baseCommitSha"/> could not
    /// be resolved (e.g. after rebase, amend, or GC) or is no longer an ancestor of HEAD. In both of those cases every
    /// dirty working-tree file is reported as well.
    /// </summary>
    async Task<GitChangedFilesResult> GetChangedFilesDetailedAsync(string workspaceRoot, string? baseCommitSha, CancellationToken ct = default) =>
        new(await GetChangedFilesSinceAsync(workspaceRoot, baseCommitSha, ct).ConfigureAwait(false), BaseCommitUnreachable: false);

    /// <summary>
    /// Workspace-relative POSIX paths of files changed between <paramref name="baseCommitSha"/> and the current working
    /// tree (including untracked files). When <paramref name="baseCommitSha"/> is null or empty, returns dirty working
    /// tree files only. Reverted files whose contents match <paramref name="baseCommitSha"/> are not reported.
    /// </summary>
    Task<IReadOnlyList<string>> GetChangedFilesSinceAsync(string workspaceRoot, string? baseCommitSha, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());
}
