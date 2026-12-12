using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace WonderBuild.Core.Vcs;

/// <summary>
/// <see cref="IWorkspaceGit"/> over the git command line. Hardening (docs/workspace-commits.md, "Security"): git is
/// resolved from PATH, never from the workspace or the current folder; arguments go through an argument list, never a
/// shell; the message goes in on stdin; SHAs are checked before use; prompts, editors and pagers are switched off and
/// every command has a timeout, so git can never wait on input.
/// </summary>
public sealed partial class GitCliWorkspace : IWorkspaceGit
{
    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromMinutes(2);

    // Files whose content never goes into a commit-message prompt; their names still do.
    private static readonly string[] SecretLikePatterns =
    {
        "**/.env", "**/.env.*", "**/*.pem", "**/*.key", "**/*.pfx", "**/*.p12", "**/id_rsa*", "**/*secret*"
    };

    private readonly Func<string?> _pathVariable;
    private readonly TimeSpan _timeout;

    public GitCliWorkspace() : this(() => Environment.GetEnvironmentVariable("PATH"), DefaultTimeout)
    {
    }

    public GitCliWorkspace(Func<string?> pathVariable, TimeSpan timeout)
    {
        _pathVariable = pathVariable ?? throw new ArgumentNullException(nameof(pathVariable));
        _timeout = timeout > TimeSpan.Zero ? timeout : throw new ArgumentOutOfRangeException(nameof(timeout));
    }

    [GeneratedRegex("^[0-9a-fA-F]{7,64}$")]
    private static partial Regex ShaPattern();

    public async Task<GitWorkspaceStatus> GetStatusAsync(string workspaceRoot, CancellationToken ct = default)
    {
        string root = RequireFolder(workspaceRoot);

        var top = await RunAsync(root, new[] { "rev-parse", "--show-toplevel" }, null, ct, throwOnError: false);
        if (top.ExitCode != 0)
        {
            throw new GitCommandException($"The workspace folder '{root}' is not in a git repository. {top.StandardError.Trim()}");
        }

        var branch = await RunAsync(root, new[] { "symbolic-ref", "--short", "-q", "HEAD" }, null, ct, throwOnError: false);
        var head = await RunAsync(root, new[] { "rev-parse", "-q", "--verify", "HEAD" }, null, ct, throwOnError: false);
        var status = await RunAsync(
            root, new[] { "status", "--porcelain=v1", "-z", "--untracked-files=all", "--", "." }, null, ct);

        return new GitWorkspaceStatus(
            top.StandardOutput.Trim(),
            branch.ExitCode == 0 ? branch.StandardOutput.Trim() : null,
            head.ExitCode == 0,
            ParsePorcelainStatus(status.StandardOutput));
    }

    public async Task<GitCommitInfo> CommitAllAsync(string workspaceRoot, string message, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(message);
        string root = RequireFolder(workspaceRoot);

        var status = await GetStatusAsync(root, ct);
        string branch = status.Branch
            ?? throw new GitCommandException("HEAD is detached: commits are made on the current branch only.");
        if (status.IsClean) throw new GitCommandException("There is nothing to commit in the workspace folder.");

        await RequireNoOperationInProgressAsync(root, ct);
        ct.ThrowIfCancellationRequested();
        await RunAsync(root, new[] { "add", "-A", "--", "." }, null, ct);
        // INVARIANT: the pathspec keeps changes staged outside the workspace folder out of the commit.
        await RunAsync(root, new[] { "commit", "-F", "-", "--", "." }, message.Trim() + "\n", ct);

        return await ReadHeadCommitAsync(root, branch, ct);
    }

