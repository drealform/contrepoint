using System.Net;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Llm.Transport;

namespace WonderBuild.Core.Orchestration.Tests.Llm;

/// <summary>
/// The kept-chat fields on the wire (docs/ask-context-modes.md, gateway protocol): the real adapter and OpenAI client
/// send to <see cref="GatewayStub"/>, so these see the serialized body and the response ids as the gateway returns them.
/// </summary>
public sealed class KeptChatTransportTests
{
    private const string Handle = "wbchat-abc123def";

    private static readonly ModelProviderConfig Gateway = new()
    {
        ProfileName = "Gateway",
        ProviderId = "gateway",
        ModelName = "gemini-4-hydrogen",
        KeepProxyChats = true,
        SupportsForcedToolChoice = false,
    };

    private static readonly IReadOnlyList<LlmChatMessage> Question = new[] { new LlmChatMessage(LlmRole.User, "Hello") };

    [Fact]
    public async Task Adapter_SendsTheKeepField_OnlyWhenAsked()
    {
        var stub = new GatewayStub()
            .Then(() => GatewayStub.Completion("chatcmpl-1", "plain"))
            .Then(() => GatewayStub.Completion(Handle, "kept"));
        var adapter = stub.Adapter();

        var plain = await adapter.GenerateAsync(new LlmRequest(Question));
        var kept = await adapter.GenerateAsync(new LlmRequest(Question, KeepChat: true));

        Assert.False(GatewayStub.Has(stub.Bodies[0], "wb_keep_chat"));
        Assert.False(GatewayStub.Has(stub.Bodies[0], "wb_continue_chat"));
        Assert.Null(plain.ChatHandle);
        Assert.True(stub.Bodies[1].GetProperty("wb_keep_chat").GetBoolean());
        Assert.False(GatewayStub.Has(stub.Bodies[1], "wb_continue_chat"));
        Assert.Equal(Handle, kept.ChatHandle);
        Assert.Equal("kept", kept.Content);
    }

    [Fact]
    public async Task Adapter_SendsTheContinueField_AndReadsTheHandleFromTheLastStreamChunk()
    {
        // A kept chat's early chunks may carry the usual chatcmpl- id; the closing ones carry the handle.
        var stub = new GatewayStub().Then(() => GatewayStub.Stream(("chatcmpl-9", "Hel"), (Handle, "lo")));

        var chunks = new List<LlmStreamChunk>();
        await foreach (var chunk in stub.Adapter().GenerateStreamWithUsageAsync(new LlmRequest(Question, KeepChat: true, ContinueChat: Handle)))
        {
            chunks.Add(chunk);
        }

        Assert.Equal(Handle, stub.LastBody.GetProperty("wb_continue_chat").GetString());
        Assert.True(stub.LastBody.GetProperty("wb_keep_chat").GetBoolean());
        Assert.Equal("Hello", string.Concat(chunks.Select(c => c.Text)));
        Assert.Equal(Handle, chunks.Last(c => c.ChatHandle != null).ChatHandle);
        Assert.Null(chunks.First().ChatHandle);
    }

