using Microsoft.Extensions.DependencyInjection;
using WonderBuild.Presentation.ViewModels;
using WonderBuild.Presentation.ViewModels.Components;

namespace WonderBuild.Presentation.Tests;

public class PromptExecutionFailFastTests
{
    private static IServiceProvider CreateServiceProvider() => PresentationHost.Create();

    [Theory]
    [InlineData("Error: LSP workspace symbol collection failed.", true)]
    [InlineData("Failed: Prompt execution halted.", true)]
    [InlineData("error: connection dropped", true)]
    [InlineData("failed to start", true)]
    [InlineData("Ready", false)]
    [InlineData("Initializing...", false)]
    [InlineData("Connected | Active: Luna", false)]
    public void MainWindowViewModel_IsStatusError_DetectsErrorPrefixes(string status, bool expectedIsError)
    {
        var sp = CreateServiceProvider();
        var vm = sp.GetRequiredService<MainWindowViewModel>();

        vm.Status = status;

        Assert.Equal(expectedIsError, vm.IsStatusError);
    }

    [Fact]
    public void PromptExecutionViewModel_TimeoutException_MarksTaskFailedAndNotCancelled()
    {
        var sp = CreateServiceProvider();
        var vm = sp.GetRequiredService<PromptExecutionViewModel>();
        vm.UserPrompt = "Analyze ASK task failures";

        string? reportedStatus = null;
        vm.StatusUpdated += msg => reportedStatus = msg;

        TaskCompletionInfo? completion = null;
        vm.TaskFinished += info => completion = info;

        var coordinator = vm.PipelineCoordinator;

        var context = coordinator.BeginExecution(vm.UserPrompt, null, AttachmentPhases.Default);
        Assert.NotNull(context);

        // Simulate internal timeout (e.g. LSP or IPC timeout) without user clicking stop
        var timeoutEx = new TimeoutException("LSP workspace symbol collection timed out after 25000ms.");
        context.RecordFailure(timeoutEx);

        // Terminate execution
        coordinator.EndExecution(context);

        // Assert fail-fast guarantees
        Assert.NotNull(completion);
        Assert.Equal(TaskRunStatus.Failed, completion!.Status);
        Assert.Contains("LSP workspace symbol collection timed out", completion.ErrorMessage);
        Assert.Contains("LSP workspace symbol collection timed out", vm.AgentResponse);
        Assert.DoesNotContain("Thinking...", vm.AgentResponse);
        Assert.NotNull(reportedStatus);
        Assert.StartsWith("Error:", reportedStatus);

        // Verify Task error also mounts an error card on Visual Staging Area & Linear Codex
        var staging = sp.GetRequiredService<IStagingAreaCoordinator>();
        var askVertex = ((WonderBuild.Presentation.Staging.ViewModels.Graph.StagingGraph)staging.StagingGraph!).Vertices
            .OfType<WonderBuild.Presentation.Staging.ViewModels.Graph.AskResponseVertex>()
            .FirstOrDefault();
        Assert.NotNull(askVertex);
        Assert.True(askVertex.IsError);
    }

    [Fact]
    public void PromptExecutionViewModel_UserRequestedCancellation_MarksTaskCancelled()
    {
        var sp = CreateServiceProvider();
        var vm = sp.GetRequiredService<PromptExecutionViewModel>();
        vm.UserPrompt = "Analyze ASK task failures";

        TaskCompletionInfo? completion = null;
        vm.TaskFinished += info => completion = info;

        var coordinator = vm.PipelineCoordinator;

        var context = coordinator.BeginExecution(vm.UserPrompt, null, AttachmentPhases.Default);
        Assert.NotNull(context);

        // Cancel via CTS (simulate user clicking Stop)
        context.Cts.Cancel();

        var cancelEx = new OperationCanceledException(context.Cts.Token);
        context.RecordFailure(cancelEx);

        coordinator.EndExecution(context);

        Assert.NotNull(completion);
        Assert.Equal(TaskRunStatus.Cancelled, completion!.Status);
    }

