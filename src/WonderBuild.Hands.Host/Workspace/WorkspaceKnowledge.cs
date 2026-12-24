using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace WonderBuild.Hands.Host.Workspace;

/// <summary>
/// The workspace's core knowledge files (<c>workspace/getKnowledge</c>), sent in full with every prompt: CONTREPOINT.md,
/// AGENTS.md and PROJECT.md at the root whatever their case, under their own names, those the user listed in the app
/// (Settings, Workspace), and any under <c>wb.knowledgeFiles</c> in the workspace's package.json, each at most 64 KB with
/// LF line endings. With none of those, the first agent-harness file (CLAUDE.md, then GEMINI.md).
/// </summary>
public static class WorkspaceKnowledge
{
    public const int MaxFileBytes = 64 * 1024;

    private static readonly string[] Defaults = ["contrepoint.md", "agents.md", "project.md"];
    private static readonly string[] HarnessFiles = ["claude.md", "gemini.md"];
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    /// <param name="harnessFallback">Told the harness file that stands in when the workspace has no knowledge file of its own.</param>
    /// <param name="coreFiles">The files the user listed in the app, relative to the workspace.</param>
    public static IReadOnlyList<KnowledgeFile> Read(string? root, Action<string> log, Action<string>? harnessFallback = null, IReadOnlyList<string>? coreFiles = null)
    {
        var files = new List<KnowledgeFile>();
        foreach (var entry in List(root, coreFiles))
        {
            if (entry.Problem != null)
            {
                log($"[Knowledge] '{entry.RelativePath}' is not sent: {entry.Problem}.");
                continue;
            }
            try
            {
                files.Add(ReadFile(entry.FullPath, entry.RelativePath, log));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                log($"[Knowledge] Failed to read '{entry.RelativePath}': {ex.Message}");
                continue;
            }
            if (entry.Origin != KnowledgeOrigin.Harness) continue;
            log($"[Knowledge] No CONTREPOINT.md, AGENTS.md or PROJECT.md: using '{entry.RelativePath}', written for an agent harness.");
            harnessFallback?.Invoke(entry.RelativePath);
        }
        return files;
    }

    /// <summary>
    /// The files <see cref="Read"/> sends, by name, and those listed that it cannot send, with why. What Settings shows,
    /// so the list there and what is sent are decided in one place.
    /// </summary>
    public static IReadOnlyList<KnowledgeEntry> List(string? root, IReadOnlyList<string>? coreFiles = null)
    {
        if (string.IsNullOrEmpty(root) || !Directory.Exists(root)) return Array.Empty<KnowledgeEntry>();
        string rootFull = WorkspaceFiles.Normalize(root!).TrimEnd('\\', '/');
        string[] rootNames = FileNames(rootFull);

        var entries = Defaults.Select(wanted => rootNames.FirstOrDefault(n => n.Equals(wanted, StringComparison.OrdinalIgnoreCase))).OfType<string>()
            .Select(name => Entry(rootFull, name, KnowledgeOrigin.Automatic))
            .Concat((coreFiles ?? Array.Empty<string>()).Where(f => !string.IsNullOrWhiteSpace(f)).Select(f => Entry(rootFull, f.Trim(), KnowledgeOrigin.App)))
            .Concat(ConfiguredInPackageJson(rootFull).Select(f => Entry(rootFull, f, KnowledgeOrigin.PackageJson)))
            .GroupBy(e => e.RelativePath, StringComparer.OrdinalIgnoreCase).Select(g => g.First())
            .OrderBy(e => e.RelativePath, StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (entries.All(e => e.Problem != null) && Harness(rootNames) is { } harness) entries.Add(Entry(rootFull, harness, KnowledgeOrigin.Harness));
        return entries;
    }

    private static KnowledgeEntry Entry(string root, string relative, KnowledgeOrigin origin)
    {
        string full;
        try
        {
            full = WorkspaceFiles.Normalize(Path.Combine(root, relative));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return new KnowledgeEntry(relative, relative, origin, "not a valid path");
        }
        // The workspace boundary: neither a path that leads out of the folder nor a link to a file outside it is read.
        string? problem = !WorkspaceFiles.IsInside(full, new[] { root }) || !WorkspaceFiles.IsInsideResolved(full, new[] { root }) ? "outside the workspace"
            : File.Exists(full) ? null
            : Directory.Exists(full) ? "a folder, not a file"
            : "not found";
        return new KnowledgeEntry(PathPatterns.Posix(relative), full, origin, problem);
    }

    private static List<string> ConfiguredInPackageJson(string root)
    {
        var result = new List<string>();
        string package = Path.Combine(root, "package.json");
        if (!File.Exists(package)) return result;
        try
        {
            using var json = JsonDocument.Parse(File.ReadAllText(package, Utf8));
            foreach (string section in new[] { "wb", "contrepoint" })
            {
                if (json.RootElement.TryGetProperty(section, out var s) && s.ValueKind == JsonValueKind.Object
                    && s.TryGetProperty("knowledgeFiles", out var list) && list.ValueKind == JsonValueKind.Array)
                {
                    result.AddRange(list.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String).Select(e => e.GetString()!.Trim()).Where(f => f.Length > 0));
                    break;
                }
            }
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            // A package.json that cannot be read configures nothing.
        }
        return result;
    }

    /// <summary>The names of the files at the root; none when the root cannot be listed.</summary>
    private static string[] FileNames(string root)
    {
        try
        {
            return Directory.GetFiles(root).Select(Path.GetFileName).ToArray()!;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Array.Empty<string>();
        }
    }

    /// <summary>The first harness file at the root, matched whatever its case.</summary>
    private static string? Harness(string[] names) =>
        HarnessFiles.Select(wanted => names.FirstOrDefault(n => n.Equals(wanted, StringComparison.OrdinalIgnoreCase))).FirstOrDefault(n => n != null);

    public static KnowledgeFile ReadFile(string path, string relative, Action<string> log)
    {
        byte[] bytes = File.ReadAllBytes(path);
        int length = Math.Min(bytes.Length, MaxFileBytes);
        if (bytes.Length > MaxFileBytes) log($"[Knowledge] File '{relative}' exceeded 64 KB and was truncated.");
        int start = length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF ? 3 : 0;
        string content = Utf8.GetString(bytes, start, length - start).Replace("\r\n", "\n");
        return new KnowledgeFile(PathPatterns.Posix(relative), content);
    }
}

public sealed record KnowledgeFile(string RelativePath, string Content);

/// <summary>Why a file is a core knowledge file.</summary>
public enum KnowledgeOrigin
{
    /// <summary>CONTREPOINT.md, AGENTS.md or PROJECT.md at the workspace root.</summary>
    Automatic,

    /// <summary>Listed by the user in the app, for this workspace.</summary>
    App,

    /// <summary>Listed under <c>wb.knowledgeFiles</c> in the workspace's package.json.</summary>
    PackageJson,

    /// <summary>An agent harness's file, standing in while there is no other.</summary>
    Harness,
}

/// <param name="Problem">Why the file is not sent ("not found"); null when it is.</param>
public sealed record KnowledgeEntry(string RelativePath, string FullPath, KnowledgeOrigin Origin, string? Problem);