    [Fact]
    public async Task Adapter_IgnoresAWbchatId_ForARequestThatKeptNoChat()
    {
        var stub = new GatewayStub().Then(() => GatewayStub.Completion(Handle, "answer"));

        var response = await stub.Adapter().GenerateAsync(new LlmRequest(Question));

        Assert.Null(response.ChatHandle);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Dispatcher_PutsTheHandleOnTheAttemptResult(bool streaming)
    {
        var stub = new GatewayStub().Then(() => streaming
            ? GatewayStub.Stream(("chatcmpl-1", "pla"), (Handle, "n"))
            : GatewayStub.Completion(Handle, "plan"));

        var result = await DrainAsync(LlmTransportDispatcher.DispatchAttemptAsync(
            stub.Adapter(), Gateway with { UseStreaming = streaming }, Question, isFallback: false, reasoningEffort: null, keepChat: true));

        Assert.True(result.Succeeded, result.LastError?.Message);
        Assert.Equal(Handle, result.ChatHandle);
        Assert.Equal("plan", result.Content);
        Assert.True(stub.LastBody.GetProperty("wb_keep_chat").GetBoolean());
    }

    [Fact]
    public async Task Dispatcher_SendsNoGatewayFields_WhenTheProfileDoesNotKeepProxyChats()
    {
        var stub = new GatewayStub().Then(() => GatewayStub.Completion("chatcmpl-1", "plan"));

        var result = await DrainAsync(LlmTransportDispatcher.DispatchAttemptAsync(
            stub.Adapter(), Gateway with { KeepProxyChats = false, UseStreaming = false }, Question, isFallback: false, reasoningEffort: null, keepChat: true));

        Assert.True(result.Succeeded, result.LastError?.Message);
        Assert.False(GatewayStub.Has(stub.LastBody, "wb_keep_chat"));
        Assert.Null(result.ChatHandle);
    }

    [Fact]
    public void ContinuedChat_SendsNoToolManifest_AndNeedsAProfileThatKeepsProxyChats()
    {
        var withTools = Gateway with { SupportsForcedToolChoice = true };

        var fresh = LlmTransportDispatcher.BuildTransportRequest(Question, withTools, null, null, null);
        var continued = LlmTransportDispatcher.BuildTransportRequest(Question, withTools, null, null, null, keepChat: true, continueChat: Handle);

        Assert.True(fresh.UseToolCall);
        Assert.False(continued.UseToolCall);
        Assert.Equal(Handle, continued.ContinueChat);
        Assert.True(continued.KeepChat);
        Assert.Throws<InvalidOperationException>(() => LlmTransportDispatcher.BuildTransportRequest(
            Question, Gateway with { KeepProxyChats = false }, null, null, null, continueChat: Handle));
    }

    [Fact]
    public async Task AGoneChat_FailsWithTheGatewaysDetail()
    {
        var stub = new GatewayStub().Then(() => GatewayStub.Error(HttpStatusCode.NotFound, "Chat abc123def is no longer available"));

        var result = await DrainAsync(LlmTransportDispatcher.DispatchAttemptAsync(
            stub.Adapter(), Gateway with { UseStreaming = false }, Question, isFallback: false, reasoningEffort: null, keepChat: true, continueChat: Handle));

        var error = Assert.IsType<LlmProviderRequestException>(result.LastError);
        Assert.Equal(404, error.StatusCode);
        Assert.Equal("Chat abc123def is no longer available", error.ProviderMessage);
        Assert.Equal("The proxy chat is no longer available. (Chat abc123def is no longer available)", ChatContinuation.DescribeFailure(error));
        Assert.Null(result.ChatHandle);
    }

    [Fact]
    public async Task AContinuedChat_CountsTheContextItHoldsAsCachedInput_WhenTheGatewayReportsNoUsage()
    {
        var stub = new GatewayStub().Then(() => GatewayStub.Stream((Handle, "code")));
        int sent = TokenEstimator.EstimateTokens(LlmTransportDispatcher.BuildTransportRequest(
            Question, Gateway, null, null, null, continueChat: Handle).Messages);

        var (result, usage) = await DrainWithUsageAsync(LlmTransportDispatcher.DispatchAttemptAsync(
            stub.Adapter(), Gateway with { UseStreaming = true }, Question, isFallback: false, reasoningEffort: null,
            continueChat: Handle, reusedChatTokens: 1000));

        Assert.True(result.Succeeded, result.LastError?.Message);
        Assert.NotNull(usage);
        Assert.True(usage!.IsFinal);
        Assert.Equal(sent + 1000, usage.InputTokens);
        Assert.Equal(1000, usage.CachedTokens);
        // Brain's estimate, marked as such for the Prompt Composition view; the final usage names its call.
        Assert.Equal(1000, usage.HeldByChatTokens);
        Assert.False(string.IsNullOrEmpty(usage.CallId));
    }

    [Fact]
    public async Task ReusedTokens_AreIgnored_WhenTheProviderReportsUsage_OrNoChatIsContinued()
    {
        var stub = new GatewayStub()
            .Then(() => GatewayStub.Completion(Handle, "code"))
            .Then(() => GatewayStub.Stream(("chatcmpl-1", "code")));

        var (_, reported) = await DrainWithUsageAsync(LlmTransportDispatcher.DispatchAttemptAsync(
            stub.Adapter(), Gateway with { UseStreaming = false }, Question, isFallback: false, reasoningEffort: null,
            continueChat: Handle, reusedChatTokens: 1000));
        var (_, fresh) = await DrainWithUsageAsync(LlmTransportDispatcher.DispatchAttemptAsync(
            stub.Adapter(), Gateway with { UseStreaming = true }, Question, isFallback: false, reasoningEffort: null,
            reusedChatTokens: 1000));

        Assert.Equal(3, reported!.InputTokens);
        Assert.Equal(0, reported.CachedTokens);
        Assert.Equal(0, reported.HeldByChatTokens);
        Assert.Equal(0, fresh!.CachedTokens);
        Assert.Equal(0, fresh.HeldByChatTokens);
        Assert.True(fresh.InputTokens < 1000);
    }

    private static async Task<TransportAttemptResult> DrainAsync(Task<TransportAttemptResult> attempt)
    {
        var result = await attempt;
        await foreach (var _ in result.ProgressReader.ReadAllAsync()) { }
        return result;
    }

    private static async Task<(TransportAttemptResult Result, TokenUsageInfo? Usage)> DrainWithUsageAsync(Task<TransportAttemptResult> attempt)
    {
        var result = await attempt;
        TokenUsageInfo? usage = null;
        await foreach (var progress in result.ProgressReader.ReadAllAsync())
        {
            if (progress.Usage != null) usage = progress.Usage;
        }
        return (result, usage);
    }
}
