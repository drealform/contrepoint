using System;
using System.ClientModel;
using System.ClientModel.Primitives;
using System.Collections.Generic;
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
/// The provider's usage limits are read from the headers of the completion responses themselves (a gateway that
/// reports them sends them on every answer), through the real OpenAI client: no extra request is made for them.
/// </summary>
public sealed class ProviderUsageLimitsTests
{
    private static readonly DateTime _now = new(2026, 11, 13, 15, 0, 0, DateTimeKind.Utc);

    private const string AnswerStream =
        "data: {\"id\":\"c1\",\"object\":\"chat.completion.chunk\",\"created\":1,\"model\":\"flash\",\"choices\":[{\"index\":0,\"delta\":{\"content\":\"pong\"},\"finish_reason\":null}]}\n\n" +
        "data: {\"id\":\"c1\",\"object\":\"chat.completion.chunk\",\"created\":1,\"model\":\"flash\",\"choices\":[{\"index\":0,\"delta\":{},\"finish_reason\":\"stop\"}]}\n\n" +
        "data: [DONE]\n\n";

    // The headers an OpenAI-compatible gateway sends on a chat completion.
    private static readonly Dictionary<string, string> _gatewayHeaders = new()
    {
        ["x-ratelimit-limit-tokens"] = "48384",
        ["x-ratelimit-remaining-tokens"] = "45951",
        ["x-ratelimit-reset-tokens"] = "114h18m49s",
        ["x-gemini-usage"] = "5h=1%;weekly=5%;age=23s",
    };

    [Fact]
    public void The_window_header_lists_every_window_and_skips_the_age()
    {
        var limits = Parse(_gatewayHeaders);

        Assert.NotNull(limits);
        Assert.Equal(new[] { new ProviderUsageWindow("5h", 1), new ProviderUsageWindow("weekly", 5) }, limits.Windows);
        Assert.Equal(_now, limits.ObservedAtUtc);
    }

    [Fact]
    public void Without_the_window_header_the_rate_limit_pairs_are_used()
    {
        var limits = Parse(new Dictionary<string, string>
        {
            ["x-ratelimit-limit-tokens"] = "2000000",
            ["x-ratelimit-remaining-tokens"] = "1500000",
            ["x-ratelimit-limit-requests"] = "500",
            ["x-ratelimit-remaining-requests"] = "500",
        });

        Assert.NotNull(limits);
        Assert.Equal(new[] { new ProviderUsageWindow("tokens", 25), new ProviderUsageWindow("requests", 0) }, limits.Windows);
    }

    [Theory]
    [InlineData("x-gemini-usage", "age=5s")]
    [InlineData("x-gemini-usage", "5h=abc%;=4%")]
    [InlineData("x-ratelimit-limit-tokens", "1000")]
    [InlineData("content-type", "application/json")]
    public void Headers_without_a_usable_limit_give_nothing(string name, string value)
    {
        Assert.Null(Parse(new Dictionary<string, string> { [name] = value }));
    }

    [Fact]
    public async Task A_streamed_answer_carries_the_limits_to_the_client()
    {
        var (adapter, _) = CreateClient(_ => Respond(HttpStatusCode.OK, AnswerStream, "text/event-stream", _gatewayHeaders));
        Assert.Null(adapter.LatestUsageLimits);

        Assert.Equal("pong", await ReadAsync(adapter));

        Assert.Equal(new[] { new ProviderUsageWindow("5h", 1), new ProviderUsageWindow("weekly", 5) }, adapter.LatestUsageLimits?.Windows);
    }

    [Fact]
    public async Task A_refused_request_still_reports_the_limits()
    {
        var headers = new Dictionary<string, string> { ["x-gemini-usage"] = "5h=100%;weekly=40%;age=3s" };
        var (adapter, _) = CreateClient(_ => Respond(
            HttpStatusCode.TooManyRequests, "{\"error\":{\"message\":\"Gemini usage limit reached (HTTP 429)\"}}", "application/json", headers));

        await Assert.ThrowsAsync<ClientResultException>(() => ReadAsync(adapter));

        Assert.Equal(new[] { new ProviderUsageWindow("5h", 100), new ProviderUsageWindow("weekly", 40) }, adapter.LatestUsageLimits?.Windows);
    }

    [Fact]
    public async Task A_response_without_the_headers_keeps_the_last_reading()
    {
        int calls = 0;
        var (adapter, _) = CreateClient(_ => Respond(
            HttpStatusCode.OK, AnswerStream, "text/event-stream", ++calls == 1 ? _gatewayHeaders : new Dictionary<string, string>()));

        await ReadAsync(adapter);
        var first = adapter.LatestUsageLimits;
        await ReadAsync(adapter);

        Assert.NotNull(first);
        Assert.Same(first, adapter.LatestUsageLimits);
    }

    private static ProviderUsageLimits? Parse(Dictionary<string, string> headers) =>
        ProviderUsageLimits.FromHeaders(name => headers.TryGetValue(name, out string? value) ? value : null, _now);

    // Wired the way LlmServiceFactory wires its OpenAI-compatible clients.
    private static (ExtensionAiChatClientAdapter Adapter, ProviderUsageLimitsPolicy Policy) CreateClient(Func<HttpRequestMessage, HttpResponseMessage> respond)
    {
        var policy = new ProviderUsageLimitsPolicy();
        var options = new OpenAIClientOptions
        {
            Transport = new HttpClientPipelineTransport(new HttpClient(new StubHandler(respond))),
            Endpoint = new Uri("http://127.0.0.1:8000/v1"),
            RetryPolicy = new ClientRetryPolicy(maxRetries: 0),
        };
        options.AddPolicy(policy, PipelinePosition.PerCall);
        var openAi = new OpenAIClient(new ApiKeyCredential("test-key"), options);
        var adapter = new ExtensionAiChatClientAdapter(
            "gemini-openai", "flash", openAi.GetChatClient("flash").AsIChatClient(), usageLimitsSource: () => policy.Latest);
        return (adapter, policy);
    }

    private static async Task<string> ReadAsync(ILlmClient client)
    {
        var builder = new StringBuilder();
        await foreach (var chunk in client.GenerateStreamWithUsageAsync(new LlmRequest(new[] { new LlmChatMessage(LlmRole.User, "ping") })))
        {
            builder.Append(chunk.Text);
        }

        return builder.ToString();
    }

    private static HttpResponseMessage Respond(HttpStatusCode status, string body, string mediaType, Dictionary<string, string> headers)
    {
        var response = new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, mediaType) };
        foreach (var header in headers)
        {
            response.Headers.TryAddWithoutValidation(header.Key, header.Value);
        }

        return response;
    }

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond(request));
    }
}
