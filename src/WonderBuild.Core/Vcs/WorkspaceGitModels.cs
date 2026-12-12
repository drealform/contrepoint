namespace WonderBuild.Core.Vcs;

/// <summary>One changed file. <see cref="Path"/> is relative to the repository root, with forward slashes.</summary>
/// <param name="Status">Git's one-letter status: <c>M</c>, <c>A</c>, <c>D</c>, <c>R</c>, <c>C</c>, <c>T</c>, <c>U</c> or <c>?</c> (untracked).</param>
public sealed record GitFileChange(string Status, string Path);

/// <summary>The workspace folder's git state, limited to the files under that folder.</summary>
/// <param name="Branch">The current branch; null on a detached HEAD.</param>
/// <param name="HasCommits">False on a new repository whose branch has no commit yet.</param>
public sealed record GitWorkspaceStatus(
    string RepositoryRoot,
    string? Branch,
    bool HasCommits,
    IReadOnlyList<GitFileChange> Changes)
{
    public bool IsClean => Changes.Count == 0;
}

/// <summary>A commit made or read in the workspace.</summary>
/// <param name="ParentSha">Null for the first commit of a repository.</param>
public sealed record GitCommitInfo(string Sha, string? ParentSha, string Branch, IReadOnlyList<GitFileChange> Files);

/// <summary>
/// The outcome of a revert. On a conflict the revert was aborted and the tree is as it was; <see cref="ConflictFiles"/>
/// names the files that clashed.
/// </summary>
public sealed record GitRevertResult(GitCommitInfo? Commit, IReadOnlyList<string> ConflictFiles, string? Error)
{
    public bool Succeeded => Commit != null;
}

/// <summary>
/// The current branch's push state against its configured upstream. <see cref="HeadSha"/>, <see cref="Remote"/>,
/// <see cref="MergeRef"/> and <see cref="PushUrls"/> pin what a confirmed push sends and where: the push sends that commit
/// to that remote ref at those URLs, and refuses when any of them changed after the preview (null when unknown, e.g. no
/// upstream is configured).
/// </summary>
public sealed record GitPushPreview(
    string Branch,
    string? Upstream,
    int? AheadCount,
    bool HasUncommittedChanges,
    string? HeadSha = null,
    string? Remote = null,
    string? MergeRef = null,
    IReadOnlyList<string>? PushUrls = null)
{
    /// <summary>The push URLs for display, credentials masked (null when none are known).</summary>
    public string? DisplayDestination => PushUrls is { Count: > 0 } urls ? string.Join(", ", urls.Select(GitUrls.Redact)) : null;
}

/// <summary>Git remote URLs as shown to the user.</summary>
public static class GitUrls
{
    /// <summary>
    /// The URL with its credentials masked: all of an http(s) URL's user part (a token is often passed as the user name),
    /// and the password of any other URL. Paths and scp-like addresses (git@host:repo) are returned as they are.
    /// </summary>
    public static string Redact(string url)
    {
        ArgumentNullException.ThrowIfNull(url);
        var web = System.Text.RegularExpressions.Regex.Replace(url, @"^(https?://)[^/@]+@", "$1***@", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        if (web != url) return web;
        return System.Text.RegularExpressions.Regex.Replace(url, @"^([a-z][a-z0-9+.-]*://[^/:@]+):[^/@]*@", "$1:***@", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
    }
}

/// <summary>The outcome of pushing the current branch to its configured upstream.</summary>
public sealed record GitPushResult(string Branch, string Upstream, bool AlreadyUpToDate, string Summary);

/// <summary>
/// Workspace-relative POSIX paths of files changed since a base commit plus working-tree modifications.
/// <see cref="BaseCommitUnreachable"/> is true when the base commit SHA no longer resolves (e.g. amend, rebase, or GC).
/// <see cref="BaseCommitNotInHistory"/> is true when it still resolves (e.g. through the reflog) but is no longer an
/// ancestor of HEAD (rebased or amended away, or HEAD moved to another line of history).
/// </summary>
public sealed record GitChangedFilesResult(
    IReadOnlyList<string> Files,
    bool BaseCommitUnreachable = false,
    bool BaseCommitNotInHistory = false)
{
    /// <summary>The base commit is unreachable or no longer in HEAD's history: the baseline sits on rewritten history.</summary>
    public bool IsHistoryRewritten => BaseCommitUnreachable || BaseCommitNotInHistory;
}

/// <summary>A git command failed. <see cref="StandardError"/> is git's own message.</summary>
public sealed class GitCommandException : Exception
{
    public GitCommandException(string command, int exitCode, string standardError)
        : base($"git {command} failed (exit {exitCode}): {FirstLines(standardError)}")
    {
        Command = command;
        ExitCode = exitCode;
        StandardError = standardError;
    }

    public GitCommandException(string message, Exception? inner = null) : base(message, inner)
    {
        Command = string.Empty;
        StandardError = string.Empty;
    }

    public string Command { get; }
    public int ExitCode { get; }
    public string StandardError { get; }

    private static string FirstLines(string text)
    {
        var trimmed = text.Trim();
        return trimmed.Length <= 600 ? trimmed : trimmed[..600] + "…";
    }
}