    public async Task<string> DescribeChangesAsync(string workspaceRoot, int maxChars, CancellationToken ct = default)
    {
        if (maxChars <= 0) throw new ArgumentOutOfRangeException(nameof(maxChars));
        string root = RequireFolder(workspaceRoot);

        var status = await GetStatusAsync(root, ct);
        var text = new StringBuilder();
        text.AppendLine("Changed files (status, path):");
        foreach (var change in status.Changes) text.Append(change.Status).Append(' ').AppendLine(change.Path);

        if (status.HasCommits)
        {
            var args = new List<string> { "diff", "HEAD", "--no-color", "--no-ext-diff", "--", "." };
            foreach (var pattern in SecretLikePatterns) args.Add($":(exclude,glob,icase){pattern}");
            var diff = await RunAsync(root, args, null, ct);
            text.AppendLine().AppendLine("Diff against HEAD (untracked files are named above, not shown):");
            text.Append(diff.StandardOutput);
        }

        if (text.Length <= maxChars) return text.ToString();
        const string marker = "\n[diff truncated]";
        return text.ToString(0, Math.Max(0, maxChars - marker.Length)) + marker;
    }

    public async Task<IReadOnlyList<GitFileChange>> GetCommitFilesAsync(string workspaceRoot, string sha, CancellationToken ct = default)
    {
        string root = RequireFolder(workspaceRoot);
        RequireSha(sha);

        var show = await RunAsync(
            root, new[] { "show", "--name-status", "-z", "--format=", "--no-color", sha, "--", "." }, null, ct);
        return ParseNameStatus(show.StandardOutput);
    }

    public async Task<GitRevertResult> RevertAsync(string workspaceRoot, string sha, CancellationToken ct = default)
    {
        string root = RequireFolder(workspaceRoot);
        RequireSha(sha);

        var status = await GetStatusAsync(root, ct);
        string branch = status.Branch
            ?? throw new GitCommandException("HEAD is detached: a revert is committed on the current branch only.");
        if (!status.IsClean)
        {
            throw new GitCommandException("The workspace folder has uncommitted changes: commit them before reverting.");
        }

        string gitDirectory = await RequireNoOperationInProgressAsync(root, ct);
        ct.ThrowIfCancellationRequested();
        // INVARIANT: the message carries "This reverts commit <full sha>." whatever the user's revert.reference is;
        // FindRevertOfAsync matches that line to reconcile a revert whose history write failed.
        var revert = await RunAsync(root, new[] { "-c", "revert.reference=false", "revert", "--no-edit", sha }, null, ct, throwOnError: false);
        // Git has committed the revert: reading it back is not cancellable, or the timeline would miss a revert Git made.
        if (revert.ExitCode == 0) return new GitRevertResult(await ReadHeadCommitAsync(root, branch, CancellationToken.None), Array.Empty<string>(), null);

        // Finish cleanup even if the caller cancels after Git has reported a conflict.
        return await AbortFailedRevertAsync(root, gitDirectory, sha, revert, CancellationToken.None);
    }

    public async Task<GitCommitInfo?> FindRevertOfAsync(string workspaceRoot, string sha, CancellationToken ct = default)
    {
        string root = RequireFolder(workspaceRoot);
        RequireSha(sha);

        var status = await GetStatusAsync(root, ct);
        if (!status.HasCommits) return null;

        var log = await RunAsync(
            root, new[] { "log", "-1", "--format=%H%x00%P", "--fixed-strings", $"--grep=This reverts commit {sha}", "HEAD" }, null, ct);
        string line = log.StandardOutput.Trim();
        if (line.Length == 0) return null;

        var parts = line.Split('\0');
        string revertSha = parts[0].Trim();
        string? parentSha = parts.Length > 1 ? parts[1].Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() : null;
        return new GitCommitInfo(revertSha, parentSha, status.Branch ?? "HEAD", await GetCommitFilesAsync(root, revertSha, ct));
    }

