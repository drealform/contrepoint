using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WonderBuild.Hands.Host.Editor;

namespace WonderBuild.Hands.Host.Workspace;

/// <summary>
/// A workspace folder that is part of a larger git repository (docs/manual.md, "You open a subfolder"), as VS Code Hands
/// handles it (repoContext.ts). Contrepoint sees only the folder; the user is told once, and can opt in to the knowledge
/// files at the repository root. Nothing outside the folder is read before that opt-in, and after it only those files.
/// The answer is kept per workspace by <see cref="IWorkspaceChoiceStore"/> (the app's workspace record).
/// </summary>
public sealed class RepositoryContext
{
    public const string UseChoice = "Use repository knowledge files";
    public const string OpenChoice = "Open repository root";
    public const string OffChoice = "Don't show again";
    public const string NotNow = "Not now";

    private readonly IEditorHost _editor;
    private readonly Func<IWorkspaceChoiceStore> _store;
    private readonly Action<string> _log;
    private readonly GitFileList.GitRunner _git;
    private readonly bool _canChoose;
    private readonly object _gate = new();
    private Task<(string Folder, EnclosingRepository? Repository)>? _detection;
    private int _warned;

    /// <param name="store">The store at the time of asking (the app sets it once the session runs).</param>
    /// <param name="canChoose">The editor offers a choice among options (else a confirm asks for the opt-in only).</param>
    /// <param name="git">Runs git (tests pass their own); git on the PATH by default.</param>
    public RepositoryContext(IEditorHost editor, Func<IWorkspaceChoiceStore> store, Action<string> log, bool canChoose = true, GitFileList.GitRunner? git = null)
    {
        _editor = editor;
        _store = store;
        _log = log;
        _git = git ?? GitFileList.RunGit;
        _canChoose = canChoose;
    }

