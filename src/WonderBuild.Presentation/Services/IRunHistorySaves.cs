namespace WonderBuild.Presentation.Services;

/// <summary>
/// A run's end and its history record are two steps: the pipeline reports the run finished, then its graph, log and
/// context are written to its record. <see cref="TaskSnapshotCoordinator"/> implements it.
/// </summary>
public interface IRunHistorySaves
{
    /// <summary>
    /// Completes once finished run <paramref name="runId"/> is written to history (or its write failed and was logged).
    /// Completed already for a run whose write is done, or that has not finished.
    /// </summary>
    Task WhenRunSavedAsync(Guid runId);
}