    public async Task<GitPushPreview> GetPushPreviewAsync(string workspaceRoot, CancellationToken ct = default)
    {
        string root = RequireFolder(workspaceRoot);
        var status = await GetStatusAsync(root, ct);
        string branch = status.Branch
            ?? throw new GitCommandException("HEAD is detached: push is allowed from a branch only.");
        if (!status.HasCommits)
        {
            throw new GitCommandException("There are no commits to push on this branch.");
        }

        await RequireNoOperationInProgressAsync(root, ct);
        ct.ThrowIfCancellationRequested();

        // INVARIANT: the count below is of this commit, the one a confirmed push sends (PushAsync), not of whatever HEAD is
        // when the count runs.
        string headSha = await GetHeadShaAsync(root, ct)
            ?? throw new GitCommandException("There are no commits to push on this branch.");

        var upstreamResult = await RunAsync(
            root, new[] { "rev-parse", "--abbrev-ref", "--symbolic-full-name", "@{u}" }, null, ct, throwOnError: false);
        if (upstreamResult.ExitCode != 0)
        {
            return new GitPushPreview(branch, null, null, !status.IsClean, headSha);
        }

        string upstream = upstreamResult.StandardOutput.Trim();
        var aheadResult = await RunAsync(root, new[] { "rev-list", "--count", $"@{{u}}..{headSha}" }, null, ct);
        if (!int.TryParse(aheadResult.StandardOutput.Trim(), out int aheadCount))
        {
            throw new GitCommandException($"Could not read ahead commit count from '{aheadResult.StandardOutput.Trim()}'.");
        }

        var (remote, merge) = await ReadUpstreamConfigAsync(root, branch, ct);
        var pushUrls = remote == null ? null : await ReadPushUrlsAsync(root, remote, ct);
        return new GitPushPreview(branch, upstream, aheadCount, !status.IsClean, headSha, remote, merge, pushUrls);
    }

    public async Task<GitPushResult> PushAsync(string workspaceRoot, GitPushPreview approved, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(approved);
        string root = RequireFolder(workspaceRoot);

        // Read again: the branch, its HEAD or its upstream may have changed while the user was asked.
        var current = await GetPushPreviewAsync(root, ct);
        if (approved.Upstream == null) throw NoUpstream(approved.Branch);
        // What changed comes first: a switch to a branch without an upstream is reported as the switch it is.
        if (DescribePushDrift(approved, current) is { } drift)
        {
            throw new GitCommandException(
                $"Nothing was pushed: {drift} since the push was confirmed. Push again to review what would be sent.");
        }
        if (current.Upstream == null) throw NoUpstream(current.Branch);

        string? remote = approved.Remote;
        string? merge = approved.MergeRef;
        if (string.IsNullOrWhiteSpace(remote)
            || remote.StartsWith('-')
            || string.IsNullOrWhiteSpace(merge)
            || !merge.StartsWith("refs/heads/", StringComparison.Ordinal))
        {
            throw new GitCommandException($"Branch '{approved.Branch}' does not have a valid upstream configuration for push.");
        }

        string sha = approved.HeadSha ?? throw new GitCommandException("The push was confirmed without a commit to push.");
        RequireSha(sha);

        ct.ThrowIfCancellationRequested();
        // The confirmed commit by its SHA, not HEAD: a commit made after the check above is not sent.
        var push = await RunAsync(root, new[] { "push", remote, $"{sha}:{merge}" }, null, ct);
        string summary = string.IsNullOrWhiteSpace(push.StandardError) ? push.StandardOutput.Trim() : push.StandardError.Trim();
        bool alreadyUpToDate = push.StandardError.Contains("Everything up-to-date", StringComparison.OrdinalIgnoreCase);
        return new GitPushResult(approved.Branch, approved.Upstream, alreadyUpToDate, summary);
    }

    private static GitCommandException NoUpstream(string branch) => new(
        $"Branch '{branch}' has no upstream branch configured. Push it once from Git (e.g. git push -u origin {branch}) to set its upstream.");

    /// <summary>The branch's configured remote and merge ref; each null when it is not set.</summary>
    private async Task<(string? Remote, string? MergeRef)> ReadUpstreamConfigAsync(string root, string branch, CancellationToken ct)
    {
        var remoteResult = await RunAsync(root, new[] { "config", "--get", $"branch.{branch}.remote" }, null, ct, throwOnError: false);
        var mergeResult = await RunAsync(root, new[] { "config", "--get", $"branch.{branch}.merge" }, null, ct, throwOnError: false);
        string remote = remoteResult.StandardOutput.Trim();
        string merge = mergeResult.StandardOutput.Trim();
        return (remoteResult.ExitCode == 0 && remote.Length > 0 ? remote : null,
                mergeResult.ExitCode == 0 && merge.Length > 0 ? merge : null);
    }