    // A timeout and a silent finish that leaves the response at "Thinking..." must both fail fast
    // with the same short error, shown as an error ask-response card.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PromptExecutionViewModel_AskMode_TimeoutOrSilentFinish_MountsErrorAskResponse(bool failWithTimeout)
    {
        var sp = CreateServiceProvider();
        var agentConfig = sp.GetRequiredService<AgentConfigViewModel>();
        agentConfig.SelectedPromptType = WonderBuild.Core.Llm.PromptType.Ask;

        var vm = sp.GetRequiredService<PromptExecutionViewModel>();
        vm.UserPrompt = "Explain async await in C#";

        var staging = sp.GetRequiredService<IStagingAreaCoordinator>();

        var coordinator = vm.PipelineCoordinator;

        var context = coordinator.BeginExecution(vm.UserPrompt, null, AttachmentPhases.Default);
        Assert.NotNull(context);

        if (failWithTimeout)
        {
            context.RecordFailure(new TimeoutException("The HTTP request timed out after 30000ms."));
        }
        else
        {
            // Complete without updating AgentResponse (upstream hang / silent empty finish)
            context.MarkCompleted();
        }

        coordinator.EndExecution(context);

        string expectedError = PromptStatusTextSanitizer.FormatAskErrorMessage(null);
        Assert.Equal(expectedError, vm.AgentResponse);
        Assert.DoesNotContain("Thinking...", vm.AgentResponse);

        // Verify staging graph contains error AskResponseVertex
        var askVertex = ((WonderBuild.Presentation.Staging.ViewModels.Graph.StagingGraph)staging.StagingGraph!).Vertices
            .OfType<WonderBuild.Presentation.Staging.ViewModels.Graph.AskResponseVertex>()
            .FirstOrDefault();
        Assert.NotNull(askVertex);
        Assert.True(askVertex.IsError);
        Assert.Single(askVertex.Segments);
        var textSeg = Assert.IsAssignableFrom<WonderBuild.Presentation.Abstractions.ITextResponseSegment>(askVertex.Segments[0]);
        Assert.True(textSeg.IsError);
        Assert.Equal(expectedError, textSeg.Markdown);
    }

    // After the editor connection is lost, a run that stages changes or a plan cannot start; the session bar says why.
    [Theory]
    [InlineData(WonderBuild.Core.Llm.PromptType.Task)]
    [InlineData(WonderBuild.Core.Llm.PromptType.Bug)]
    [InlineData(WonderBuild.Core.Llm.PromptType.Plan)]
    public async Task AfterALostConnection_TaskBugAndPlanRunsAreRefused_AndTheBarSaysNotConnected(WonderBuild.Core.Llm.PromptType type)
    {
        var sp = CreateServiceProvider();
        sp.GetRequiredService<AgentConfigViewModel>().SelectedPromptType = type;
        var sync = Assert.IsType<WonderBuild.Presentation.Services.PeripheralSyncCoordinator>(sp.GetRequiredService<IPeripheralSyncCoordinator>());
        var history = sp.GetRequiredService<SessionHistoryViewModel>();
        Assert.Equal("Standalone Workspace", history.WorkspaceName); // never connected yet
        sync.IsConnectionLost = true;

        var vm = sp.GetRequiredService<PromptExecutionViewModel>();
        string? status = null;
        vm.StatusUpdated += s => status = s;

        Assert.False(await vm.PipelineCoordinator.ExecuteAsync("Add a method"));
        Assert.Equal($"Error: {WonderBuild.Presentation.Services.HostAttachPolicy.NotConnectedReason}", status);
        Assert.False(vm.PipelineCoordinator.IsGenerating);
        Assert.Equal(SessionHistoryViewModel.NotConnectedLabel, history.WorkspaceName);
    }

    [Theory]
    [InlineData(null, "Agent didn't respond / timeout")]
    [InlineData("HTTP request timed out after 30s", "Agent didn't respond / timeout")]
    [InlineData("Quota exceeded 429", "Agent didn't respond (Quota exceeded)")]
    [InlineData("Service unavailable 503 overloaded", "Agent didn't respond (Service overloaded)")]
    [InlineData("Connection refused by host", "Agent didn't respond (Connection refused by host)")]
    public void FormatAskErrorMessage_ReturnsShortFormattedError(string? error, string expected)
    {
        var result = PromptStatusTextSanitizer.FormatAskErrorMessage(error);
        Assert.Equal(expected, result);
    }
}
