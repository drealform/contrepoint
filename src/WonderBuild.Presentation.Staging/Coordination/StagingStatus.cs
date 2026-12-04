#nullable enable
namespace WonderBuild.Presentation.Staging.Coordination;

/// <summary>Staging's status line: each message goes to the status bar listeners and the diagnostics log.</summary>
public sealed class StagingStatus
{
    private readonly IDiagnosticsLogSink? _log;

    public StagingStatus(IDiagnosticsLogSink? log) => _log = log;

    public event Action<string>? Reported;

    /// <summary>The last message reported, shown again when its task is shown again.</summary>
    public string? Last => _last;
    private volatile string? _last;

    /// <summary>"[HH:mm:ss] message".</summary>
    public void Report(string message) => Publish($"[{DateTime.Now:HH:mm:ss}] {message}");

    /// <summary>"[HH:mm:ss.fff] [LEVEL] message", for warnings and errors.</summary>
    public void Report(string level, string message) => Publish($"[{DateTime.Now:HH:mm:ss.fff}] [{level}] {message}");

    private void Publish(string status)
    {
        _last = status;
        Reported?.Invoke(status);
        _log?.AppendLog(status);
    }
}
