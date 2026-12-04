using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using WonderBuild.Core.Ipc;

namespace WonderBuild.Core.Orchestration.Pipelines.Phases;

/// <summary>
/// A file to be created gets one existing file of the same type from its folder (or the folder above) into context, so
/// its imports, frameworks and conventions are copied from the project instead of guessed.
/// </summary>
public static class NewFileExampleSelector
{
    public static IReadOnlyList<string> Select(
        IEnumerable<string> createdFiles,
        WorkspaceSymbolMapPayload? symbolMap,
        IReadOnlyCollection<string> contextFiles)
    {
        ArgumentNullException.ThrowIfNull(createdFiles);
        ArgumentNullException.ThrowIfNull(contextFiles);
        if (symbolMap?.Outlines is not { Count: > 0 } outlines) return Array.Empty<string>();

        var known = outlines.Where(o => !o.IsGenerated).Select(o => o.FilePath).ToList();
        var inContext = contextFiles.ToList();
        var picked = new List<string>();

        foreach (string created in createdFiles.Where(f => !string.IsNullOrWhiteSpace(f)))
        {
            string path = Normalize(created);
            string ext = Path.GetExtension(path);
            string? dir = DirectoryOf(path);

            for (int level = 0; level < 2 && !string.IsNullOrEmpty(dir); level++, dir = DirectoryOf(dir))
            {
                bool Fits(string file) => InFolder(Normalize(file), dir) && file.EndsWith(ext, StringComparison.OrdinalIgnoreCase);

                if (inContext.Concat(picked).Any(Fits)) break;

                string? example = known.Where(Fits).OrderBy(f => f, StringComparer.OrdinalIgnoreCase).FirstOrDefault();
                if (example == null) continue;

                picked.Add(example);
                break;
            }
        }

        return picked;
    }

    private static string Normalize(string path) => path.Replace('\\', '/').Trim();

    private static string? DirectoryOf(string path)
    {
        int slash = path.LastIndexOf('/');
        return slash > 0 ? path[..slash] : null;
    }

    /// <summary>Directly inside the folder; a workspace-relative folder matches an absolute path at a folder boundary.</summary>
    private static bool InFolder(string file, string folder)
    {
        string? fileDir = DirectoryOf(file);
        if (fileDir == null) return false;
        return string.Equals(fileDir, folder, StringComparison.OrdinalIgnoreCase)
               || fileDir.EndsWith("/" + folder, StringComparison.OrdinalIgnoreCase);
    }
}
