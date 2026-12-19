using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using WonderBuild.Hands.Host.Editor;
using WonderBuild.Hands.Host.Rpc;

namespace WonderBuild.Hands.Host.Workspace;

/// <summary>
/// A commit's changes in the editor's diff view (<c>scm/showCommitChanges</c>), for editors without a multi-file
/// commit view of their own: each file's version before and after the commit is read with <c>git show</c> into a
/// temporary folder, and the editor compares the two: all in one view when it has one (<see cref="IEditorMultiDiff"/>),
/// else one view per file (at most <see cref="MaxFiles"/>). An added
/// file is compared with an empty one, a deleted file with an empty one on the other side.
/// </summary>
public sealed class CommitDiff
{
    public const int MaxFiles = 20;

    /// <summary>The cap for an editor that shows every file in one view (<see cref="IEditorMultiDiff"/>).</summary>
    public const int MaxFilesInOneView = 200;

    private static readonly Regex Sha = new("^[0-9a-fA-F]{7,64}$", RegexOptions.Compiled);

    private readonly IEditorHost _editor;
    private readonly Action<string> _log;
    private readonly string _tempRoot;

    public CommitDiff(IEditorHost editor, Action<string> log, string? tempRoot = null)
    {
        _editor = editor;
        _log = log;
        _tempRoot = tempRoot ?? DefaultTempRoot;
    }

    private static readonly string DefaultTempRoot = Path.Combine(Path.GetTempPath(), "Contrepoint", "commit-diff");

    /// <summary>
    /// True for a file this class wrote for a diff view: it is not a workspace file, so becoming the active editor is
    /// not news for the Brain.
    /// </summary>
    public static bool IsTemporaryFile(string path) => WorkspaceFiles.IsInside(path, new[] { DefaultTempRoot });

    public async Task<object> ShowAsync(RpcParams p, CancellationToken ct)
    {
        string root = RequireAbsolute(p.OptionalString("repositoryRoot"), "repositoryRoot");
        string sha = RequireSha(p.OptionalString("sha"), "sha");
        string? parentSha = p.OptionalString("parentSha") is { Length: > 0 } parent ? RequireSha(parent, "parentSha") : null;
        var files = p.Get("files") is { ValueKind: JsonValueKind.Array } list
            ? list.EnumerateArray().Select(f => (Status: Str(f, "status"), Path: Str(f, "path"))).ToList()
            : new List<(string Status, string Path)>();
        if (files.Count == 0) throw new RpcException(RpcException.InternalError, "The commit has no files in this workspace.");
        string title = p.OptionalString("title")?.Trim() is { Length: > 0 } t ? t : $"Commit {sha.Substring(0, 7)}";

        string folder = Path.Combine(_tempRoot, sha.Substring(0, Math.Min(12, sha.Length)));
        // An editor with a multi-file view shows the whole commit in one (as VS Code's own view does); others get one
        // view per file, the first MaxFiles.
        var multi = _editor is IEditorMultiDiff { CanShowDiffs: true } m ? m : null;
        int limit = multi != null ? MaxFilesInOneView : MaxFiles;
        var pairs = new List<(DiffPair Pair, string Title, string LeftLabel, string RightLabel)>();
        foreach (var file in files.Take(limit))
        {
            string relative = InsideRepository(root, file.Path);
            // A rename or copy is recorded by its new path only, which the parent does not have.
            bool added = file.Status is "A" or "R" or "C" || parentSha == null;
            bool deleted = file.Status == "D";
            string before = await WriteVersionAsync(root, added ? null : parentSha, relative, Path.Combine(folder, "before"), ct).ConfigureAwait(false);
            string after = await WriteVersionAsync(root, deleted ? null : sha, relative, Path.Combine(folder, "after"), ct).ConfigureAwait(false);
            string name = Path.GetFileName(relative);
            pairs.Add((new DiffPair(before, after, relative), $"{name} ({title})",
                added ? $"{name} (added)" : $"{name} @ {parentSha!.Substring(0, 7)}",
                deleted ? $"{name} (deleted)" : $"{name} @ {sha.Substring(0, 7)}"));
        }

        if (multi != null && await multi.ShowDiffsAsync(title, pairs.Select(p => p.Pair).ToList(), ct).ConfigureAwait(false))
        {
            if (files.Count > limit) _log($"Commit {sha.Substring(0, 7)} changes {files.Count} files; the first {limit} are shown.");
            return new { shown = pairs.Count };
        }

        int shown = 0;
        foreach (var (pair, fileTitle, leftLabel, rightLabel) in pairs.Take(MaxFiles))
        {
            await _editor.ShowDiffAsync(pair.LeftPath, pair.RightPath, fileTitle, leftLabel, rightLabel, ct).ConfigureAwait(false);
            shown++;
        }
        if (files.Count > MaxFiles) _log($"Commit {sha.Substring(0, 7)} changes {files.Count} files; the first {MaxFiles} are shown.");
        return new { shown };
    }

