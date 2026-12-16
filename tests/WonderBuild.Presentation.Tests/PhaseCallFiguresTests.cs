using Microsoft.Extensions.DependencyInjection;
using WonderBuild.Core.History;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Llm.PromptCache;
using WonderBuild.Presentation.Common;
using WonderBuild.Presentation.Services;
using WonderBuild.Presentation.ViewModels;
using WonderBuild.Presentation.ViewModels.Components;

namespace WonderBuild.Presentation.Tests;

/// <summary>
/// A phase of several calls (Phase 2 makes one per change or batch) shows them all in Prompt Composition, each counted
/// once although its final usage is passed on twice (by the transport, then by its phase), over the real container.
/// </summary>
[Collection("SystemHealthTelemetryTests")]
public sealed class PhaseCallFiguresTests
{
    private static PromptExecutionProgress Compose(string phase) =>
        new(string.Empty, StructuredPayload: new PromptCompositionRecord(PhaseId: phase, PhaseName: phase));

    private static PromptExecutionProgress Finished(string callId, int input, int cached, int held = 0) =>
        new(string.Empty, Usage: new TokenUsageInfo(input, 100, input + 100, cached, IsFinal: true, HeldByChatTokens: held, CallId: callId));

    [Fact]
    public async Task Each_call_of_a_phase_is_counted_once_and_the_shown_view_agrees()
    {
        var repository = new EphemeralInMemorySessionRepository();
        var services = PresentationHost.Create(s => s.AddSingleton<ISessionRepository>(repository));
        await services.GetRequiredService<SessionHistoryViewModel>().InitializeAsync();
        services.GetRequiredService<AgentConfigViewModel>().SelectedPromptType = PromptType.Ask;
        var pipeline = services.GetRequiredService<PromptExecutionViewModel>().PipelineCoordinator;
        var saves = services.GetRequiredService<IRunHistorySaves>();

        var context = pipeline.BeginExecution("A question", null, AttachmentPhases.Default);
        await saves.WhenRunStartedAsync(context.TaskId).WaitAsync(TimeSpan.FromSeconds(30));
        foreach (var progress in new[]
                 {
                     Compose("Ask"),
                     Finished("call-a", 10_000, 0),
                     Finished("call-a", 10_000, 0), // the same call passed on again by its phase
                     Compose("Ask"),
                     Finished("call-b", 10_000, 9_000, held: 9_000),
                 })
        {
            pipeline.ApplyProgress(progress, context);
        }

        var record = Assert.Single(context.Display.Compositions);
        Assert.Equal(2, record.Calls);
        Assert.Equal((20_000, 9_000, 9_000), (record.InputTokens, record.ActualCachedTokens, record.HeldByChatTokens));
        Assert.Equal("✓ Held by chat", record.CacheVerdict);

        var shown = services.GetRequiredService<DiagnosticConsoleViewModel>().Composition;
        Assert.Equal(2, Assert.Single(shown.PhaseCompositions).Calls);
        Assert.StartsWith("~", shown.ActualCachedTokens);

        context.MarkCompleted();
        pipeline.EndExecution(context);
        await saves.WhenRunSavedAsync(context.TaskId).WaitAsync(TimeSpan.FromSeconds(30));
    }
}
