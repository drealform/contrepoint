using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using WonderBuild.Hands.Host.Editor;

namespace WonderBuild.Hands.Host.Workspace;

/// <summary>
/// Tells the user that an agent harness's instruction file (CLAUDE.md, GEMINI.md) is the workspace knowledge, and offers
/// to copy it to CONTREPOINT.md to tune, as VS Code Hands does (harnessKnowledgeNotice.ts). Once that file exists the
/// harness file is no longer read. The knowledge files are read every turn: the notice is shown at most once per editor
/// session, and never again once the user said so for the workspace.
/// </summary>
public sealed class HarnessKnowledgeNotice
{
    public const string CreateChoice = "Create CONTREPOINT.md";
    public const string DismissChoice = "Don't show again";
    public const string NotNow = "Not now";

    private readonly IEditorHost _editor;
    private readonly Func<IWorkspaceChoiceStore> _store;
    private readonly Action<string> _log;
    private readonly bool _canChoose;
    private int _shown;

    /// <param name="canChoose">The editor offers a choice among options (else a confirm offers the copy only).</param>
    public HarnessKnowledgeNotice(IEditorHost editor, Func<IWorkspaceChoiceStore> store, Action<string> log, bool canChoose = true)
    {
        _editor = editor;
        _store = store;
        _log = log;
        _canChoose = canChoose;
    }

    /// <summary>Shows the notice for <paramref name="fileName"/> at the root of <paramref name="rootPath"/>; never throws.</summary>
    public async Task ShowAsync(string fileName, string rootPath, CancellationToken ct)
    {
        try
        {
            // A bare file name only: the copy reads rootPath/fileName, and a path would read outside the workspace folder.
            if (fileName.Length == 0 || fileName.IndexOfAny(new[] { '/', '\\', ':' }) >= 0 || fileName != Path.GetFileName(fileName) || fileName is "." or "..")
            {
                _log($"[Knowledge] The harness notice was asked for '{fileName}', which is not a file name at the workspace root; not shown.");
                return;
            }
            if (Volatile.Read(ref _shown) != 0) return;
            var store = _store();
            if ((await store.LoadAsync(rootPath, ct).ConfigureAwait(false)).HarnessNoticeDismissed) return;
            if (Interlocked.Exchange(ref _shown, 1) != 0) return;

            int? answer = await EditorQuestions.AskAsync(_editor, _canChoose,
                $"Contrepoint is using {fileName} as workspace knowledge. It was written for an agent harness, and Contrepoint " +
                "uses only its code conventions. Tune the rules in a CONTREPOINT.md.",
                new[] { CreateChoice, DismissChoice }, NotNow, ct).ConfigureAwait(false);

            if (answer == 1)
            {
                var choices = await store.LoadAsync(rootPath, ct).ConfigureAwait(false);
                await store.SaveAsync(rootPath, choices with { HarnessNoticeDismissed = true }, ct).ConfigureAwait(false);
                return;
            }
            if (answer != 0) return;

            string target = Path.Combine(rootPath, "CONTREPOINT.md");
            try
            {
                // CreateNew never overwrites: a CONTREPOINT.md made meanwhile is opened as it is.
                using var source = File.OpenRead(Path.Combine(rootPath, fileName));
                using var copy = new FileStream(target, FileMode.CreateNew, FileAccess.Write);
                source.CopyTo(copy);
            }
            catch (IOException) when (File.Exists(target))
            {
                // It exists: opened below.
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _log($"[Knowledge] Could not create '{target}': {ex.Message}");
                return;
            }
            await _editor.ShowDocumentAsync(target, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // The session ended.
        }
        catch (Exception ex)
        {
            _log($"[Knowledge] The harness knowledge notice failed: {ex.Message}");
        }
    }
}
