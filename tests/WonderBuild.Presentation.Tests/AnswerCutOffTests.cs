using Microsoft.Extensions.DependencyInjection;
using WonderBuild.Core.History;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Llm.PromptCache;
using WonderBuild.Presentation.Common;
using WonderBuild.Presentation.Services;
using WonderBuild.Presentation.ViewModels.Components;

namespace WonderBuild.Presentation.Tests;

/// <summary>
/// An Ask answer the model stopped at its output limit (<see cref="PromptExecutionProgress.CutAtOutputLimit"/>) says so
/// under the answer, over the real Presentation container.
/// </summary>
[Collection("SystemHealthTelemetryTests")]
public sealed class AnswerCutOffTests
{
    private sealed class Harness
    {
        public EphemeralInMemorySessionRepository Repository { get; } = new();
        public IServiceProvider Services { get; }

        public Harness()
        {
            Services = PresentationHost.Create(services => services.AddSingleton<ISessionRepository>(Repository));
        }

        public SessionHistoryViewModel History => Services.GetRequiredService<SessionHistoryViewModel>();
        public PromptPipelineCoordinator Pipeline => Services.GetRequiredService<PromptExecutionViewModel>().PipelineCoordinator;
        public AgentConfigViewModel AgentConfig => Services.GetRequiredService<AgentConfigViewModel>();

        /// <summary>Runs one prompt whose progress is <paramref name="stream"/>; returns the answer the view is left with.</summary>
        public async Task<string> RunAsync(PromptType type, params PromptExecutionProgress[] stream)
        {
            AgentConfig.SelectedPromptType = type;
            var context = Pipeline.BeginExecution("A question", null, AttachmentPhases.Default);
            var saves = Services.GetRequiredService<IRunHistorySaves>();
            await saves.WhenRunStartedAsync(context.TaskId).WaitAsync(TimeSpan.FromSeconds(30));
            foreach (var progress in stream) Pipeline.ApplyProgress(progress, context);
            context.MarkCompleted();
            Pipeline.EndExecution(context);
            await saves.WhenRunSavedAsync(context.TaskId).WaitAsync(TimeSpan.FromSeconds(30));
            return context.Display.AgentResponse ?? string.Empty;
        }
    }

    private static PromptExecutionProgress Call(string phase) =>
        new(string.Empty, StructuredPayload: new PromptCompositionRecord(PhaseId: phase, PhaseName: phase));

    [Fact]
    public async Task An_ask_answer_cut_at_the_output_limit_ends_with_the_cut_off_line()
    {
        var h = new Harness();
        await h.History.InitializeAsync();

        string answer = await h.RunAsync(
            PromptType.Ask,
            Call("Ask"),
            new PromptExecutionProgress("Half an ans", Chunk: "Half an ans"),
            new PromptExecutionProgress("Half an ans", CutAtOutputLimit: true));

        Assert.Equal("Half an ans\n\n[The answer was cut off at the model's output limit.]", answer);
        Assert.Equal(answer, h.Pipeline.AgentResponse); // what the Ask view shows
    }

    [Fact]
    public async Task A_complete_ask_answer_has_no_cut_off_line()
    {
        var h = new Harness();
        await h.History.InitializeAsync();

        string answer = await h.RunAsync(PromptType.Ask, Call("Ask"), new PromptExecutionProgress("The whole answer."));

        Assert.Equal("The whole answer.", answer);
    }

    [Fact]
    public async Task Only_the_call_that_wrote_the_answer_counts()
    {
        var h = new Harness();
        await h.History.InitializeAsync();

        // The file search before the answer was cut (and retried by its phase); the answer itself is complete.
        string answer = await h.RunAsync(
            PromptType.Ask,
            Call("Phase 0"),
            new PromptExecutionProgress(string.Empty, CutAtOutputLimit: true),
            Call("Ask"),
            new PromptExecutionProgress("The whole answer."));

        Assert.Equal("The whole answer.", answer);
    }

    [Fact]
    public async Task A_task_answer_gets_no_cut_off_line()
    {
        var h = new Harness();
        await h.History.InitializeAsync();

        // A cut plan is rejected as truncated by its own phase; the line belongs to free-text answers only.
        string answer = await h.RunAsync(
            PromptType.Task,
            Call("Phase 1"),
            new PromptExecutionProgress("Some prose.", CutAtOutputLimit: true));

        Assert.DoesNotContain(PromptPipelineCoordinator.AnswerCutOffNotice, answer);
    }
}
