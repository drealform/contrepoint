#nullable enable
using WonderBuild.Presentation.Staging.Services;

namespace WonderBuild.Presentation.Staging.Coordination;

/// <summary>Creates a task's staging session, each with its own change queue and workflow engine.</summary>
public interface ITaskStagingSessionFactory
{
    TaskStagingSession Create();
}

public sealed class TaskStagingSessionFactory : ITaskStagingSessionFactory
{
    private readonly IMutationStagingDispatcher _dispatcher;
    private readonly IDiagnosticsLogSink? _log;

    public TaskStagingSessionFactory(IMutationStagingDispatcher dispatcher, IDiagnosticsLogSink? log = null)
    {
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _log = log;
    }

    public TaskStagingSession Create()
    {
        // The engine refuses to apply while its session says so; the session is created right after it.
        TaskStagingSession? session = null;
        var baselines = new FileBaselineStore();
        var engine = new MutationWorkflowEngine(_dispatcher, _log, () => session?.ApplyBlockedReason, file => session?.ConflictHint(file), baselines);
        session = new TaskStagingSession(new MutationQueueStore(), engine, baselines);
        return session;
    }
}
