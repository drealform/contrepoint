using Microsoft.Extensions.DependencyInjection;
using WonderBuild.Core.Telemetry;
using WonderBuild.Presentation.ViewModels.Components;

namespace WonderBuild.Presentation.Tests;

[Collection("SystemHealthTelemetryTests")] // records into the process-wide telemetry store
public sealed class DiagnosticConsoleViewModelTests
{
    [Fact]
    public void SetLog_UpdatesLogAndDisplayedTextInSingleBatch()
    {
        using var diagnostics = PresentationHost.Create().GetRequiredService<DiagnosticConsoleViewModel>();

        diagnostics.SetLog("Line 1\nLine 2\nLine 3");

        Assert.Contains("Line 1", diagnostics.DiagnosticsLog);
        Assert.Contains("Line 2", diagnostics.DiagnosticsLog);
        Assert.Contains("Line 3", diagnostics.DiagnosticsLog);
        Assert.Contains("Line 1", diagnostics.DisplayedDiagnosticsText);

        diagnostics.SetLog(null);
        Assert.Empty(diagnostics.DiagnosticsLog);
        Assert.Empty(diagnostics.DisplayedDiagnosticsText);
    }

    [Fact]
    public void GetTaskLog_ReturnsOnlyLinesAfterTheMark()
    {
        using var diagnostics = PresentationHost.Create().GetRequiredService<DiagnosticConsoleViewModel>();

        diagnostics.AppendLog("previous task");
        diagnostics.MarkTaskLogStart();
        diagnostics.AppendLog("this task");

        Assert.DoesNotContain("previous task", diagnostics.GetTaskLog());
        Assert.Contains("this task", diagnostics.GetTaskLog());
        Assert.Contains("previous task", diagnostics.DiagnosticsLog);
    }

    [Fact]
    public void GetTaskLog_ReturnsWholeConsole_WhenReplacedAfterTheMark()
    {
        using var diagnostics = PresentationHost.Create().GetRequiredService<DiagnosticConsoleViewModel>();

        diagnostics.AppendLog("before");
        diagnostics.MarkTaskLogStart();
        diagnostics.SetLog("restored\n");
        diagnostics.AppendLog("after");

        Assert.Contains("restored", diagnostics.GetTaskLog());
        Assert.Contains("after", diagnostics.GetTaskLog());
    }

    [Fact]
    public void AppendLog_BoundsPreviewAndPreservesTheFullTaskLogAndCopy()
    {
        var clipboard = new DummyClipboardService();
        using var diagnostics = new DiagnosticConsoleViewModel(new ImmediateUiDispatcher(), clipboard);
        var firstLine = "first " + new string('x', 40_000);
        diagnostics.MarkTaskLogStart();
        diagnostics.AppendLog(firstLine);
        diagnostics.AppendLog("last");

        var fullLog = firstLine + Environment.NewLine + "last" + Environment.NewLine;
        Assert.DoesNotContain("first", diagnostics.DisplayedDiagnosticsText);
        Assert.EndsWith("last" + Environment.NewLine, diagnostics.DisplayedDiagnosticsText);
        Assert.True(diagnostics.DisplayedDiagnosticsText.Length < 34_000);
        Assert.Equal(fullLog, diagnostics.GetTaskLog());

        diagnostics.CopyDiagnosticsLogCommand.Execute(null);
        Assert.Equal(fullLog, clipboard.LastCopiedText);
    }

