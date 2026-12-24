using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WonderBuild.Hands.Host.Editor;

namespace WonderBuild.Hands.Host.Workspace;

/// <summary>
/// The workspace rules VS Code Hands runs per window, for one editor session of the in-app host: the language-index
/// check (<see cref="LanguageIndexWatch"/>), the repository-subfolder opt-in (<see cref="RepositoryContext"/>) and the
/// harness-knowledge notice (<see cref="HarnessKnowledgeNotice"/>). <see cref="Attach"/> hooks them into the session's
/// Hands methods; <see cref="OnAppConnected"/> runs what VS Code Hands runs when the app connects.
/// </summary>
public sealed class EditorWorkspaceRules
{
    private readonly IEditorHost _editor;
    private readonly Action<string> _log;
    private readonly CancellationToken _sessionEnd;

    private EditorWorkspaceRules(IEditorHost editor, LanguageIndexWatch languageIndex, RepositoryContext repository, HarnessKnowledgeNotice harnessNotice, Action<string> log, CancellationToken sessionEnd)
    {
        _editor = editor;
        LanguageIndex = languageIndex;
        Repository = repository;
        HarnessNotice = harnessNotice;
        _log = log;
        _sessionEnd = sessionEnd;
    }

    public LanguageIndexWatch LanguageIndex { get; }

    public RepositoryContext Repository { get; }

    public HarnessKnowledgeNotice HarnessNotice { get; }

    /// <summary>
    /// Creates the rules for a session and hooks them into <paramref name="commands"/> (disposed with it).
    /// </summary>
    /// <param name="store">The per-workspace answers at the time of asking; null keeps them for this process only.</param>
    /// <param name="defaultSolution">The editor's setting naming the solution its language server opens.</param>
    /// <param name="notify">Sends a notification on the session's Hands pipe (nothing while the app is not connected).</param>
    /// <param name="canChoose">The editor offers a choice among options (a plugin's <c>choose</c>); else questions go as a confirm.</param>
    public static EditorWorkspaceRules Attach(
        HandsCommands commands,
        IEditorHost editor,
        Func<IWorkspaceChoiceStore?> store,
        Func<string?> defaultSolution,
        Action<string, object?> notify,
        Action<string> log,
        CancellationToken sessionEnd,
        bool canChoose = true,
        LanguageIndexTiming? timing = null,
        GitFileList.GitRunner? git = null)
    {
        var fallback = new InMemoryWorkspaceChoiceStore();
        IWorkspaceChoiceStore Store() => store() ?? fallback;
        var watch = LanguageIndexWatch.For(editor, defaultSolution, status => notify(Workspace.LanguageIndex.ChangedNotification, status), log, timing);
        var rules = new EditorWorkspaceRules(editor, watch, new RepositoryContext(editor, Store, log, canChoose, git), new HarnessKnowledgeNotice(editor, Store, log, canChoose), log, sessionEnd);

        commands.LanguageIndex = watch;
        commands.RepositoryKnowledge = rules.Repository.KnowledgeAsync;
        commands.HarnessKnowledgeUsed = rules.OnHarnessKnowledgeUsed;
        // Read from the store each time: a list changed in the app applies at the next request.
        commands.CoreKnowledgeFiles = async (root, ct) =>
        {
            try
            {
                return (await Store().LoadAsync(root, ct).ConfigureAwait(false)).CoreKnowledgeFiles;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                log($"Reading the list of core knowledge files failed: {ex.Message}");
                return Array.Empty<string>();
            }
        };
        return rules;
    }

    /// <summary>The app connected: the index check starts (or its last status is sent again), and the repository question is asked once.</summary>
    public void OnAppConnected()
    {
        LanguageIndex.Start();
        LanguageIndex.PushNow();
        _ = Repository.OnAppConnectedAsync(_sessionEnd);
    }

    private void OnHarnessKnowledgeUsed(string fileName) => _ = ShowHarnessNoticeAsync(fileName);

    private async Task ShowHarnessNoticeAsync(string fileName)
    {
        try
        {
            var workspace = await _editor.GetWorkspaceAsync(_sessionEnd).ConfigureAwait(false);
            if (workspace.Roots.FirstOrDefault() is { Length: > 0 } root) await HarnessNotice.ShowAsync(fileName, root, _sessionEnd).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            if (!_sessionEnd.IsCancellationRequested) _log($"[Knowledge] The harness knowledge notice failed: {ex.Message}");
        }
    }
}