    /// <summary>
    /// Where a push to <paramref name="remote"/> goes: its push URLs as Git resolves them (pushurl, url and their rewrites).
    /// A remote that is not a configured name (a URL or a path given as the branch's remote) is its own destination.
    /// </summary>
    private async Task<IReadOnlyList<string>> ReadPushUrlsAsync(string root, string remote, CancellationToken ct)
    {
        if (remote.StartsWith('-')) return new[] { remote }; // refused before any push (PushAsync)
        var result = await RunAsync(root, new[] { "remote", "get-url", "--push", "--all", remote }, null, ct, throwOnError: false);
        var urls = result.ExitCode == 0
            ? result.StandardOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            : Array.Empty<string>();
        return urls.Length > 0 ? urls : new[] { remote };
    }

    /// <summary>What differs between the confirmed preview and the current one, as a phrase; null when nothing does.</summary>
    internal static string? DescribePushDrift(GitPushPreview approved, GitPushPreview current)
    {
        if (!string.Equals(approved.Branch, current.Branch, StringComparison.Ordinal))
        {
            return $"the branch changed from '{approved.Branch}' to '{current.Branch}'";
        }
        if (!string.Equals(approved.Upstream, current.Upstream, StringComparison.Ordinal)
            || !string.Equals(approved.Remote, current.Remote, StringComparison.Ordinal)
            || !string.Equals(approved.MergeRef, current.MergeRef, StringComparison.Ordinal))
        {
            return $"the upstream of '{approved.Branch}' changed";
        }
        if (!(approved.PushUrls ?? Array.Empty<string>()).SequenceEqual(current.PushUrls ?? Array.Empty<string>(), StringComparer.Ordinal))
        {
            return $"where '{approved.Remote}' pushes to changed";
        }
        if (approved.HeadSha == null || !string.Equals(approved.HeadSha, current.HeadSha, StringComparison.OrdinalIgnoreCase))
        {
            return $"'{approved.Branch}' has other commits";
        }
        return null;
    }

    public async Task<string?> GetHeadShaAsync(string workspaceRoot, CancellationToken ct = default)
    {
        string root = RequireFolder(workspaceRoot);
        var head = await RunAsync(root, new[] { "rev-parse", "-q", "--verify", "HEAD" }, null, ct, throwOnError: false);
        if (head.ExitCode != 0) return null;

        string sha = head.StandardOutput.Trim();
        return sha.Length > 0 ? sha : null;
    }

    public async Task<string?> GetCurrentBranchAsync(string workspaceRoot, CancellationToken ct = default)
    {
        string root = RequireFolder(workspaceRoot);
        var branch = await RunAsync(root, new[] { "symbolic-ref", "--short", "-q", "HEAD" }, null, ct, throwOnError: false);
        if (branch.ExitCode != 0) return null;

        string name = branch.StandardOutput.Trim();
        return name.Length > 0 ? name : null;
    }

    public async Task<IReadOnlyList<string>> GetChangedFilesSinceAsync(string workspaceRoot, string? baseCommitSha, CancellationToken ct = default)
    {
        var detailed = await GetChangedFilesDetailedAsync(workspaceRoot, baseCommitSha, ct).ConfigureAwait(false);
        return detailed.Files;
    }

