using Microsoft.Extensions.DependencyInjection;
using WonderBuild.Core.Llm;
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

    // A failure in Phase 2 once cleared the whole graph: the design and every change that already had code were gone,
    // with no card in their place. The loaded change set now stays, and the error says so.
    [Fact]
    public void A_failure_after_the_change_set_loaded_keeps_the_change_set_and_its_generated_code()
    {
        var sp = CreateServiceProvider();
        sp.GetRequiredService<AgentConfigViewModel>().SelectedPromptType = WonderBuild.Core.Llm.PromptType.Task;
        var vm = sp.GetRequiredService<PromptExecutionViewModel>();
        var staging = sp.GetRequiredService<IStagingAreaCoordinator>();
        var coordinator = vm.PipelineCoordinator;
        var context = coordinator.BeginExecution("Add a method", null, AttachmentPhases.Default);

        var outline = new WonderBuild.Core.Orchestration.Schemas.TaskOutlineSchema(targetChanges: new[]
        {
            new WonderBuild.Core.Orchestration.Schemas.TargetChangeItem("m1", "src/a.cs", "d", "Run", WonderBuild.Core.Models.MutationAction.ReplaceSymbol, string.Empty),
            new WonderBuild.Core.Orchestration.Schemas.TargetChangeItem("m2", "src/b.cs", "d", "Stop", WonderBuild.Core.Models.MutationAction.ReplaceSymbol, string.Empty)
        });
        coordinator.ApplyProgress(new PromptExecutionProgress(string.Empty, StructuredPayload: outline), context);
        coordinator.ApplyProgress(new PromptExecutionProgress(string.Empty,
            StructuredPayload: new WonderBuild.Core.Orchestration.Schemas.MutationCodeResult("m1", "void Run() { }", string.Empty)), context);
        Assert.True(context.HasLoadedChangeSet);

        context.RecordFailure(new InvalidOperationException("[Pipeline Fail-Fast] Phase 2 requested 1 missing file(s)."));
        coordinator.EndExecution(context);

        Assert.NotNull(staging.CurrentChangeSet);
        var changes = ((WonderBuild.Presentation.Staging.ViewModels.Graph.StagingGraph)staging.StagingGraph!).Vertices
            .OfType<WonderBuild.Presentation.Staging.ViewModels.Graph.MutationVertex>().ToList();
        Assert.Equal(2, changes.Count);
        Assert.Equal("void Run() { }", changes.Single(c => c.Id == "m1").ReplacementCode);
        Assert.All(changes, c => Assert.False(c.IsSynthesizing));
        Assert.Contains("Phase 2 requested 1 missing file(s)", vm.AgentResponse);
        Assert.Contains(WonderBuild.Presentation.Services.PromptPipelineCoordinator.ChangeSetKeptNotice, vm.AgentResponse);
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

    // The editor left on purpose (closed its folder or window): nothing is lost, but nothing runs without an editor either.
    [Theory]
    [InlineData(WonderBuild.Core.Llm.PromptType.Task)]
    [InlineData(WonderBuild.Core.Llm.PromptType.Bug)]
    [InlineData(WonderBuild.Core.Llm.PromptType.Plan)]
    public async Task AfterTheEditorLeft_TaskBugAndPlanRunsAreRefused_AndTheBarSaysNotConnected(WonderBuild.Core.Llm.PromptType type)
    {
        var sp = CreateServiceProvider();
        sp.GetRequiredService<AgentConfigViewModel>().SelectedPromptType = type;
        var sync = Assert.IsType<WonderBuild.Presentation.Services.PeripheralSyncCoordinator>(sp.GetRequiredService<IPeripheralSyncCoordinator>());
        var history = sp.GetRequiredService<SessionHistoryViewModel>();
        sync.HasEditorLeft = true;

        var vm = sp.GetRequiredService<PromptExecutionViewModel>();
        string? status = null;
        vm.StatusUpdated += s => status = s;

        Assert.False(await vm.PipelineCoordinator.ExecuteAsync("Add a method"));
        Assert.Equal($"Error: {WonderBuild.Presentation.Services.HostAttachPolicy.EditorLeftReason}", status);
        Assert.False(vm.PipelineCoordinator.IsGenerating);
        Assert.False(sync.IsConnectionLost);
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
