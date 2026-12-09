using System;
using System.ClientModel;
using System.ClientModel.Primitives;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.AI;
using OpenAI;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Llm.Providers;
using Xunit;

namespace WonderBuild.Core.Tests.Llm;

/// <summary>
/// Replays server-sent event streams through the real OpenAI client: a stream cut off mid-answer (a local gateway
/// timing out, for one) must fail instead of being handed on as a complete answer.
/// </summary>
public sealed class StreamCompletionTests
{
    private const string ContentFrame =
        "data: {\"id\":\"c1\",\"object\":\"chat.completion.chunk\",\"created\":1,\"model\":\"flash\",\"choices\":[{\"index\":0,\"delta\":{\"content\":\"{\\\"code\\\": \\\"public static class\"},\"finish_reason\":null}]}\n\n";

    private const string FinishFrame =
        "data: {\"id\":\"c1\",\"object\":\"chat.completion.chunk\",\"created\":1,\"model\":\"flash\",\"choices\":[{\"index\":0,\"delta\":{},\"finish_reason\":\"stop\"}]}\n\n";

    // Exactly what an OpenAI-compatible gateway emits when its backend fails mid-stream.
    private const string GatewayErrorFrame =
        "data: {\"error\": {\"message\": \"Upstream response not complete within 75s\", \"type\": \"gateway_stream_error\"}}\n\n";

    // The model stopped at its output limit: the answer so far is delivered, cut off.
    private const string LengthFinishFrame =
        "data: {\"id\":\"c1\",\"object\":\"chat.completion.chunk\",\"created\":1,\"model\":\"flash\",\"choices\":[{\"index\":0,\"delta\":{},\"finish_reason\":\"length\"}]}\n\n";

    private const string Done = "data: [DONE]\n\n";

    [Fact]
    public async Task A_complete_stream_is_returned_in_full()
    {
        var text = await ReadAsync(ContentFrame + FinishFrame + Done);

        Assert.Equal("{\"code\": \"public static class", text);
    }

    [Fact]
    public async Task A_stream_cut_off_by_a_provider_error_fails_with_that_error()
    {
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => ReadAsync(ContentFrame + GatewayErrorFrame + Done));

        Assert.Contains("Upstream response not complete within 75s", error.Message);
    }

    [Fact]
    public async Task A_stream_that_is_only_a_provider_error_fails_with_that_error()
    {
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => ReadAsync(GatewayErrorFrame + Done));

        Assert.Contains("Upstream response not complete within 75s", error.Message);
    }

    [Fact]
    public async Task A_stream_that_ends_without_a_finish_reason_fails()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() => ReadAsync(ContentFrame + Done));
    }

    [Fact]
    public async Task A_stream_cut_at_the_output_limit_is_returned_and_says_so_in_the_log()
    {
        var chunks = await ReadChunksAsync(ContentFrame + LengthFinishFrame + Done);

        Assert.Equal("{\"code\": \"public static class", string.Concat(chunks.Select(c => c.Text)));
        var notice = Assert.Single(chunks, c => c.LogMessage != null && c.LogMessage.Contains("[OUTPUT LIMIT]"));
        Assert.Contains("finish reason length", notice.LogMessage!.Replace("stop reason", "finish reason"));
        // The notice is not part of the answer: the transport counts neither content nor answer text for it.
        Assert.Null(notice.Text);
        Assert.False(notice.IsReasoning);
        // The stop reason travels as data, in the provider's own word, on that chunk alone.
        Assert.Equal("length", notice.StopReason);
        Assert.Equal("length", Assert.Single(chunks, c => c.StopReason != null).StopReason);
    }

    [Fact]
    public async Task A_complete_stream_carries_no_output_limit_notice()
    {
        var chunks = await ReadChunksAsync(ContentFrame + FinishFrame + Done);

        Assert.DoesNotContain(chunks, c => c.LogMessage != null && c.LogMessage.Contains("[OUTPUT LIMIT]"));
        Assert.DoesNotContain(chunks, c => OutputLimitNotice.IsOutputLimit(c.StopReason));
    }

    private static async Task<List<LlmStreamChunk>> ReadChunksAsync(string sseBody)
    {
        var transport = new HttpClientPipelineTransport(new HttpClient(new SseHandler(sseBody)));
        var openAi = new OpenAIClient(new ApiKeyCredential("test-key"), new OpenAIClientOptions { Transport = transport, Endpoint = new Uri("http://127.0.0.1:8000/v1") });
        var adapter = new ExtensionAiChatClientAdapter("gemini-openai", "flash", openAi.GetChatClient("flash").AsIChatClient());

        var chunks = new List<LlmStreamChunk>();
        await foreach (var chunk in adapter.GenerateStreamWithUsageAsync(new LlmRequest(new[] { new LlmChatMessage(LlmRole.User, "Hello") })))
        {
            chunks.Add(chunk);
        }

        return chunks;
    }

    private static async Task<string> ReadAsync(string sseBody)
    {
        var transport = new HttpClientPipelineTransport(new HttpClient(new SseHandler(sseBody)));
        var openAi = new OpenAIClient(new ApiKeyCredential("test-key"), new OpenAIClientOptions { Transport = transport, Endpoint = new Uri("http://127.0.0.1:8000/v1") });
        var adapter = new ExtensionAiChatClientAdapter("gemini-openai", "flash", openAi.GetChatClient("flash").AsIChatClient());

        var builder = new StringBuilder();
        await foreach (var chunk in adapter.GenerateStreamWithUsageAsync(new LlmRequest(new[] { new LlmChatMessage(LlmRole.User, "Hello") })))
        {
            builder.Append(chunk.Text);
        }

        return builder.ToString();
    }

    private sealed class SseHandler(string body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body, Encoding.UTF8, "text/event-stream")
            });
    }
}
