using Microsoft.Extensions.DependencyInjection;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.Services;
using WonderBuild.Presentation.ViewModels.Components;

namespace WonderBuild.Presentation.Tests.Services;

/// <summary>A run started while the session is being switched waits until the switch ends; it never starts during one.</summary>
public sealed class SessionSwitchStateTests
{
    [Fact]
    public async Task Idle_completes_once_the_last_overlapping_switch_ends()
    {
        var state = new SessionSwitchState();
        Assert.True(state.WhenIdleAsync().IsCompleted);

        var first = state.Begin();
        var second = state.Begin();
        var idle = state.WhenIdleAsync();
        Assert.True(state.IsSwitching);

        first.Dispose();
        first.Dispose(); // a scope ends once
        Assert.False(idle.IsCompleted);

        second.Dispose();
        await idle.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(state.IsSwitching);
    }

    [Fact]
    public void The_gates_session_switch_is_seen_by_the_run_path()
    {
        var services = PresentationHost.Create();
        var gate = (SessionInteractionGate)services.GetRequiredService<ISessionInteractionGate>();
        var state = services.GetRequiredService<SessionSwitchState>();

        gate.SetExecutingSwitch(true);
        Assert.True(state.IsSwitching);

        gate.SetExecutingSwitch(false);
        Assert.False(state.IsSwitching);
    }

    [Fact]
    public async Task A_run_sent_during_a_session_switch_waits_visibly_and_Stop_ends_the_wait()
    {
        var services = PresentationHost.Create();
        var pipeline = services.GetRequiredService<PromptPipelineCoordinator>();
        var prompt = services.GetRequiredService<PromptExecutionViewModel>();
        var state = services.GetRequiredService<SessionSwitchState>();
        var statuses = new List<string>();
        pipeline.StatusUpdated += statuses.Add;

        // The switch is never ended here: the run would then start for real, which this test does not need.
        state.Begin();
        var run = pipeline.ExecuteAsync("Add a test");

        await Eventually.WaitAsync(() => pipeline.IsWaitingForSessionSwitch);
        Assert.False(run.IsCompleted);
        Assert.False(pipeline.IsGenerating);
        Assert.True(pipeline.IsWaitingForSessionSwitch);
        Assert.Contains(statuses, s => s.StartsWith("Waiting for the session switch", StringComparison.Ordinal));
        prompt.UserPrompt = "Another";
        Assert.False(prompt.CanSendPrompt);
        Assert.True(prompt.CanCancelGeneration);

        // A second run is refused while one waits, not queued behind it.
        await pipeline.ExecuteAsync("Again").WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Contains(statuses, s => s.StartsWith("A run is already waiting", StringComparison.Ordinal));

        prompt.CancelGenerationCommand.Execute(null);
        await run.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(pipeline.IsWaitingForSessionSwitch);
        Assert.False(pipeline.IsGenerating);
        Assert.False(pipeline.HasExecutedPrompt);
        Assert.True(prompt.CanSendPrompt);
    }

    [Fact]
    public async Task A_switch_that_outlasts_the_limit_refuses_the_run_instead_of_starting_it()
    {
        var services = PresentationHost.Create();
        var pipeline = services.GetRequiredService<PromptPipelineCoordinator>();
        var state = services.GetRequiredService<SessionSwitchState>();
        var statuses = new List<string>();
        pipeline.StatusUpdated += statuses.Add;
        pipeline.SessionSwitchLimit = TimeSpan.FromMilliseconds(100);

        state.Begin();
        await pipeline.ExecuteAsync("Add a test").WaitAsync(TimeSpan.FromSeconds(5));

        Assert.False(pipeline.IsGenerating);
        Assert.False(pipeline.HasExecutedPrompt);
        Assert.False(pipeline.IsWaitingForSessionSwitch);
        Assert.Contains(statuses, s => s.StartsWith("Error: The session switch did not finish", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_send_refused_during_a_session_switch_gives_back_its_attachments_and_draft()
    {
        var store = new InMemoryPromptDraftStore();
        var services = PresentationHost.Create(s => s.AddSingleton<IPromptDraftStore>(store));
        var pipeline = services.GetRequiredService<PromptPipelineCoordinator>();
        var prompt = services.GetRequiredService<PromptExecutionViewModel>();
        var state = services.GetRequiredService<SessionSwitchState>();
        pipeline.SessionSwitchLimit = TimeSpan.FromMilliseconds(100);

        prompt.UserPrompt = "Add a test";
        prompt.AttachmentTray.AddAttachment(WonderBuild.Core.Models.PromptAttachment.FromBytes("notes.txt", "text/plain", "hello"u8.ToArray()));
        state.Begin();

        await prompt.ExecuteSendPromptAsync().WaitAsync(TimeSpan.FromSeconds(5));

        Assert.False(pipeline.HasExecutedPrompt);
        Assert.Equal("Add a test", prompt.UserPrompt);
        Assert.Equal("Add a test", store.Draft);
        Assert.True(prompt.IsPromptDirty);
        Assert.Equal("notes.txt", Assert.Single(prompt.AttachmentTray.Items).FileName);
        Assert.True(prompt.CanSendPrompt);
    }
}
