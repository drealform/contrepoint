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
        // INVARIANT: no control character reaches an editor. A path is the model's to choose (a file it edits or creates),
        // and an editor may put it into a command line: in Neovim a newline started a second Ex line ("!cmd" ran a shell
        // command). No real file needs one.
        if (rawPath.Any(char.IsControl))
        {
            throw new RpcException(RpcException.InvalidParams, "Refused: a file path contains a control character (such as a line break).");
        }
        string fullPath = await ResolveAsync(rawPath, cancellationToken).ConfigureAwait(false);
        var workspace = await _editor.GetWorkspaceAsync(cancellationToken).ConfigureAwait(false);
        if (IsInsideResolved(fullPath, workspace.Roots) || await _editor.IsOpenInEditorAsync(fullPath, cancellationToken).ConfigureAwait(false))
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

    /// <summary>
    /// The workspace boundary: true when the file (or the nearest folder of it that exists, for a new file) lies in a
    /// root once symbolic links and junctions are followed on both, as VS Code Hands checks it (isInsideFolder).
    /// INVARIANT: a link inside the workspace whose target is outside it is outside: without this a link from a cloned
    /// repository, or an <c>npm link</c>ed package, let the model read and change any file on disk. A link to a folder
    /// inside stays inside, and a root reached through a link (macOS /var -> /private/var) holds its files. Only this
    /// check uses the followed paths: callers keep the path as given.
    /// </summary>
    public static bool IsInsideResolved(string fullPath, IEnumerable<string> roots)
    {
        // A path whose links cannot be followed (a loop) is inside no root.
        if (RealPath(fullPath) is not { } target) return false;
        return roots.Any(root => IsInside(target, new[] { RealRoot(root) }));
    }

    /// <summary>A root's followed path, worked out once per root (it is asked for on every file command).</summary>
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> RealRoots = new(StringComparer.OrdinalIgnoreCase);

    private static string RealRoot(string root)
    {
        string full = Normalize(root);
        if (RealRoots.TryGetValue(full, out string? known)) return known;
        string real = RealPath(full) ?? full;
        // A folder not there yet is not remembered: once it is, it may be a link.
        if (Directory.Exists(full)) RealRoots[full] = real;
        return real;
    }

    /// <summary>Links followed one after another before the path counts as a loop (Linux's own limit).</summary>
    private const int MaxLinkHops = 40;

    /// <summary>
    /// The path with every symbolic link and junction on it followed, as realpath gives it; the part that does not exist
    /// yet is kept as given. Null for a loop of links.
    /// </summary>
    internal static string? RealPath(string path) => Follow(Normalize(path), 0);

    private static string? Follow(string full, int hops)
    {
        string? root = Path.GetPathRoot(full);
        if (string.IsNullOrEmpty(root)) return full;
        string[] parts = full.Substring(root!.Length).Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries);
        string current = root;
        for (int i = 0; i < parts.Length; i++)
        {
            string next = Path.Combine(current, parts[i]);
            string? target = LinkTargetOf(next);
            if (ReferenceEquals(target, Unresolvable)) return null;
            if (target == null)
            {
                // Not a link. A missing part ends the walk: nothing below it exists, so nothing below it is a link.
                if (!Directory.Exists(next) && !File.Exists(next)) return Path.Combine(new[] { next }.Concat(parts.Skip(i + 1)).ToArray());
                current = next;
                continue;
            }
            if (++hops > MaxLinkHops) return null;
            // The target may itself lie under links (or be one): followed from its own root. A dangling link counts as
            // its target too, so a new file written through it is judged where it would land.
            string? followed = Follow(Normalize(Path.Combine(current, target)), hops);
            if (followed == null) return null;
            current = followed;
        }
        return current;
    }

    /// <summary>
    /// Whether a folder is a symbolic link or junction. The walks outside git skip these, as git's own list does: one to a
    /// parent folder loops, and one to an outside folder leaves the workspace. A cloud folder (OneDrive) is no link.
    /// </summary>
    internal static bool IsLinkedFolder(string folder)
    {
        try
        {
            // The attribute first: asking every folder for a target would open each of them.
            return (File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0 && LinkTargetOf(folder) != null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Where a symbolic link or junction points (relative to its folder when relative); null for anything else.</summary>
    private static string? LinkTargetOf(string path)
    {
        try
        {
            FileSystemInfo info = Directory.Exists(path) ? new DirectoryInfo(path) : new FileInfo(path);
            string? target = info.LinkTarget;
            return string.IsNullOrEmpty(target) ? null : FromNtForm(target!);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            // Unreadable: nothing can be opened through it either.
            return null;
        }
    }

    // A link target the host cannot place (a volume GUID path, a device): the path counts as inside no root.
    internal static readonly string Unresolvable = new('?', 1);

    /// <summary>
    /// A target in NT form as a Win32 path: "\\??\C:\x" and "\\?\C:\x" become "C:\x", "\\??\UNC\server\share" becomes
    /// "\\server\share". INVARIANT: any other NT form (Volume{guid}, a device) is <see cref="Unresolvable"/>: with its
    /// prefix cut it would read as a relative path and be judged inside the folder of the link.
    /// </summary>
    internal static string FromNtForm(string target)
    {
        string? rest = target.StartsWith(@"\??\", StringComparison.Ordinal) || target.StartsWith(@"\\?\", StringComparison.Ordinal)
            ? target.Substring(4)
            : null;
        if (rest == null) return target;
        if (rest.StartsWith(@"UNC\", StringComparison.OrdinalIgnoreCase)) return @"\\" + rest.Substring(4);
        if (rest.Length >= 2 && char.IsLetter(rest[0]) && rest[1] == ':') return rest;
        return Unresolvable;
    }

    /// <summary>True when the path is a root or lies in one, compared as written (no link is followed).</summary>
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

    public static bool SamePath(string a, string b) => FilePaths.SamePath(a, b);

    public static string Normalize(string path) => FilePaths.Normalize(path);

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
                if (!SkippedFolders.Contains(Path.GetFileName(folders[i])) && !IsLinkedFolder(folders[i])) pending.Push(folders[i]);
            }
        }
    }
}

public sealed record GrepMatch(string File, int Line, string Text);