    /// <summary>The file at that commit (empty when <paramref name="commit"/> is null), written to a read-only temporary file.</summary>
    private async Task<string> WriteVersionAsync(string root, string? commit, string relative, string folder, CancellationToken ct)
    {
        string target = Path.Combine(folder, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        if (File.Exists(target)) File.SetAttributes(target, FileAttributes.Normal);
        if (commit == null) File.WriteAllBytes(target, Array.Empty<byte>());
        else await RunToFileAsync(GitShowStart(root, $"{commit}:{relative}"), target, ct).ConfigureAwait(false);
        File.SetAttributes(target, FileAttributes.ReadOnly);
        return target;
    }

    /// <summary>
    /// <c>git show &lt;commit&gt;:&lt;path&gt;</c> in the repository, each argument passed as it is (ArgumentList): the path comes
    /// from the repository's history, and one with a quote in it, joined into a command line, closed the quote and
    /// passed git options of its own (<c>--output=&lt;file&gt;</c> writes anywhere); a root ending in <c>\</c> escaped its
    /// closing quote the same way.
    /// </summary>
    /// <remarks>
    /// INVARIANT: <paramref name="objectName"/> starts with the commit id (hex, checked by <see cref="RequireSha"/>), so git
    /// cannot take it for an option. <c>--end-of-options</c> would say so too, but git before 2.24 refuses it.
    /// core.fsmonitor off: a repository's config must not start a program (as in GitFileList).
    /// </remarks>
    internal static ProcessStartInfo GitShowStart(string root, string objectName)
    {
        var start = new ProcessStartInfo("git")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (string argument in new[] { "-c", "core.fsmonitor=false", "-C", root, "show", objectName }) start.ArgumentList.Add(argument);
        return start;
    }

    /// <summary>How long a git that was ended is waited for, so its pipes close before it is disposed.</summary>
    private const int KillWaitMs = 5000;

    /// <summary>
    /// Runs the program and streams its output into <paramref name="target"/> (a large file never sits in memory),
    /// reading its errors at the same time so neither pipe fills and holds it. Cancelled, or failing to write, it ends
    /// the program and whatever it started, and the partial file is deleted. <paramref name="started"/> is for tests.
    /// </summary>
    internal static async Task RunToFileAsync(ProcessStartInfo start, string target, CancellationToken ct, Action<Process>? started = null)
    {
        ct.ThrowIfCancellationRequested();
        // The file first: a target that cannot be written starts no program.
        var file = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.Read, 81920, useAsync: true);
        Process? git = null;
        Task<string>? error = null;
        bool done = false;
        try
        {
            try
            {
                git = Process.Start(start) ?? throw new RpcException(RpcException.InternalError, "Git could not be started.");
            }
            catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
            {
                throw new RpcException(RpcException.InternalError, $"Git could not be started: {ex.Message}");
            }
            started?.Invoke(git);
            error = git.StandardError.ReadToEndAsync(CancellationToken.None);
            // A read of the output pipe may not see the token until git writes again: ending git ends the read.
            using var onCancel = ct.Register(static g => Kill((Process)g!), git);
            await git.StandardOutput.BaseStream.CopyToAsync(file, 81920, ct).ConfigureAwait(false);
            await file.FlushAsync(ct).ConfigureAwait(false);
            await git.WaitForExitAsync(ct).ConfigureAwait(false);
            string message = await error.ConfigureAwait(false);
            if (git.ExitCode != 0)
            {
                string objectName = start.ArgumentList.Count > 0 ? start.ArgumentList[start.ArgumentList.Count - 1] : "";
                throw new RpcException(RpcException.InternalError, $"git show {objectName} failed: {message.Trim()}");
            }
            done = true;
        }
        catch when (git != null && !done)
        {
            Stop(git);
            throw;
        }
        finally
        {
            // Whichever way it ends, a failed read is not left unobserved.
            if (error != null) _ = error.ContinueWith(t => _ = t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
            git?.Dispose();
            await file.DisposeAsync().ConfigureAwait(false);
            if (!done) TryDelete(target);
        }
    }

    /// <summary>Ends the program and its children (a cancelled or failed run), and waits for it to go.</summary>
    private static void Stop(Process git)
    {
        Kill(git);
        try
        {
            git.WaitForExit(KillWaitMs); // the pipes close, so the reads end before the process is disposed
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception) { }
    }

    /// <summary>Ends the program and its children; it may have ended already.</summary>
    private static void Kill(Process git)
    {
        try
        {
            if (!git.HasExited) git.Kill(entireProcessTree: true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException or AggregateException) { }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static string InsideRepository(string root, string relative)
    {
        string full = WorkspaceFiles.Normalize(Path.Combine(root, relative ?? ""));
        if (string.IsNullOrEmpty(relative) || !WorkspaceFiles.IsInside(full, new[] { root }) || WorkspaceFiles.SamePath(full, root))
        {
            throw new RpcException(RpcException.InternalError, $"The path '{relative}' is not inside the repository.");
        }
        return PathPatterns.Posix(full.Substring(WorkspaceFiles.Normalize(root).TrimEnd('\\', '/').Length + 1));
    }

    private static string RequireAbsolute(string? value, string name) =>
        // Fully qualified: a rooted "\repo" or "C:repo" would be resolved against the host's current drive or folder.
        !string.IsNullOrEmpty(value) && Path.IsPathFullyQualified(value) ? value! : throw RpcException.MissingParameter(name);

    private static string RequireSha(string? value, string name) =>
        value != null && Sha.IsMatch(value) ? value : throw RpcException.MissingParameter(name);

    private static string Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
}
