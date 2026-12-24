using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using WonderBuild.Hands.Host.Editor;

namespace WonderBuild.Hands.Host.Workspace;

/// <summary>
/// What the user answered, per workspace, to the questions the host asks in the editor (VS Code Hands keeps the same
/// answers in its workspaceState).
/// </summary>
/// <param name="UseRepositoryKnowledge">The folder is part of a larger repository: the knowledge files at its root are sent too.</param>
/// <param name="RepositoryWarningOff">The folder is part of a larger repository: the user asked not to be told again.</param>
/// <param name="HarnessNoticeDismissed">The user asked not to be told again that a harness file stands in for CONTREPOINT.md.</param>
public sealed record WorkspaceChoices(bool UseRepositoryKnowledge = false, bool RepositoryWarningOff = false, bool HarnessNoticeDismissed = false)
{
    /// <summary>
    /// The core knowledge files listed in the app's settings, relative to the workspace. Only read here: the settings
    /// write them, and saving the answers leaves them as they are.
    /// </summary>
    public IReadOnlyList<string> CoreKnowledgeFiles { get; init; } = Array.Empty<string>();

    public static WorkspaceChoices None { get; } = new();
}

/// <summary>Where the answers are kept: the app's per-workspace record. Keyed by the workspace folder as the app sees it.</summary>
public interface IWorkspaceChoiceStore
{
    Task<WorkspaceChoices> LoadAsync(string workspaceRoot, CancellationToken cancellationToken);

    Task SaveAsync(string workspaceRoot, WorkspaceChoices choices, CancellationToken cancellationToken);
}

/// <summary>Answers kept only while the process runs: when nothing else keeps them (a host without an app store, tests).</summary>
public sealed class InMemoryWorkspaceChoiceStore : IWorkspaceChoiceStore
{
    private readonly ConcurrentDictionary<string, WorkspaceChoices> _choices = new(StringComparer.OrdinalIgnoreCase);

    public Task<WorkspaceChoices> LoadAsync(string workspaceRoot, CancellationToken cancellationToken) =>
        Task.FromResult(_choices.TryGetValue(Key(workspaceRoot), out var choices) ? choices : WorkspaceChoices.None);

    public Task SaveAsync(string workspaceRoot, WorkspaceChoices choices, CancellationToken cancellationToken)
    {
        _choices[Key(workspaceRoot)] = choices;
        return Task.CompletedTask;
    }

    private static string Key(string root) => root.Replace('\\', '/').TrimEnd('/');
}

/// <summary>Asks the user in the editor: a choice among options where the plugin offers one, else a confirm.</summary>
public static class EditorQuestions
{
    /// <summary>
    /// The index of the option chosen, or null when the user closed the question. When the editor cannot offer a choice
    /// (<paramref name="canChoose"/> false, or no <see cref="IEditorChoice"/>) its confirm asks for the first option only,
    /// declined with <paramref name="declineLabel"/>: confirmed is 0, anything else null (a dismissal and a decline cannot
    /// be told apart there, so nothing is remembered from it).
    /// </summary>
    public static async Task<int?> AskAsync(IEditorHost editor, bool canChoose, string question, IReadOnlyList<string> options, string declineLabel, CancellationToken ct)
    {
        if (canChoose && editor is IEditorChoice choice)
        {
            int? chosen = await choice.ChooseAsync(question, options, ct).ConfigureAwait(false);
            return chosen is { } i && i >= 0 && i < options.Count ? i : null;
        }
        return await editor.ConfirmAsync(question, options[0], declineLabel, ct).ConfigureAwait(false) ? 0 : null;
    }
}
