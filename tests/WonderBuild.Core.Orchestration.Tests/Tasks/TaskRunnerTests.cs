using WonderBuild.Core.Configuration;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Orchestration.Tasks;

namespace WonderBuild.Core.Orchestration.Tests.Tasks;

/// <summary>
/// The runner over a real engine whose workspace outline exceeds the confirmation threshold, so each run stops at the
/// large-outline gate (or just after it) without calling a model.
/// One test changes the live settings, so the class shares the settings collection.
/// </summary>
[Collection("UserSettingsTests")]
public sealed class TaskRunnerTests
{
    private static readonly RunSettings Settings = new(
        AgentProfiles: new List<ModelProviderConfig> { new() { ProfileName = "RunProfile", ProviderId = "ollama", ModelName = "test-model" } },
        ActiveProfileName: "RunProfile",
        NarrowPhase2Outline: false,
        MutationSynthesisMode: MutationSynthesisMode.Parallel);

    private static TaskRunner CreateRunner() => new(WonderBuild.Core.Tests.Llm.LargeOutlineFixture.CreateEngine());

    private static TaskRequest Request(LargeOutlinePolicy? policy, Guid? planId = null) =>
        new(Guid.NewGuid(), "Refactor code", Settings, PromptType: PromptType.Ask, ConfirmLargeOutline: policy, PlanId: planId);

    [Fact]
    public async Task Declining_the_large_outline_ends_the_run_cancelled_with_the_reason()
    {
        int askedTokens = 0;
        var progress = new List<PromptExecutionProgress>();
        var request = Request((tokens, _, _) => { askedTokens = tokens; return Task.FromResult(false); });

        var outcome = await CreateRunner().RunAsync(request, p => { progress.Add(p); return Task.CompletedTask; });

        Assert.Equal(request.TaskId, outcome.TaskId);
        Assert.Equal(TaskRunStatus.Cancelled, outcome.Status);
        Assert.StartsWith(TaskRunner.CancelledStatusPrefix, outcome.ErrorMessage);
        Assert.True(askedTokens > WorkspaceExclusionRecord.DefaultLargeAstTokenThreshold);
        Assert.Null(outcome.FinalChangeSet);
        Assert.Empty(outcome.TouchedFiles);
        Assert.Single(progress);
    }

    [Fact]
    public async Task The_run_uses_its_own_settings_not_the_live_ones()
    {
        // With no profile in the live settings the engine would stop before the outline gate; the request's
        // RunSettings carry one, so the run reaches the gate.
        var live = UserSettingsManager.Instance.Current.AgentProfiles;
        UserSettingsManager.Instance.Current.AgentProfiles = new List<ModelProviderConfig>();
        try
        {
            bool asked = false;
            var outcome = await CreateRunner().RunAsync(Request((_, _, _) => { asked = true; return Task.FromResult(false); }));

            Assert.True(asked);
            Assert.Equal(TaskRunStatus.Cancelled, outcome.Status);
        }
        finally
        {
            UserSettingsManager.Instance.Current.AgentProfiles = live;
        }
    }

    [Fact]
    public async Task A_failure_while_handling_progress_fails_the_run_with_its_message()
    {
        var outcome = await CreateRunner().RunAsync(
            Request((_, _, _) => Task.FromResult(false)),
            _ => throw new InvalidOperationException("staging broke"));

        Assert.Equal(TaskRunStatus.Failed, outcome.Status);
        Assert.Equal("staging broke", outcome.ErrorMessage);
    }

    [Fact]
    public async Task Stopping_the_run_ends_it_cancelled_without_an_error()
    {
        using var cts = new CancellationTokenSource();
        var outcome = await CreateRunner().RunAsync(
            Request((_, _, ct) => { cts.Cancel(); ct.ThrowIfCancellationRequested(); return Task.FromResult(true); }),
            ct: cts.Token);

        Assert.Equal(TaskRunStatus.Cancelled, outcome.Status);
        Assert.Null(outcome.ErrorMessage);
    }

    [Fact]
    public async Task A_run_started_on_the_UI_thread_handles_editor_replies_off_it()
    {
        using var ui = new UiThreadContext();
        int replyThread = 0, policyThread = 0;
        var runner = new TaskRunner(WonderBuild.Core.Tests.Llm.LargeOutlineFixture.CreateEngine(beforeReply: async () =>
        {
            await Task.Delay(10);
            replyThread = Environment.CurrentManagedThreadId;
        }));
        var request = Request((_, _, _) => { policyThread = Environment.CurrentManagedThreadId; return Task.FromResult(false); });

        var outcome = await ui.RunAsync(() => runner.RunAsync(request));

        Assert.Equal(TaskRunStatus.Cancelled, outcome.Status);
        Assert.NotEqual(ui.ThreadId, replyThread);
        Assert.NotEqual(ui.ThreadId, policyThread);
    }

    [Fact]
    public async Task Runs_on_one_runner_keep_their_own_state()
    {
        var runner = CreateRunner();
        var gate = new TaskCompletionSource();

        // The first run waits at the gate until the second has finished: one runner, two runs in flight.
        var first = runner.RunAsync(Request(async (_, _, _) => { await gate.Task; return false; }));
        var second = await runner.RunAsync(Request((_, _, _) => throw new TimeoutException("outline check timed out")));
        gate.SetResult();
        var firstOutcome = await first;

        Assert.Equal(TaskRunStatus.Failed, second.Status);
        Assert.Equal("outline check timed out", second.ErrorMessage);
        Assert.Equal(TaskRunStatus.Cancelled, firstOutcome.Status);
        Assert.StartsWith(TaskRunner.CancelledStatusPrefix, firstOutcome.ErrorMessage);
    }
}
