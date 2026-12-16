using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using WonderBuild.Hands.Host.Editor;
using WonderBuild.Hands.Host.Rpc;

namespace WonderBuild.Hands.Host.Workspace;

/// <summary>
/// The workspace's files as Hands may touch them: only files inside the open folders or open in an editor (a wrong or
/// invented path, from a model say, must never reach any other file), read as the editor holds them.
/// </summary>
public sealed class WorkspaceFiles
{
    /// <summary>Folders grep never searches: dependencies, build output and editor state, as VS Code Hands skips them.</summary>
    public static readonly IReadOnlyCollection<string> SkippedFolders =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "node_modules", "bin", "obj", ".git", ".vs", "dist", "out", ".vscode" };

    public const int MaxGrepMatches = 200;

    /// <summary>Files larger than this are not searched: generated data, not source.</summary>
    public const long MaxGrepFileBytes = 4 * 1024 * 1024;

    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    private readonly IEditorHost _editor;

    public WorkspaceFiles(IEditorHost editor)
    {
        _editor = editor;
    }

    /// <summary>The absolute path, or -32603 when it is outside the workspace and not open in an editor.</summary>
    public async Task<string> RequireAllowedAsync(string rawPath, CancellationToken cancellationToken)
    {
        string fullPath = await ResolveAsync(rawPath, cancellationToken).ConfigureAwait(false);
        var workspace = await _editor.GetWorkspaceAsync(cancellationToken).ConfigureAwait(false);
        if (IsInside(fullPath, workspace.Roots) || await _editor.IsOpenInEditorAsync(fullPath, cancellationToken).ConfigureAwait(false))
        {
            return fullPath;
        }
        throw new RpcException(RpcException.InternalError, $"Refused: '{fullPath}' is outside the open workspace folders and not open in an editor.");
    }

    /// <summary>The file's text as the editor holds it, unsaved edits included, when open; else as on disk.</summary>
    public async Task<(string Text, int? Version)> ReadLiveAsync(string fullPath, CancellationToken cancellationToken)
    {
        var open = await _editor.GetOpenDocumentAsync(fullPath, cancellationToken).ConfigureAwait(false);
        if (open != null) return (open.Text, open.Version);
        if (!File.Exists(fullPath)) throw new RpcException(RpcException.InternalError, $"File not found: '{fullPath}'.");
        return (ReadDisk(fullPath), null);
    }

    /// <summary>Lines containing <paramref name="query"/> (plain substring), 1-based, at most <see cref="MaxGrepMatches"/>.</summary>
    public async Task<IReadOnlyList<GrepMatch>> GrepAsync(string query, CancellationToken cancellationToken)
    {
        var workspace = await _editor.GetWorkspaceAsync(cancellationToken).ConfigureAwait(false);
        var matches = new List<GrepMatch>();
        foreach (string file in workspace.Roots.SelectMany(EnumerateSearchable))
        {
            cancellationToken.ThrowIfCancellationRequested();
            string? text = await TryReadForSearchAsync(file, cancellationToken).ConfigureAwait(false);
            if (text == null || text.IndexOf(query, StringComparison.Ordinal) < 0) continue;

            string[] lines = text.Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                if (lines[i].IndexOf(query, StringComparison.Ordinal) < 0) continue;
                matches.Add(new GrepMatch(file, i + 1, lines[i].Trim()));
                if (matches.Count >= MaxGrepMatches) return matches;
            }
        }
        return matches;
    }

    /// <summary>An absolute path as given, or a relative one under the first workspace folder.</summary>
    private async Task<string> ResolveAsync(string rawPath, CancellationToken cancellationToken)
    {
        if (Path.IsPathRooted(rawPath)) return Normalize(rawPath);
        var workspace = await _editor.GetWorkspaceAsync(cancellationToken).ConfigureAwait(false);
        // A relative path is relative to a workspace folder: the one holding the file, else the first (a new file).
        // As in VS Code Hands (resolveStrictWorkspacePath): no file-name search, a path names one file or none.
        foreach (string root in workspace.Roots)
        {
            string candidate = Normalize(Path.Combine(root, rawPath));
            if (File.Exists(candidate)) return candidate;
        }
        return Normalize(workspace.Roots.Count > 0 ? Path.Combine(workspace.Roots[0], rawPath) : rawPath);
    }

    public static bool IsInside(string fullPath, IEnumerable<string> roots)
    {
        string target = Normalize(fullPath).TrimEnd('\\', '/');
        return roots.Any(root =>
        {
            string folder = Normalize(root).TrimEnd('\\', '/');
            return string.Equals(target, folder, StringComparison.OrdinalIgnoreCase)
                || target.StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        });
    }

    public static bool SamePath(string a, string b) =>
        string.Equals(Normalize(a).TrimEnd('\\', '/'), Normalize(b).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);

    public static string Normalize(string path) => Path.GetFullPath(path.Replace('/', Path.DirectorySeparatorChar));

    private static string ReadDisk(string fullPath) => File.ReadAllText(fullPath, Utf8);

    private async Task<string?> TryReadForSearchAsync(string file, CancellationToken cancellationToken)
    {
        try
        {
            var open = await _editor.GetOpenDocumentAsync(file, cancellationToken).ConfigureAwait(false);
            if (open != null) return open.Text;
            if (new FileInfo(file).Length > MaxGrepFileBytes) return null;
            string text = ReadDisk(file);
            return text.IndexOf('\0') >= 0 ? null : text; // binary
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static IEnumerable<string> EnumerateSearchable(string root)
    {
        // A git workspace: git's list (GitFileList), so what .gitignore ignores is never searched.
        if (GitFileList.For(root) is { } listed)
        {
            string rootFull = Normalize(root).TrimEnd('\\', '/');
            foreach (string relative in listed)
            {
                string[] parts = relative.Split('/');
                if (parts.Take(parts.Length - 1).Any(SkippedFolders.Contains)) continue;
                yield return Path.Combine(rootFull, relative.Replace('/', Path.DirectorySeparatorChar));
            }
            yield break;
        }

        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            string folder = pending.Pop();
            string[] files, folders;
            try
            {
                files = Directory.GetFiles(folder);
                folders = Directory.GetDirectories(folder);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            Array.Sort(files, StringComparer.OrdinalIgnoreCase);
            foreach (string file in files) yield return file;
            Array.Sort(folders, StringComparer.OrdinalIgnoreCase);
            for (int i = folders.Length - 1; i >= 0; i--)
            {
                if (!SkippedFolders.Contains(Path.GetFileName(folders[i]))) pending.Push(folders[i]);
            }
        }
    }
}

public sealed record GrepMatch(string File, int Line, string Text);
