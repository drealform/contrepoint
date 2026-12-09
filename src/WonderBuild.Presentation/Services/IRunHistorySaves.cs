namespace WonderBuild.Presentation.Services;

/// <summary>
/// A run's start and end each reach its history record a step later: the pipeline reports the run started, then its
/// record is created (and, for the shown run, its tab); it reports the run finished, then its graph, log and context
/// are written. <see cref="TaskSnapshotCoordinator"/> implements it.
/// </summary>
public interface IRunHistorySaves
{
    /// <summary>
    /// Completes once started run <paramref name="runId"/> has its history record (or creating it failed and was
    /// logged). Completed already for a run whose record is done, or that has not started.
    /// </summary>
    Task WhenRunStartedAsync(Guid runId);

    /// <summary>
    /// Completes once finished run <paramref name="runId"/> is written to history (or its write failed and was logged).
    /// Completed already for a run whose write is done, or that has not finished.
    /// </summary>
    Task WhenRunSavedAsync(Guid runId);
}
