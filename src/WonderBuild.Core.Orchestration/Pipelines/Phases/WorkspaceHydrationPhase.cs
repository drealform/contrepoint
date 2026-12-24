using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using WonderBuild.Core.Ipc;

namespace WonderBuild.Core.Orchestration.Pipelines.Phases;

/// <summary>
/// What a hydration read: the composed context section (empty when no file was read), each file's text as the editor
/// gave it, and the requested files the editor did not return.
/// </summary>
public sealed record HydratedFiles(string Context, IReadOnlyList<(string FilePath, string Content)> Files, IReadOnlyList<string>? Unread = null)
{
    public IReadOnlyList<string> UnreadFiles => Unread ?? Array.Empty<string>();

    public static readonly HydratedFiles Empty = new(string.Empty, Array.Empty<(string, string)>());
}

public sealed class WorkspaceHydrationPhase
{
    private readonly IEditorPeripheral? _peripheral;

    public WorkspaceHydrationPhase(IEditorPeripheral? peripheral)
    {
        _peripheral = peripheral;
    }

    public async Task<string> HydrateFilesAsync(
        IReadOnlyList<string> requiredFiles,
        IReadOnlyList<string>? workspaceRoots = null,
        CancellationToken ct = default,
        KnowledgeDocuments? documents = null) =>
        (await ReadFilesAsync(requiredFiles, workspaceRoots, ct, documents: documents)).Context;

    /// <summary>
    /// Reads the files through the editor: the composed context section and the texts read. INVARIANT: only the section is
    /// cut (<see cref="Compose"/>); the texts are whole, as they become the baselines changes are checked against.
    /// </summary>
    public async Task<HydratedFiles> ReadFilesAsync(
        IReadOnlyList<string> requiredFiles,
        IReadOnlyList<string>? workspaceRoots = null,
        CancellationToken ct = default,
        int? maxCharsPerFile = null,
        KnowledgeDocuments? documents = null)
    {
        ArgumentNullException.ThrowIfNull(requiredFiles);
        if (requiredFiles.Count == 0 || _peripheral == null || !_peripheral.IsConnected)
        {
            return HydratedFiles.Empty;
        }

        var hydrated = await _peripheral.ReadFilesBatchAsync(requiredFiles, ct);
        var unread = Unread(requiredFiles, hydrated);
        if (hydrated.Count == 0)
        {
            return HydratedFiles.Empty with { Unread = unread };
        }

        string context = Compose(hydrated, workspaceRoots, documents, maxCharsPerFile);
        return new HydratedFiles(unread.Count == 0 ? context : $"{context}\n\n{UnreadNote(unread, workspaceRoots)}", hydrated, unread);
    }

    /// <summary>What the model reads about files it was to see and does not: without it, it takes them for loaded.</summary>
    public static string UnreadNote(IReadOnlyList<string> unread, IReadOnlyList<string>? workspaceRoots) =>
        $"NOTE: {string.Join(", ", unread.Select(f => WorkspaceSymbolFormatter.ToDisplayPath(f, workspaceRoots)))} could not be read, so the code is not shown here. Do not guess what is in it.";

    private static IReadOnlyList<string> Unread(IReadOnlyList<string> requested, IReadOnlyList<(string FilePath, string Content)> read)
    {
        var asked = requested.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        // As many as asked for: none is missing, however the editor spells their paths.
        if (read.Select(f => f.FilePath).Distinct(StringComparer.OrdinalIgnoreCase).Count() >= asked.Count) return Array.Empty<string>();
        return asked.Where(a => !read.Any(f => IsSameFile(f.FilePath, a))).ToList();
    }

    /// <summary>
    /// The requisitioned-files section of a run's context: each file fenced under its display path, the project's
    /// <paramref name="documents"/> last, marked as rules and cut at their own limit; <paramref name="maxCharsPerFile"/>
    /// cuts the other files (null: no cut).
    /// </summary>
    public static string Compose(IReadOnlyList<(string FilePath, string Content)> hydrated, IReadOnlyList<string>? workspaceRoots,
        KnowledgeDocuments? documents = null, int? maxCharsPerFile = null)
    {
        documents ??= KnowledgeDocuments.None;
        hydrated = hydrated.OrderBy(f => documents.IsDocument(f.FilePath)).ToList();
        var sb = new StringBuilder();
        sb.AppendLine();
        sb.AppendLine(WonderBuild.Core.Llm.PromptCache.RunContextSections.RequisitionedFilesHeader);

        for (int i = 0; i < hydrated.Count; i++)
        {
            var (path, content) = hydrated[i];
            bool isDocument = documents.IsDocument(path);
            // A cut document has a header of its own: read whole later (a change edits it), it is another block, which a
            // continued chat has not seen yet.
            string part = documents.IsCut(path, content) ? $" (first {KnowledgeDocuments.MaxChars} characters)" : string.Empty;
            sb.AppendLine($"[File: {WorkspaceSymbolFormatter.ToDisplayPath(path, workspaceRoots)}{part}]");
            if (isDocument) sb.AppendLine(KnowledgeDocuments.FollowNote);
            if (HasGeneratedHeader(content))
            {
                sb.AppendLine("(Generated file: change the source it is generated from, never this file.)");
            }
            sb.AppendLine("```");
            sb.AppendLine(Cut(content, isDocument ? KnowledgeDocuments.MaxChars : maxCharsPerFile));
            sb.AppendLine("```");
            sb.AppendLine();
        }

        sb.Append("=====================================");
        return sb.ToString();
    }

    private static string Cut(string content, int? max) =>
        max is { } limit && content.Length > limit ? $"{content[..limit]}\n[cut: the first {limit} of {content.Length} characters]" : content;

    /// <summary>Generated-code markers used across ecosystems, looked for in the first lines only.</summary>
    internal static bool HasGeneratedHeader(string content)
    {
        var head = string.Join('\n', content.Split('\n', 7).Take(6));
        return head.Contains("<auto-generated", StringComparison.OrdinalIgnoreCase)
               || head.Contains("@generated", StringComparison.OrdinalIgnoreCase)
               || head.Contains("do not edit", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Same file when the paths are equal, or one is a workspace-relative path the other (absolute) ends with at a folder
    /// boundary. A bare file name never matches a file in a subfolder, so a src/b/index.ts is not mistaken for src/a/index.ts.
    /// </summary>
    public static bool IsSameFile(string a, string b)
    {
        string x = a.Replace('\\', '/').Trim();
        string y = b.Replace('\\', '/').Trim();
        if (string.Equals(x, y, StringComparison.OrdinalIgnoreCase)) return true;

        var (longer, shorter) = x.Length >= y.Length ? (x, y) : (y, x);
        if (Path.IsPathRooted(shorter) || !shorter.Contains('/')) return false;
        return longer.EndsWith("/" + TrimCurrentDirectory(shorter), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Removes leading "./" and "/" only, so a dot-folder such as ".github" keeps its dot.</summary>
    private static string TrimCurrentDirectory(string path)
    {
        while (true)
        {
            if (path.StartsWith("./", StringComparison.Ordinal)) path = path[2..];
            else if (path.StartsWith('/')) path = path[1..];
            else return path;
        }
    }
}
