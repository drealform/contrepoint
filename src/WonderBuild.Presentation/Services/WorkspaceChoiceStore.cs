using System;
using System.Threading;
using System.Threading.Tasks;
using WonderBuild.Core.History;
using WonderBuild.Core.Ipc;
using WonderBuild.Hands.Host.Workspace;

namespace WonderBuild.Presentation.Services;

/// <summary>
/// Keeps what the user answered to the in-app Hands host's questions (repository subfolder, harness knowledge notice) in
/// the workspace's own record, next to its exclusions and scopes. Keyed as the app keys the workspace: its folder.
/// </summary>
public sealed class WorkspaceChoiceStore : IWorkspaceChoiceStore
{
    private readonly IWorkspaceExclusionRepository _repository;

    public WorkspaceChoiceStore(IWorkspaceExclusionRepository repository)
    {
        _repository = repository ?? throw new ArgumentNullException(nameof(repository));
    }

    public async Task<WorkspaceChoices> LoadAsync(string workspaceRoot, CancellationToken cancellationToken)
    {
        if (WorkspaceInfoPayload.ComputeWorkspaceKey(workspaceRoot) is not { } key) return WorkspaceChoices.None;
        var record = await _repository.GetExclusionsAsync(key, workspaceRoot, cancellationToken).ConfigureAwait(false);
        return new WorkspaceChoices(record.UseRepositoryKnowledge, record.RepositoryWarningOff, record.HarnessKnowledgeNoticeDismissed)
        {
            CoreKnowledgeFiles = record.CoreKnowledgeFiles is { Count: > 0 } files ? files : Array.Empty<string>(),
        };
    }

    public async Task SaveAsync(string workspaceRoot, WorkspaceChoices choices, CancellationToken cancellationToken)
    {
        if (WorkspaceInfoPayload.ComputeWorkspaceKey(workspaceRoot) is not { } key) return;
        // One writer of the record at a time (the Workspace settings save their fields into the same record).
        await _repository.UpdateExclusionsAsync(key, workspaceRoot, record => record with
        {
            UseRepositoryKnowledge = choices.UseRepositoryKnowledge,
            RepositoryWarningOff = choices.RepositoryWarningOff,
            HarnessKnowledgeNoticeDismissed = choices.HarnessNoticeDismissed,
            UpdatedAtUtc = DateTime.UtcNow,
        }, cancellationToken).ConfigureAwait(false);
    }
}
