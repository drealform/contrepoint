using WonderBuild.Core.Llm;
using WonderBuild.Core.Llm.Transport;

namespace WonderBuild.Core.Orchestration.Tests.Llm;

public sealed class LlmTransportDispatcherCancellationTests
{
    private static readonly ModelProviderConfig Gateway = new()
    {
        ProfileName = "Gateway",
        ProviderId = "gateway",
        ModelName = "gemini-4-hydrogen",
        UseStreaming = true,
        SupportsForcedToolChoice = false,
    };

    private static readonly IReadOnlyList<LlmChatMessage> Question = new[] { new LlmChatMessage(LlmRole.User, "Hello") };

    [Fact]
    public async Task DispatchWithAnAlreadyCancelledToken_StillCompletesTheProgressReader()
    {
        var stub = new GatewayStub().Then(() => GatewayStub.Stream(("chatcmpl-1", "plain")));
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var attempt = await LlmTransportDispatcher.DispatchAttemptAsync(
            stub.Adapter(), Gateway, Question, isFallback: false, reasoningEffort: null, ct: cts.Token);

        // Read without a token, as a consumer that does not observe the cancellation would.
        await Task.Run(async () =>
        {
            await foreach (var _ in attempt.ProgressReader.ReadAllAsync(CancellationToken.None)) { }
        }).WaitAsync(TimeSpan.FromSeconds(30));

        Assert.False(attempt.Succeeded);
    }
}
