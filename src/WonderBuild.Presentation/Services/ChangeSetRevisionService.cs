using System;
using System.Threading.Tasks;
using WonderBuild.Core.History;
using WonderBuild.Core.Llm;
using WonderBuild.Presentation.Abstractions;

namespace WonderBuild.Presentation.Services;

/// <summary>
/// Revise on a change set: the same task runs again with the user's note after its prompt (docs/plan-feature.md,
/// "Revising a change set"). A plan's staged task runs again in its plan (<see cref="PlanCoordinator.ReviseStagedRunAsync"/>);
/// any other change set's prompt runs again as a typed Task, read from the staged run's history record.
/// </summary>
public sealed class ChangeSetRevisionService : IDisposable
{
    private readonly IStagingAreaCoordinator _staging;
    private readonly PlanCoordinator _plans;
    private readonly IStagedRunSource _stagedRun;
    private readonly ISessionRepository _history;
    private readonly ITaskPromptRunner _runner;
    private readonly IDiagnosticsLogSink? _log;

    public ChangeSetRevisionService(
        IStagingAreaCoordinator staging,
        PlanCoordinator plans,
        IStagedRunSource stagedRun,
        ISessionRepository history,
        ITaskPromptRunner runner,
        IDiagnosticsLogSink? log = null)
    {
        _staging = staging ?? throw new ArgumentNullException(nameof(staging));
        _plans = plans ?? throw new ArgumentNullException(nameof(plans));
        _stagedRun = stagedRun ?? throw new ArgumentNullException(nameof(stagedRun));
        _history = history ?? throw new ArgumentNullException(nameof(history));
        _runner = runner ?? throw new ArgumentNullException(nameof(runner));
        _log = log;
        _staging.RevisionRequested += OnRevisionRequested;
    }

    /// <summary>Revises the change set in the staging area with <paramref name="note"/>.</summary>
    public async Task ReviseAsync(string note)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(note);
        if (_stagedRun.StagedRunId is not { } run)
        {
            _log?.AppendLog("[Revise] No change set is staged; nothing to revise.");
            return;
        }

        if (await _plans.ReviseStagedRunAsync(run, note)) return;

        var record = await _history.GetTaskAsync(run);
        if (record == null || string.IsNullOrWhiteSpace(record.UserPrompt))
        {
            _log?.AppendLog("[Revise] The staged change set's prompt was not found in history; nothing was run.");
            return;
        }

        // The revision runs as the revised run's type, so a Bug fix keeps its bug prompts.
        var type = RecordedPromptType.Of(record);
        if (!PromptTypes.IsTaskLike(type))
        {
            _log?.AppendLog($"[Revise] The staged run is a {type}, not a task; it is revised as a Task.");
            type = PromptType.Task;
        }

        await _runner.RunTaskAsync(ChangeSetRevisionPrompt.Compose(record.UserPrompt, note), type, record.UseCraftStub);
    }

    private async void OnRevisionRequested(string note)
    {
        try
        {
            await ReviseAsync(note);
        }
        catch (Exception ex)
        {
            _log?.AppendLog($"[Revise] The change set could not be revised: {ex.Message}");
        }
    }

    public void Dispose() => _staging.RevisionRequested -= OnRevisionRequested;
}
