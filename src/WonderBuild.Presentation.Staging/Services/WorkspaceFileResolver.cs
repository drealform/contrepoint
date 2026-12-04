using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Serilog;
using WonderBuild.Core.History;
using WonderBuild.Core.Ipc;

namespace WonderBuild.Presentation.Staging.Services;

public enum FileResolutionMode
{
    /// <summary>Only the path itself or the path under the workspace root. Used when the file will be edited without review.</summary>
    Exact,

    /// <summary>Also accepts a file of the same name (preferring one whose path ends with the requested path). Used for locating, where a wrong pick is visible.</summary>
    AllowNameGuess
}

/// <summary>Resolves a planned file path (usually workspace-relative) to a file on disk, the same way for every flow.</summary>
public static class WorkspaceFileResolver
{
    /// <returns>The absolute path, or null when no file matches under the given mode.</returns>
    /// <exception cref="WorkspaceUnavailableException">A relative path cannot be resolved because the IDE could not be asked for its workspace.</exception>
    public static async Task<string?> ResolveAsync(
        string rawFilePath,
        IEditorPeripheral peripheral,
        bool isCreateFile,
        FileResolutionMode mode,
        CancellationToken ct = default,
        IWorkspaceExclusionRepository? exclusionRepo = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rawFilePath);
        ArgumentNullException.ThrowIfNull(peripheral);

        if (Path.IsPathRooted(rawFilePath))
        {
            return isCreateFile || File.Exists(rawFilePath) ? rawFilePath : null;
        }

        string? root = await GetWorkspaceRootAsync(peripheral, ct);
        if (root != null)
        {
            string candidate = Path.GetFullPath(Path.Combine(root, rawFilePath));
            if (isCreateFile || File.Exists(candidate)) return candidate;
        }

        return mode == FileResolutionMode.AllowNameGuess && !isCreateFile
            ? await GuessByNameAsync(rawFilePath, root, peripheral, exclusionRepo, ct)
            : null;
    }

    /// <summary>
    /// The open editor's file when its name matches, else the workspace file of that name whose path best matches the
    /// requested one. Files and folders the workspace excludes are never guessed.
    /// </summary>
    private static async Task<string?> GuessByNameAsync(string rawFilePath, string? root, IEditorPeripheral peripheral, IWorkspaceExclusionRepository? exclusionRepo, CancellationToken ct)
    {
        string fileName = Path.GetFileName(rawFilePath);
        if (string.IsNullOrEmpty(fileName)) return null;

        ActiveFileData? active = null;
        try
        {
            active = await peripheral.GetActiveEditorContextAsync(ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Warning(ex, "[FileResolver] Could not read the active editor while resolving '{Path}'.", rawFilePath);
        }

        if (active != null && !string.IsNullOrWhiteSpace(active.FilePath) &&
            string.Equals(Path.GetFileName(active.FilePath), fileName, StringComparison.OrdinalIgnoreCase))
        {
            return active.FilePath;
        }

        if (root == null || !Directory.Exists(root)) return null;

        var requested = Segments(rawFilePath);
        var exclusions = await LoadExclusionsAsync(exclusionRepo, root, ct);
        var matches = await WorkspaceFileScanner.FindByNameAsync(root, fileName, exclusions, ct);
        return matches
            .OrderByDescending(m => SharedTrailingSegments(Segments(m), requested))
            .ThenBy(m => m, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault();
    }

    /// <summary>The workspace's exclusion patterns, as used for its outline; none when they cannot be read.</summary>
    private static async Task<IReadOnlyList<string>?> LoadExclusionsAsync(IWorkspaceExclusionRepository? repo, string root, CancellationToken ct)
    {
        string? key = WorkspaceInfoPayload.ComputeWorkspaceKey(root);
        if (repo == null || key == null) return null;

        try
        {
            return (await repo.GetExclusionsAsync(key, root, ct)).Exclusions;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Warning(ex, "[FileResolver] Could not read the workspace exclusions; guessing without them.");
            return null;
        }
    }

    private static string[] Segments(string path) => path.Split(new[] { '/', '\\' }, StringSplitOptions.RemoveEmptyEntries);

    /// <summary>How many path segments, counting from the file name upward, two paths have in common.</summary>
    private static int SharedTrailingSegments(string[] a, string[] b)
    {
        int n = 0;
        while (n < a.Length && n < b.Length && string.Equals(a[^(n + 1)], b[^(n + 1)], StringComparison.OrdinalIgnoreCase)) n++;
        return n;
    }

    /// <summary>
    /// The workspace root, or null when the IDE answered that no workspace is open. No answer at all (the client returns
    /// null when disconnected or when the request fails) is not the same as "not in the workspace", so it throws.
    /// </summary>
    private static async Task<string?> GetWorkspaceRootAsync(IEditorPeripheral peripheral, CancellationToken ct)
    {
        WorkspaceInfoPayload? info;
        try
        {
            info = await peripheral.GetWorkspaceInfoAsync(ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Warning(ex, "[FileResolver] Could not read the workspace root.");
            throw new WorkspaceUnavailableException("The IDE could not be asked for its workspace: " + ex.Message, ex);
        }

        if (info == null)
        {
            throw new WorkspaceUnavailableException("The IDE did not answer the workspace request (disconnected or the request failed).");
        }

        return info.HasWorkspace && !string.IsNullOrEmpty(info.RootPath) ? info.RootPath : null;
    }
}
