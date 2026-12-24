using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using WonderBuild.Core.Ipc;

namespace WonderBuild.Core.Orchestration.Pipelines.Phases;

/// <summary>
/// The documents the workspace knowledge names (docs/manual.md, "Documents the knowledge names"): text files whose path
/// is written in an always-sent knowledge file. Discovery loads one when a request fits its description; it then goes
/// after the loaded code, marked as rules to follow and cut at <see cref="MaxChars"/>. Any other text file the model
/// asks for is plain context.
/// </summary>
public sealed class KnowledgeDocuments
{
    /// <summary>The most of one document that is sent (about 4,000 tokens).</summary>
    public const int MaxChars = 16_000;

    public const string FollowNote = "(Project document: follow its rules where they apply to this request.)";

    public static readonly KnowledgeDocuments None = new([], [], null);

    private static readonly Regex DocumentPath = new(
        @"(?<![\w./\\@-])(?<path>[\w./\\@-]*\w\.(?:md|mdx|markdown|txt|rst|adoc))(?![\w/\\-])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    // As WorkspaceKnowledgeSource heads each file it sends.
    private static readonly Regex SentFile = new(@"^\[File: (?<path>[^\]\r\n]+)\]\r?$", RegexOptions.Multiline | RegexOptions.CultureInvariant);

    private readonly HashSet<string> _named;
    private readonly HashSet<string> _alwaysSent;
    private readonly IReadOnlyList<string>? _roots;

    private KnowledgeDocuments(IEnumerable<string> named, IEnumerable<string> alwaysSent, IReadOnlyList<string>? roots)
    {
        _alwaysSent = new HashSet<string>(alwaysSent.Select(Normalize), StringComparer.OrdinalIgnoreCase);
        _named = new HashSet<string>(named.Select(Normalize), StringComparer.OrdinalIgnoreCase);
        _named.ExceptWith(_alwaysSent);
        _roots = roots;
    }

    /// <param name="knowledge">The prompt's workspace-knowledge layer, as <c>WorkspaceKnowledgeSource</c> composes it.</param>
    public static KnowledgeDocuments In(string? knowledge, IReadOnlyList<string>? workspaceRoots) =>
        string.IsNullOrWhiteSpace(knowledge)
            ? None
            : new(Paths(DocumentPath, knowledge), Paths(SentFile, knowledge), workspaceRoots);

    /// <summary>These documents without <paramref name="paths"/> (files a change edits are not rules but its subject).</summary>
    public KnowledgeDocuments Except(IEnumerable<string> paths)
    {
        var left = paths.ToList();
        return new(_named.Where(n => !left.Any(p => Matches([n], p))), _alwaysSent, _roots);
    }

    /// <summary>Whether a knowledge file names <paramref name="path"/> as a document (and it is not itself always sent).</summary>
    public bool IsDocument(string path) => _named.Count > 0 && Matches(_named, path);

    /// <summary>Whether the prompt already holds the file in full, as a knowledge file.</summary>
    public bool IsAlwaysSent(string path) => _alwaysSent.Count > 0 && Matches(_alwaysSent, path);

    public bool IsCut(string path, string content) => content.Length > MaxChars && IsDocument(path);

    /// <summary>The log line for the documents among <paramref name="files"/>; null when there are none.</summary>
    public string? LoadedLog(IEnumerable<(string FilePath, string Content)> files)
    {
        var loaded = files.Where(f => IsDocument(f.FilePath))
            .Select(f => IsCut(f.FilePath, f.Content) ? $"{Display(f.FilePath)} (the first {MaxChars} of {f.Content.Length} characters)" : Display(f.FilePath))
            .ToList();
        return loaded.Count == 0 ? null : $"[{DateTime.Now:HH:mm:ss.fff}] [DOCUMENTS] Loaded, as the knowledge files name them: {string.Join(", ", loaded)}";
    }

    private bool Matches(HashSet<string> paths, string path)
    {
        string display = Normalize(Display(path));
        // Without the workspace roots an absolute path is matched by its end (IsSameFile never matches a bare file name).
        return paths.Contains(display) || (System.IO.Path.IsPathRooted(display) && paths.Any(p => WorkspaceHydrationPhase.IsSameFile(display, p)));
    }

    private string Display(string path) => WorkspaceSymbolFormatter.ToDisplayPath(path, _roots);

    private static IEnumerable<string> Paths(Regex pattern, string text) => pattern.Matches(text).Select(m => m.Groups["path"].Value);

    private static string Normalize(string path)
    {
        string posix = path.Replace('\\', '/').Trim();
        while (posix.StartsWith("./", StringComparison.Ordinal)) posix = posix[2..];
        return posix;
    }
}