    [Fact]
    public void Spool_PreservesPreviouslyBufferedTextAndTaskOffsets()
    {
        using var diagnostics = new DiagnosticConsoleViewModel(new ImmediateUiDispatcher(), new DummyClipboardService());
        const string beforeTask = "before the task";
        var first = new string('x', 20_000);
        var second = new string('y', 20_000) + "🚀";
        var newline = Environment.NewLine;

        diagnostics.AppendLog(beforeTask);
        diagnostics.MarkTaskLogStart();
        diagnostics.AppendLog(first);
        diagnostics.AppendLog(second);

        var taskLog = first + newline + second + newline;
        Assert.Equal(beforeTask + newline + taskLog, diagnostics.DiagnosticsLog);
        Assert.Equal(taskLog, diagnostics.GetTaskLog());
        Assert.Equal(taskLog[^12..], diagnostics.GetTaskLogTail(12, out bool truncated));
        Assert.True(truncated);

        diagnostics.SetLog("replacement");
        Assert.Equal("replacement", diagnostics.GetTaskLog());
    }

    [Fact]
    public void RestoreLog_ShowsOnlyTheTailAndKeepsNewTaskCaptureSeparate()
    {
        using var diagnostics = new DiagnosticConsoleViewModel(new ImmediateUiDispatcher(), new DummyClipboardService());
        var lines = new[] { "first " + new string('x', 40_000), "last restored", string.Empty };
        diagnostics.RestoreLog(lines);

        Assert.DoesNotContain("first", diagnostics.DisplayedDiagnosticsText);
        Assert.EndsWith("last restored" + Environment.NewLine, diagnostics.DisplayedDiagnosticsText);
        Assert.Equal(string.Join(Environment.NewLine, lines), diagnostics.GetTaskLog());

        diagnostics.MarkTaskLogStart();
        diagnostics.AppendLog("new task");
        Assert.EndsWith("last restored" + Environment.NewLine + "new task" + Environment.NewLine, diagnostics.DisplayedDiagnosticsText);
        Assert.Equal("new task" + Environment.NewLine, diagnostics.GetTaskLog());
    }

    [Fact]
    public void AppendLog_KeepsLinesAtOnce_AndRefreshesTheShownTextOncePerBurst()
    {
        var dispatcher = new QueuedUiDispatcher();
        using var diagnostics = new DiagnosticConsoleViewModel(dispatcher, new DummyClipboardService());

        diagnostics.AppendLog("one");
        diagnostics.AppendLog("two");
        diagnostics.AppendLog("three");

        Assert.Contains("three", diagnostics.DiagnosticsLog);
        Assert.Empty(diagnostics.DisplayedDiagnosticsText);
        Assert.Single(dispatcher.Queued);

        dispatcher.RunQueued();
        Assert.Contains("one", diagnostics.DisplayedDiagnosticsText);
        Assert.Contains("three", diagnostics.DisplayedDiagnosticsText);

        diagnostics.AppendLog("four");
        Assert.Single(dispatcher.Queued);
        dispatcher.RunQueued();
        Assert.Contains("four", diagnostics.DisplayedDiagnosticsText);
    }

    /// <summary>Holds InvokeAsync work until the test runs it, as the UI thread would while busy.</summary>
    private sealed class QueuedUiDispatcher : WonderBuild.Presentation.Abstractions.IUiDispatcher
    {
        public List<Action> Queued { get; } = new();

        public void RunQueued()
        {
            var work = Queued.ToArray();
            Queued.Clear();
            foreach (var action in work) action();
        }

        public void Invoke(Action action) => action();
        public T Invoke<T>(Func<T> callback) => callback();

        public Task InvokeAsync(Action action)
        {
            Queued.Add(action);
            return Task.CompletedTask;
        }

        public Task<T> InvokeAsync<T>(Func<T> callback) => Task.FromResult(callback());
    }

    [Fact]
    public void AppendsAWarning_WhenJsonIsStabilized()
    {
        using var diagnostics = PresentationHost.Create().GetRequiredService<DiagnosticConsoleViewModel>();

        SystemHealthTelemetryStore.Instance.RecordJsonStabilization("Stripped markdown code fences; Removed 1 trailing comma(s)");

        Assert.Contains("JsonStabilizer", diagnostics.DiagnosticsLog);
        Assert.Contains("Stripped markdown code fences", diagnostics.DiagnosticsLog);
    }
}
