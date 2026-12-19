using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace WonderBuild.Hands.Host.Workspace;

/// <summary>
/// The workspace's knowledge files (<c>workspace/getKnowledge</c>), as VS Code Hands reads them: CONTREPOINT.md,
/// AGENTS.md and PROJECT.md at the root whatever their case, under their own names, and any listed under <c>wb.knowledgeFiles</c> in the workspace's package.json, each at most
/// 64 KB with LF line endings, plus those the editor's settings list. With none of those, the first agent-harness
/// file (CLAUDE.md, then GEMINI.md).
/// </summary>
public static class WorkspaceKnowledge
{
    public const int MaxFileBytes = 64 * 1024;

    private static readonly string[] Defaults = ["contrepoint.md", "agents.md", "project.md"];
    private static readonly string[] HarnessFiles = ["claude.md", "gemini.md"];
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    /// <param name="harnessFallback">Told the harness file that stands in when the workspace has no knowledge file of its own.</param>
    /// <param name="settingFiles">Extra files from the editor's settings, relative to the workspace.</param>
    public static IReadOnlyList<KnowledgeFile> Read(string? root, Action<string> log, Action<string>? harnessFallback = null, IReadOnlyList<string>? settingFiles = null)
    {
        if (string.IsNullOrEmpty(root) || !Directory.Exists(root)) return Array.Empty<KnowledgeFile>();
        string rootFull = WorkspaceFiles.Normalize(root!).TrimEnd('\\', '/');

        var configured = (settingFiles ?? Array.Empty<string>()).Where(f => !string.IsNullOrWhiteSpace(f)).Select(f => f.Trim()).Concat(ConfiguredInPackageJson(rootFull)).ToList();
        string[] rootNames = FileNames(rootFull);
        var defaults = Defaults.Select(wanted => rootNames.FirstOrDefault(n => n.Equals(wanted, StringComparison.OrdinalIgnoreCase))).OfType<string>();
        var candidates = defaults.Concat(configured).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
        var files = new List<KnowledgeFile>();
        foreach (string relative in candidates)
        {
            bool isConfigured = configured.Contains(relative);
            string resolved = WorkspaceFiles.Normalize(Path.Combine(rootFull, relative));
            if (!WorkspaceFiles.IsInside(resolved, new[] { rootFull }))
            {
                log($"[Knowledge] Traversal attempt blocked: '{relative}'");
                continue;
            }
            if (!WorkspaceFiles.IsInsideResolved(resolved, new[] { rootFull }))
            {
                log($"[Knowledge] '{relative}' is a link to a file outside the workspace; not read.");
                continue;
            }
            if (!File.Exists(resolved))
            {
                if (isConfigured) log(Directory.Exists(resolved) ? $"[Knowledge] Configured path is a directory, not a file: '{relative}'" : $"[Knowledge] Configured file not found: '{relative}' in '{rootFull}'");
                continue;
            }
            try
            {
                files.Add(ReadFile(resolved, relative, log));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                log($"[Knowledge] Failed to read '{relative}': {ex.Message}");
            }
        }

        if (files.Count == 0 && Harness(rootNames) is { } harness)
        {
            // The workspace boundary (WorkspaceFiles.IsInsideResolved), as for the files above: a link to a file outside
            // the workspace is not read into the prompt.
            if (!WorkspaceFiles.IsInsideResolved(Path.Combine(rootFull, harness), new[] { rootFull }))
            {
                log($"[Knowledge] '{harness}' is a link to a file outside the workspace; not read.");
                return files;
            }
            try
            {
                files.Add(ReadFile(Path.Combine(rootFull, harness), harness, log));
                log($"[Knowledge] No CONTREPOINT.md, AGENTS.md or PROJECT.md: using '{harness}', written for an agent harness.");
                harnessFallback?.Invoke(harness);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                log($"[Knowledge] Failed to read '{harness}': {ex.Message}");
            }
        }
        return files;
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

    internal static KnowledgeFile ReadFile(string path, string relative, Action<string> log)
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
