using System;
using System.Collections.Generic;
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
/// temporary folder, and the editor compares the two, one view per file (at most <see cref="MaxFiles"/>). An added
/// file is compared with an empty one, a deleted file with an empty one on the other side.
/// </summary>
public sealed class CommitDiff
{
    public const int MaxFiles = 20;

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
        int shown = 0;
        foreach (var file in files.Take(MaxFiles))
        {
            string relative = InsideRepository(root, file.Path);
            // A rename or copy is recorded by its new path only, which the parent does not have.
            bool added = file.Status is "A" or "R" or "C" || parentSha == null;
            bool deleted = file.Status == "D";
            string before = await WriteVersionAsync(root, added ? null : parentSha, relative, Path.Combine(folder, "before"), ct).ConfigureAwait(false);
            string after = await WriteVersionAsync(root, deleted ? null : sha, relative, Path.Combine(folder, "after"), ct).ConfigureAwait(false);
            string name = Path.GetFileName(relative);
            await _editor.ShowDiffAsync(before, after, $"{name} ({title})",
                added ? $"{name} (added)" : $"{name} @ {parentSha!.Substring(0, 7)}",
                deleted ? $"{name} (deleted)" : $"{name} @ {sha.Substring(0, 7)}", ct).ConfigureAwait(false);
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
        byte[] content = commit == null ? Array.Empty<byte>() : await GitShowAsync(root, $"{commit}:{relative}", ct).ConfigureAwait(false);
        if (File.Exists(target)) File.SetAttributes(target, FileAttributes.Normal);
        File.WriteAllBytes(target, content);
        File.SetAttributes(target, FileAttributes.ReadOnly);
        return target;
    }

    private static async Task<byte[]> GitShowAsync(string root, string objectName, CancellationToken ct)
    {
        var start = new ProcessStartInfo("git", $"-C \"{root}\" show \"{objectName}\"")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        using var git = Process.Start(start) ?? throw new RpcException(RpcException.InternalError, "Git could not be started.");
        using var output = new MemoryStream();
        var copy = git.StandardOutput.BaseStream.CopyToAsync(output, 81920, ct);
        string error = await git.StandardError.ReadToEndAsync().ConfigureAwait(false);
        await copy.ConfigureAwait(false);
        git.WaitForExit();
        if (git.ExitCode != 0) throw new RpcException(RpcException.InternalError, $"git show {objectName} failed: {error.Trim()}");
        return output.ToArray();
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
        !string.IsNullOrEmpty(value) && Path.IsPathRooted(value) ? value! : throw RpcException.MissingParameter(name);

    private static string RequireSha(string? value, string name) =>
        value != null && Sha.IsMatch(value) ? value : throw RpcException.MissingParameter(name);

    private static string Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
}
