namespace WonderBuild.Presentation.Abstractions;

public interface IDiagnosticsLogSink
{
    void AppendLog(string message);
}
