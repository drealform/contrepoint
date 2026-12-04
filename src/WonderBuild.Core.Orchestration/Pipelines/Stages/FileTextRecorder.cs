using System;
using System.Collections.Generic;
using WonderBuild.Core.Ipc;
using WonderBuild.Core.Models;
using WonderBuild.Core.Orchestration.Pipelines.Phases;
using WonderBuild.Core.Orchestration.Pipelines.Phases.Synthesis;

namespace WonderBuild.Core.Orchestration.Pipelines.Stages;

/// <summary>
/// The full text of every file a run read through the editor, by path. The first read wins: the change set is generated
/// from what the model saw first, so a later read (after the user kept editing) never replaces it.
/// </summary>
internal sealed class FileTextRecorder
{
    private readonly Dictionary<string, (string FilePath, string Text)> _texts = new(StringComparer.OrdinalIgnoreCase);

    public void Record(string filePath, string text)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ArgumentNullException.ThrowIfNull(text);
        _texts.TryAdd(Key(filePath), (filePath, text));
    }

    public void RecordAll(IEnumerable<(string FilePath, string Content)> files)
    {
        ArgumentNullException.ThrowIfNull(files);
        foreach (var (filePath, content) in files) Record(filePath, content);
    }

    /// <summary>
    /// A file-level change baseline for each distinct target file the run read; a target path is matched as the symbol map
    /// resolves it, else by <see cref="WorkspaceHydrationPhase.IsSameFile"/>. Files never read get none.
    /// </summary>
    public IReadOnlyList<FileBaseline> BaselinesFor(IEnumerable<string> targetPaths, WorkspaceSymbolMapPayload? symbolMap)
    {
        ArgumentNullException.ThrowIfNull(targetPaths);
        var baselines = new List<FileBaseline>();
        var added = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var targetPath in targetPaths)
        {
            if (string.IsNullOrWhiteSpace(targetPath) || Match(targetPath, symbolMap) is not { } entry) continue;
            if (added.Add(Key(entry.FilePath))) baselines.Add(new FileBaseline(entry.FilePath, entry.Text));
        }
        return baselines;
    }

    private (string FilePath, string Text)? Match(string targetPath, WorkspaceSymbolMapPayload? symbolMap)
    {
        if (ChangeSetSoftValidator.ResolveOutlinePath(targetPath, symbolMap) is { } resolved
            && _texts.TryGetValue(Key(resolved), out var byOutline))
        {
            return byOutline;
        }

        foreach (var entry in _texts.Values)
        {
            if (WorkspaceHydrationPhase.IsSameFile(targetPath, entry.FilePath)) return entry;
        }
        return null;
    }

    private static string Key(string filePath) => filePath.Replace('\\', '/').Trim();
}