    public async Task<GitChangedFilesResult> GetChangedFilesDetailedAsync(string workspaceRoot, string? baseCommitSha, CancellationToken ct = default)
    {
        string root = RequireFolder(workspaceRoot);
        var status = await GetStatusAsync(root, ct);
        string workspaceSubPrefix = await GetWorkspaceSubPrefixAsync(root, ct).ConfigureAwait(false);

        var changed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool baseUnreachable = false;
        bool baseNotInHistory = false;

        if (!string.IsNullOrWhiteSpace(baseCommitSha))
        {
            RequireSha(baseCommitSha);
            // --no-relative keeps the paths repository-relative even when diff.relative is configured, so the
            // workspace sub-prefix below strips them correctly.
            var diff = await RunAsync(
                root,
                new[] { "diff", "--name-only", "-z", "--no-color", "--no-relative", baseCommitSha, "--", "." },
                null,
                ct,
                throwOnError: false);

            if (diff.ExitCode == 0)
            {
                foreach (var repoPath in diff.StandardOutput.Split('\0', StringSplitOptions.RemoveEmptyEntries))
                {
                    AddWorkspaceRelative(changed, repoPath, workspaceSubPrefix);
                }

                // A base that still resolves (e.g. through the reflog) but left HEAD's history was rebased or amended
                // away: report history rewritten and, as for an unreachable base, every dirty working-tree file too.
                baseNotInHistory = await IsAncestorOfHeadAsync(root, baseCommitSha, ct).ConfigureAwait(false) == false;

                // Include untracked files alongside diff-against-working-tree (reverted tracked files stay clean).
                foreach (var file in status.Changes)
                {
                    if (baseNotInHistory || file.Status == "?")
                    {
                        AddWorkspaceRelative(changed, file.Path, workspaceSubPrefix);
                    }
                }
            }
            else
            {
                // Base commit no longer resolves (rebase/amend/GC): flag unreachable and include ALL dirty working-tree files.
                baseUnreachable = true;
                foreach (var file in status.Changes)
                {
                    AddWorkspaceRelative(changed, file.Path, workspaceSubPrefix);
                }
            }
        }
        else
        {
            foreach (var file in status.Changes)
            {
                AddWorkspaceRelative(changed, file.Path, workspaceSubPrefix);
            }
        }

        return new GitChangedFilesResult(
            changed.OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToList(),
            baseUnreachable,
            baseNotInHistory);
    }

    public async Task<bool?> IsAncestorOfHeadAsync(string workspaceRoot, string sha, CancellationToken ct = default)
    {
        string root = RequireFolder(workspaceRoot);
        RequireSha(sha);

        // Exit 0: an ancestor of HEAD (or HEAD itself); 1: not one; anything else (bad object, unborn HEAD): unknown.
        var result = await RunAsync(root, new[] { "merge-base", "--is-ancestor", sha, "HEAD" }, null, ct, throwOnError: false);
        return result.ExitCode switch
        {
            0 => true,
            1 => false,
            _ => null
        };
    }

    /// <summary>
    /// The workspace folder's path inside its repository ("ws/" for a subfolder, empty at the root), as git sees it.
    /// Comparing the folder with git's top level as strings fails when the two are spelled differently: git names the
    /// real path, the folder may come through a link, a Windows short name or macOS's /var for /private/var.
    /// </summary>
    private async Task<string> GetWorkspaceSubPrefixAsync(string workspaceRoot, CancellationToken ct)
    {
        var prefix = await RunAsync(workspaceRoot, new[] { "rev-parse", "--show-prefix" }, null, ct, throwOnError: false)
            .ConfigureAwait(false);
        if (prefix.ExitCode != 0) return string.Empty;
        string norm = prefix.StandardOutput.Trim().Replace('\\', '/').TrimStart('/');
        return norm.Length == 0 || norm.EndsWith('/') ? norm : norm + "/";
    }

    private static void AddWorkspaceRelative(HashSet<string> target, string repoRelativePath, string workspaceSubPrefix)
    {
        string norm = repoRelativePath.Replace('\\', '/').TrimStart('/');
        if (workspaceSubPrefix.Length > 0)
        {
            if (!norm.StartsWith(workspaceSubPrefix, StringComparison.OrdinalIgnoreCase)) return;
            norm = norm[workspaceSubPrefix.Length..];
        }

        if (norm.Length > 0) target.Add(norm);
    }

    private async Task<string> RequireNoOperationInProgressAsync(string root, CancellationToken ct)
    {
        var result = await RunAsync(root, new[] { "rev-parse", "--absolute-git-dir" }, null, ct);
        string gitDirectory = result.StandardOutput.TrimEnd('\r', '\n');
        if (!Path.IsPathFullyQualified(gitDirectory))
        {
            throw new GitCommandException("Git did not provide an absolute repository state directory.");
        }

        string[] operationMarkers = ["REVERT_HEAD", "CHERRY_PICK_HEAD", "MERGE_HEAD", "sequencer", "rebase-merge", "rebase-apply"];

        if (operationMarkers.Any(marker => Path.Exists(Path.Combine(gitDirectory, marker))))
        {
            throw new GitCommandException("A Git operation is already in progress. Finish or abort it in Git before continuing here.");
        }

        return gitDirectory;
    }

