using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace WonderBuild.Hands.Host.Workspace;

/// <summary>
/// A workspace folder's files as git lists them, for the scans that map it (symbol map, grep), as workspaceFiles.ts
/// does in VS Code Hands.
/// INVARIANT: tracked files still on disk plus untracked files git does not ignore (<c>git ls-files -co
/// --exclude-standard</c>), with each registered, checked-out submodule's files listed the same way under its path.
/// A walk of the disk never applies .gitignore, so ignored copies of the repository (agent worktrees, backups,
/// vendored checkouts) were mapped as projects. Null outside git, when git is missing, or when it lists nothing (an
/// empty repository, or a folder its repository ignores): the caller walks the disk as before.
/// </summary>
public static class GitFileList
{
    /// <summary>Runs git with the arguments in the folder: its output, or null when it failed.</summary>
    public delegate string? GitRunner(string arguments, string workingDirectory);

    /// <summary>A list is reused this long: one request may ask for it more than once.</summary>
    private static readonly TimeSpan Reuse = TimeSpan.FromSeconds(2);
    private const int MaxSubmoduleDepth = 8;
    private const int GitTimeoutMs = 30_000;
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    /// <summary>
    /// One listing per folder at a time: callers asking while it runs wait for it (the symbol map and grep of one
    /// request ask together) instead of each starting git.
    /// </summary>
    private static readonly ConcurrentDictionary<string, Lazy<(DateTime At, IReadOnlyList<string>? Files)>> Lists = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The folder's files, relative with '/' separators, in path order; null when git cannot list them.</summary>
    public static IReadOnlyList<string>? For(string root) => For(root, RunGit);

    internal static IReadOnlyList<string>? For(string root, GitRunner run)
    {
        string key = WorkspaceFiles.Normalize(root).TrimEnd('\\', '/');
        var listing = Lists.GetOrAdd(key, k => Listing(k, run));
        var listed = ValueOf(key, listing);
        if (DateTime.UtcNow - listed.At < Reuse) return listed.Files;
        // Expired: one caller swaps in a new listing; the others (and a caller that lost the swap) wait for that one.
        Lists.TryUpdate(key, Listing(key, run), listing);
        return ValueOf(key, Lists.GetOrAdd(key, k => Listing(k, run))).Files;
    }

    // INVARIANT: the time is taken once git has answered: a slow listing is reused its full time, not stored expired.
    private static Lazy<(DateTime At, IReadOnlyList<string>? Files)> Listing(string key, GitRunner run) =>
        new(() =>
        {
            var files = Directory.Exists(key) ? List(key, run) : null;
            return (DateTime.UtcNow, files);
        }, LazyThreadSafetyMode.ExecutionAndPublication);

    private static (DateTime At, IReadOnlyList<string>? Files) ValueOf(string key, Lazy<(DateTime At, IReadOnlyList<string>? Files)> listing)
    {
        try
        {
            return listing.Value;
        }
        catch
        {
            // A Lazy keeps its exception: dropped, the next caller lists again instead of failing for good.
            Lists.TryRemove(new KeyValuePair<string, Lazy<(DateTime At, IReadOnlyList<string>? Files)>>(key, listing));
            throw;
        }
    }

    /// <summary>The files git lists in <paramref name="root"/> (see the class), sorted; null as <see cref="For"/>.</summary>
    public static IReadOnlyList<string>? List(string root, GitRunner run)
    {
        var files = new HashSet<string>(StringComparer.Ordinal);
        if (!ListRepository(root, "", 0, files, run) || files.Count == 0) return null;
        return files.OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static bool ListRepository(string dir, string prefix, int depth, HashSet<string> files, GitRunner run)
    {
        string? staged = run("ls-files -z --stage", dir);
        string? deleted = staged == null ? null : run("ls-files -z --deleted", dir);
        string? untracked = deleted == null ? null : run("ls-files -z --others --exclude-standard", dir);
        if (staged == null || deleted == null || untracked == null) return false;

        var gone = new HashSet<string>(Entries(deleted), StringComparer.Ordinal);
        // A set: a submodule in a merge conflict has one record per stage, and is listed once.
        var submodules = new HashSet<string>(StringComparer.Ordinal);
        foreach (string record in Entries(staged))
        {
            // "<mode> <object> <stage>\t<path>"; a conflicted file has one record per stage.
            int tab = record.IndexOf('\t');
            if (tab < 0) continue;
            string file = record.Substring(tab + 1);
            if (record.StartsWith("160000 ", StringComparison.Ordinal)) submodules.Add(file);
            else if (!gone.Contains(file)) files.Add(prefix + file);
        }
        foreach (string file in Entries(untracked))
        {
            if (!file.EndsWith("/", StringComparison.Ordinal)) files.Add(prefix + file); // "name/" is a nested repository
        }

        if (depth < MaxSubmoduleDepth)
        {
            foreach (string submodule in submodules)
            {
                string subdir = Path.Combine(dir, submodule.Replace('/', Path.DirectorySeparatorChar));
                // Not checked out (no .git inside): nothing to list.
                bool checkedOut = File.Exists(Path.Combine(subdir, ".git")) || Directory.Exists(Path.Combine(subdir, ".git"));
                if (checkedOut) ListRepository(subdir, prefix + submodule + "/", depth + 1, files, run);
            }
        }
        return true;
    }

    private static IEnumerable<string> Entries(string output) => output.Split('\0').Where(e => e.Length > 0);

    internal static string? RunGit(string arguments, string workingDirectory)
    {
        try
        {
            // core.fsmonitor off: a repository's config must not start a program when its files are listed.
            var start = new ProcessStartInfo("git", "-c core.fsmonitor=false " + arguments)
            {
                WorkingDirectory = workingDirectory,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Utf8,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            using var git = Process.Start(start);
            if (git == null) return null;
            var output = git.StandardOutput.ReadToEndAsync();
            var error = git.StandardError.ReadToEndAsync();
            try
            {
                if (!git.WaitForExit(GitTimeoutMs))
                {
                    try
                    {
                        git.Kill(); // ls-files starts no programs of its own, so no tree kill is needed
                        git.WaitForExit(GitTimeoutMs); // the pipes close, so the reads end before the process is disposed
                    }
                    catch (Exception ex) when (ex is InvalidOperationException or Win32Exception) { }
                    return null;
                }
                // Exited: the output is complete once its pipe closes. Waited for with a limit, as a process git left
                // behind holding the pipe open must not hold the caller's thread for good.
                return git.ExitCode == 0 && output.Wait(GitTimeoutMs) ? output.Result : null;
            }
            finally
            {
                ObserveFaults(output, error); // whichever way it ends, a failed read is not left unobserved
            }
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException or AggregateException)
        {
            return null; // no git on the PATH, the folder is gone, or its output could not be read: the disk walk
        }
    }

    // A read that fails after git was ended is of no interest; observed, it is not reported as unobserved.
    private static void ObserveFaults(params System.Threading.Tasks.Task[] reads)
    {
        foreach (var read in reads) _ = read.ContinueWith(t => _ = t.Exception, System.Threading.Tasks.TaskContinuationOptions.OnlyOnFaulted);
    }
}