    /// <summary>
    /// The app connected: the first time, git is asked once, and the user is asked when the folder is part of a larger
    /// repository and has not answered yet. Completes once the question (if any) is answered; never throws.
    /// </summary>
    public async Task OnAppConnectedAsync(CancellationToken ct)
    {
        try
        {
            var (folder, repository) = await DetectAsync(ct).ConfigureAwait(false);
            if (repository == null || Volatile.Read(ref _warned) != 0) return;
            var store = _store();
            var choices = await store.LoadAsync(folder, ct).ConfigureAwait(false);
            if (choices.RepositoryWarningOff || choices.UseRepositoryKnowledge) return;
            if (Interlocked.Exchange(ref _warned, 1) != 0) return;

            // "Open repository root" only where the editor can open a folder (VS Code's third answer).
            var opener = _editor is IEditorOpenFolder { CanOpenFolder: true } o ? o : null;
            var options = opener != null ? new[] { UseChoice, OpenChoice, OffChoice } : new[] { UseChoice, OffChoice };
            int? answer = await EditorQuestions.AskAsync(_editor, _canChoose,
                $"This folder is part of the repository '{Path.GetFileName(repository.Root.TrimEnd('\\', '/'))}'. Contrepoint sees only this folder: the repository's " +
                "knowledge files (CONTREPOINT.md, agents.md), code outside the folder that calls into it, and the rest of its " +
                "architecture are not included.",
                options, NotNow, ct).ConfigureAwait(false);
            string? chosen = answer is { } index ? options[index] : null;

            if (chosen == OpenChoice)
            {
                // Nothing is remembered: the root is a workspace of its own, with its own answers.
                bool opened = await opener!.OpenFolderAsync(repository.Root, ct).ConfigureAwait(false);
                _log(opened ? $"Opening the repository root '{repository.Root}' in the editor." : $"The editor did not open the repository root '{repository.Root}'.");
                return;
            }

            // Read again: the user may have answered in another window of the same workspace meanwhile.
            choices = await store.LoadAsync(folder, ct).ConfigureAwait(false);
            if (chosen == UseChoice)
            {
                await store.SaveAsync(folder, choices with { UseRepositoryKnowledge = true }, ct).ConfigureAwait(false);
                _log($"Knowledge files at the repository root '{repository.Root}' are now sent with this folder's.");
            }
            else if (chosen == OffChoice)
            {
                await store.SaveAsync(folder, choices with { RepositoryWarningOff = true }, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // The session ended.
        }
        catch (Exception ex)
        {
            _log($"Repository check failed: {ex.Message}");
        }
    }

    /// <summary>
    /// The knowledge files at the repository root when the user opted in for this workspace; none otherwise. Read from
    /// the store each time, so a reset in the app applies at the next request.
    /// </summary>
    public async Task<IReadOnlyList<KnowledgeFile>> KnowledgeAsync(CancellationToken ct)
    {
        try
        {
            var (folder, repository) = await DetectAsync(ct).ConfigureAwait(false);
            if (repository == null) return Array.Empty<KnowledgeFile>();
            var choices = await _store().LoadAsync(folder, ct).ConfigureAwait(false);
            return choices.UseRepositoryKnowledge ? ReadRepositoryKnowledge(repository, _log) : Array.Empty<KnowledgeFile>();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _log($"Reading the repository's knowledge files failed: {ex.Message}");
            return Array.Empty<KnowledgeFile>();
        }
    }

    /// <summary>
    /// The folder and its repository, found once and shared; a detection that failed is forgotten, so the next call tries
    /// again. <paramref name="ct"/> gives up this caller's wait only.
    /// </summary>
    private Task<(string Folder, EnclosingRepository? Repository)> DetectAsync(CancellationToken ct)
    {
        Task<(string Folder, EnclosingRepository? Repository)> detection;
        lock (_gate)
        {
            if (_detection != null)
            {
                detection = _detection;
            }
            else
            {
                var started = Task.Run(async () =>
                {
                    var workspace = await _editor.GetWorkspaceAsync(CancellationToken.None).ConfigureAwait(false);
                    string? folder = workspace.Roots.FirstOrDefault();
                    if (string.IsNullOrEmpty(folder)) return ("", (EnclosingRepository?)null);
                    var repository = FindEnclosingRepository(folder!, _git);
                    if (repository != null) _log($"This folder is part of the repository at '{repository.Root}'; Contrepoint sees only the folder.");
                    return (folder!, repository);
                }, CancellationToken.None);
                _detection = detection = started;
                _ = started.ContinueWith(t =>
                {
                    lock (_gate)
                    {
                        if (ReferenceEquals(_detection, t)) _detection = null;
                    }
                }, CancellationToken.None, TaskContinuationOptions.NotOnRanToCompletion | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            }
        }
        return detection.WaitAsync(ct);
    }

    /// <summary>
    /// The root of the git repository <paramref name="folder"/> is part of, when that root is above the folder; else null
    /// (no git, no repository, or the folder is the root). Git finds the root itself; nothing outside the folder is read.
    /// </summary>
    public static EnclosingRepository? FindEnclosingRepository(string folder, GitFileList.GitRunner git)
    {
        // The folder's own path inside the repository ("a/b/"): empty at the root. Git names the root by its real path,
        // and the folder may be spelled otherwise (a Windows short name, a link), so the root is found by walking up as
        // many levels from the folder as spelled; when the folder is itself a link into the repository, walking up leaves
        // the repository, and git's own spelling of the root is used instead.
        string? output = git("rev-parse --show-toplevel --show-prefix", folder);
        if (output == null) return null;
        var lines = output.Split('\n').Select(l => l.TrimEnd('\r')).ToList();
        string top = lines.Count > 0 ? lines[0].Trim() : "";
        string prefix = lines.Count > 1 ? lines[1].Trim().Trim('/') : "";
        if (top.Length == 0 || prefix.Length == 0) return null;

        int levels = prefix.Split('/').Count(s => s.Length > 0);
        string candidate = folder.TrimEnd('\\', '/');
        for (int i = 0; i < levels && candidate.Length > 0; i++) candidate = Path.GetDirectoryName(candidate) ?? "";
        if (candidate.Length > 0 && (Directory.Exists(Path.Combine(candidate, ".git")) || File.Exists(Path.Combine(candidate, ".git"))))
        {
            return new EnclosingRepository(candidate, levels);
        }
        string gitTop = top.Replace('/', Path.DirectorySeparatorChar);
        return Directory.Exists(gitTop) ? new EnclosingRepository(gitTop, levels) : null;
    }

    /// <summary>
    /// The knowledge files at the repository root, by the folder's own rule: CONTREPOINT.md, AGENTS.md and PROJECT.md,
    /// else the first agent-harness file. Labelled by their path from the folder (e.g. <c>../../agents.md</c>). Nothing
    /// else at the root, and no folder between it and the workspace folder, is read.
    /// </summary>
    public static IReadOnlyList<KnowledgeFile> ReadRepositoryKnowledge(EnclosingRepository repository, Action<string> log)
    {
        string[] names;
        try
        {
            names = Directory.GetFiles(repository.Root).Select(Path.GetFileName).ToArray()!;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return Array.Empty<KnowledgeFile>();
        }

        string up = string.Concat(Enumerable.Repeat("../", repository.Depth));
        KnowledgeFile? Read(string wanted)
        {
            string? name = names.FirstOrDefault(n => n.Equals(wanted, StringComparison.OrdinalIgnoreCase));
            if (name == null) return null;
            try
            {
                return WorkspaceKnowledge.ReadFile(Path.Combine(repository.Root, name), up + name, log);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }

        var own = new[] { "contrepoint.md", "agents.md", "project.md" }.Select(Read).OfType<KnowledgeFile>().ToList();
        if (own.Count > 0) return own;
        foreach (string harness in new[] { "claude.md", "gemini.md" })
        {
            if (Read(harness) is { } file) return new[] { file };
        }
        return Array.Empty<KnowledgeFile>();
    }
}

/// <summary>The git repository a workspace folder is part of: its root, and how many folders the workspace folder is below it.</summary>
public sealed record EnclosingRepository(string Root, int Depth);