    private async Task<GitRevertResult> AbortFailedRevertAsync(
        string root, string gitDirectory, string sha, GitRunResult revert, CancellationToken ct)
    {
        var conflicts = await RunAsync(root, new[] { "diff", "--name-only", "--diff-filter=U", "-z" }, null, ct, throwOnError: false);
        var conflictFiles = conflicts.StandardOutput.Split('\0', StringSplitOptions.RemoveEmptyEntries);

        var inProgress = await RunAsync(root, new[] { "rev-parse", "-q", "--verify", "REVERT_HEAD" }, null, ct, throwOnError: false);
        if (inProgress.ExitCode != 0 || !inProgress.StandardOutput.Trim().StartsWith(sha, StringComparison.OrdinalIgnoreCase)
            || Directory.Exists(Path.Combine(gitDirectory, "sequencer")))
        {
            throw new GitCommandException("revert", revert.ExitCode, revert.StandardError);
        }

        ct.ThrowIfCancellationRequested();
        var abort = await RunAsync(root, new[] { "revert", "--abort" }, null, ct, throwOnError: false);
        if (abort.ExitCode != 0)
        {
            throw new GitCommandException(
                $"The revert failed and could not be aborted; resolve it with git. {revert.StandardError.Trim()} {abort.StandardError.Trim()}");
        }

        return new GitRevertResult(null, conflictFiles, revert.StandardError.Trim());
    }

    private async Task<GitCommitInfo> ReadHeadCommitAsync(string root, string branch, CancellationToken ct)
    {
        var head = await RunAsync(root, new[] { "rev-parse", "HEAD" }, null, ct);
        var parent = await RunAsync(root, new[] { "rev-parse", "-q", "--verify", "HEAD^" }, null, ct, throwOnError: false);
        string sha = head.StandardOutput.Trim();
        return new GitCommitInfo(
            sha,
            parent.ExitCode == 0 ? parent.StandardOutput.Trim() : null,
            branch,
            await GetCommitFilesAsync(root, sha, ct));
    }

    internal static IReadOnlyList<GitFileChange> ParsePorcelainStatus(string output)
    {
        var entries = output.Split('\0', StringSplitOptions.RemoveEmptyEntries);
        var changes = new List<GitFileChange>(entries.Length);
        for (int i = 0; i < entries.Length; i++)
        {
            string entry = entries[i];
            if (entry.Length < 4) continue;
            char x = entry[0], y = entry[1];
            string status = x == '?' ? "?" : (x != ' ' ? x : y).ToString();
            changes.Add(new GitFileChange(status, entry[3..]));
            if (x is 'R' or 'C') i++; // the next entry is the rename's source path
        }

        return changes;
    }

    internal static IReadOnlyList<GitFileChange> ParseNameStatus(string output)
    {
        var tokens = output.Split('\0', StringSplitOptions.RemoveEmptyEntries);
        var changes = new List<GitFileChange>();
        for (int i = 0; i < tokens.Length; i++)
        {
            string status = tokens[i].Trim();
            if (status.Length == 0) continue;
            char kind = status[0];
            if (kind is 'R' or 'C')
            {
                if (i + 2 >= tokens.Length) break;
                changes.Add(new GitFileChange(kind.ToString(), tokens[i + 2]));
                i += 2;
            }
            else
            {
                if (i + 1 >= tokens.Length) break;
                changes.Add(new GitFileChange(kind.ToString(), tokens[i + 1]));
                i++;
            }
        }

        return changes;
    }

