using WonderBuild.Core.Llm;
using WonderBuild.Core.Llm.Transport;

namespace WonderBuild.Core.Orchestration.Tests.Llm;

/// <summary>
/// The gateway's replacement of a streamed answer whose text changed after it was streamed
/// (<c>wb_replace_ok</c> / <c>wb_replace_content</c>): the real adapter and OpenAI client read <see cref="GatewayStub"/>.
/// </summary>
public sealed class StreamReplacementTransportTests
{
    private const string Handle = "wbchat-abc123def";
    private const string Final = "swap SystemSounds.Beep.Play() for SystemSounds.Asterisk.Play(), 3. File";

    private static readonly string[] Streamed = { "swap SystemSounds.Beep.Play() for", "\n\n3. File" };

    private static readonly ModelProviderConfig Gateway = new()
    {
        ProfileName = "Gateway",
        ProviderId = "gateway",
        ModelName = "gemini-4-hydrogen",
        KeepProxyChats = true,
        SupportsForcedToolChoice = false,
        UseStreaming = true,
    };

    private static readonly IReadOnlyList<LlmChatMessage> Question = new[] { new LlmChatMessage(LlmRole.User, "Hello") };

    [Fact]
    public async Task Adapter_SendsTheField_AndReadsTheReplacementChunk()
    {
        var stub = new GatewayStub().Then(() => GatewayStub.StreamThenReplace("chatcmpl-1", Final, Streamed));

        var chunks = new List<LlmStreamChunk>();
        await foreach (var chunk in stub.Adapter().GenerateStreamWithUsageAsync(new LlmRequest(Question, ReplaceOk: true)))
        {
            chunks.Add(chunk);
        }

        Assert.True(stub.LastBody.GetProperty("wb_replace_ok").GetBoolean());
        Assert.Equal(string.Concat(Streamed), string.Concat(chunks.Select(c => c.Text)));
        Assert.Equal(Final, Assert.Single(chunks, c => c.ReplacementContent != null).ReplacementContent);
    }

    [Fact]
    public async Task Dispatcher_MakesTheReplacementTheCallsContent_AndKeepsTheHandle()
    {
        var stub = new GatewayStub().Then(() => GatewayStub.StreamThenReplace(Handle, Final, Streamed));

        var attempt = await LlmTransportDispatcher.DispatchAttemptAsync(
            stub.Adapter(), Gateway, Question, isFallback: false, reasoningEffort: null, keepChat: true);
        var progress = new List<PromptExecutionProgress>();
        await foreach (var item in attempt.ProgressReader.ReadAllAsync()) progress.Add(item);

        Assert.True(attempt.Succeeded, attempt.LastError?.Message);
        Assert.Equal(Final, attempt.Content);
        Assert.Equal(Handle, attempt.ChatHandle);
        Assert.True(stub.LastBody.GetProperty("wb_replace_ok").GetBoolean());
        var replaced = Assert.Single(progress, p => p.ReplacesContent);
        Assert.Equal(Final, replaced.ContentSnapshot);
        Assert.Null(replaced.Chunk);
        Assert.Contains("corrected by the provider's final answer", replaced.LogMessage);
        Assert.Equal(Final, progress.Last(p => !string.IsNullOrEmpty(p.ContentSnapshot)).ContentSnapshot);
    }

    [Fact]
    public void Dispatcher_AcceptsReplacement_OnlyForStreamedCallsOfProfilesThatKeepProxyChats()
    {
        Assert.True(LlmTransportDispatcher.BuildTransportRequest(Question, Gateway, null, null, null).ReplaceOk);
        Assert.False(LlmTransportDispatcher.BuildTransportRequest(Question, Gateway with { KeepProxyChats = false }, null, null, null).ReplaceOk);
        Assert.False(LlmTransportDispatcher.BuildTransportRequest(Question, Gateway with { UseStreaming = false }, null, null, null).ReplaceOk);
    }

    [Fact]
    public async Task Dispatcher_SendsNoReplaceField_WhenTheProfileDoesNotKeepProxyChats()
    {
        var stub = new GatewayStub().Then(() => GatewayStub.Stream(("chatcmpl-1", "plain")));

        var attempt = await LlmTransportDispatcher.DispatchAttemptAsync(
            stub.Adapter(), Gateway with { KeepProxyChats = false }, Question, isFallback: false, reasoningEffort: null);
        await foreach (var _ in attempt.ProgressReader.ReadAllAsync()) { }

        Assert.True(attempt.Succeeded, attempt.LastError?.Message);
        Assert.False(GatewayStub.Has(stub.LastBody, "wb_replace_ok"));
        Assert.Equal("plain", attempt.Content);
    }
}