    private static string RequireFolder(string workspaceRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workspaceRoot);
        string full = Path.GetFullPath(workspaceRoot);
        if (!Directory.Exists(full)) throw new DirectoryNotFoundException($"The workspace folder '{full}' does not exist.");
        return full;
    }

    private static void RequireSha(string sha)
    {
        if (string.IsNullOrEmpty(sha) || !ShaPattern().IsMatch(sha))
        {
            throw new ArgumentException($"'{sha}' is not a commit SHA.", nameof(sha));
        }
    }

    /// <summary>
    /// The git executable from PATH. Relative PATH entries and entries inside the workspace are skipped, so a
    /// <c>git.exe</c> placed in the repository is never run.
    /// </summary>
    internal string ResolveGitExecutable(string workspaceRoot)
    {
        string exe = OperatingSystem.IsWindows() ? "git.exe" : "git";
        string rootWithSeparator = EnsureTrailingSeparator(Path.GetFullPath(workspaceRoot));
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

        foreach (var entry in (_pathVariable() ?? string.Empty).Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            string dir = entry.Trim().Trim('"');
            if (dir.Length == 0 || !Path.IsPathFullyQualified(dir)) continue;

            string full;
            try
            {
                full = EnsureTrailingSeparator(Path.GetFullPath(dir));
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                continue;
            }

            if (full.StartsWith(rootWithSeparator, comparison)) continue;

            string candidate = Path.Combine(full, exe);
            if (File.Exists(candidate)) return candidate;
        }

        throw new GitCommandException("git was not found on PATH. Install Git and restart WonderBuild.");
    }

    private static string EnsureTrailingSeparator(string path) =>
        path.EndsWith(Path.DirectorySeparatorChar) || path.EndsWith(Path.AltDirectorySeparatorChar)
            ? path
            : path + Path.DirectorySeparatorChar;

    private async Task<GitRunResult> RunAsync(
        string root, IReadOnlyList<string> args, string? stdin, CancellationToken ct, bool throwOnError = true)
    {
        var info = new ProcessStartInfo
        {
            FileName = ResolveGitExecutable(root),
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            // Not the workspace: nothing is ever looked up relative to it.
            WorkingDirectory = AppContext.BaseDirectory
        };

        info.ArgumentList.Add("-C");
        info.ArgumentList.Add(root);
        info.ArgumentList.Add("--no-pager");
        info.ArgumentList.Add("-c");
        info.ArgumentList.Add("core.quotepath=false");
        info.ArgumentList.Add("-c");
        info.ArgumentList.Add("color.ui=false");
        foreach (var arg in args) info.ArgumentList.Add(arg);

        info.Environment["GIT_TERMINAL_PROMPT"] = "0";
        info.Environment["GCM_INTERACTIVE"] = "never";
        info.Environment["GIT_EDITOR"] = "true";
        info.Environment["GIT_SEQUENCE_EDITOR"] = "true";
        info.Environment["GIT_PAGER"] = "cat";

        int commandIndex = 0;
        while (commandIndex + 1 < args.Count && args[commandIndex] == "-c") commandIndex += 2;
        string command = commandIndex < args.Count ? args[commandIndex] : string.Empty;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(_timeout);

        using var process = Process.Start(info) ?? throw new GitCommandException($"git {command} could not be started.");
        try
        {
            var stdout = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var stderr = process.StandardError.ReadToEndAsync(timeout.Token);
            if (stdin != null) await process.StandardInput.WriteAsync(stdin.AsMemory(), timeout.Token);
            process.StandardInput.Close();

            await process.WaitForExitAsync(timeout.Token);
            var result = new GitRunResult(process.ExitCode, await stdout, await stderr);
            if (throwOnError && result.ExitCode != 0) throw new GitCommandException(command, result.ExitCode, result.StandardError);
            return result;
        }
        catch (OperationCanceledException)
        {
            TryKill(process);
            if (ct.IsCancellationRequested) throw;
            throw new GitCommandException($"git {command} did not finish within {_timeout.TotalSeconds:0} s and was stopped.");
        }
    }

    private static void TryKill(Process process)
    {
        try
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException)
        {
            // Exited between the check and the kill.
        }
    }

    private sealed record GitRunResult(int ExitCode, string StandardOutput, string StandardError);
}
