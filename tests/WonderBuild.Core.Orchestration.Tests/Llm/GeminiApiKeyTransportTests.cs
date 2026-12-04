using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Llm.Providers;
using WonderBuild.Core.Orchestration.Schemas;
using WonderBuild.Tests.Shared;
using Xunit;

namespace WonderBuild.Core.Tests.Llm;

/// <summary>
/// The Gemini API key travels in the x-goog-api-key header, never in the URL, where proxies and logs could keep it.
/// </summary>
public sealed class GeminiApiKeyTransportTests
{
    private const string Key = "test-gemini-key-123";

    private static readonly ModelProviderConfig Gemini = new()
    {
        ProfileName = "Hydrogen", ProviderId = "gemini", ModelName = "gemini-4-hydrogen", ApiKey = Key,
    };

    private sealed class RecordingHandler : HttpMessageHandler
    {
        private readonly string _body;
        public List<HttpRequestMessage> Requests { get; } = new();

        public RecordingHandler(string body) => _body = body;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(_body, Encoding.UTF8, "text/event-stream"),
            });
        }
    }

    private const string Answer =
        "{\"candidates\":[{\"content\":{\"parts\":[{\"text\":\"ok\"}]},\"finishReason\":\"STOP\"}]," +
        "\"usageMetadata\":{\"promptTokenCount\":1,\"candidatesTokenCount\":1,\"totalTokenCount\":2}}";

    private static LlmRequest Request() => new(
        Messages: new List<LlmChatMessage> { new(LlmRole.User, "Hello") },
        Output: OrchestrationToolSpecs.StageSynthesizedCode(TestPrompts.Catalog),
        UseToolCall: false,
        AnyTool: false);

    private static void AssertKeyOnlyInHeader(HttpRequestMessage request)
    {
        Assert.DoesNotContain(Key, request.RequestUri!.ToString());
        Assert.True(request.Headers.TryGetValues("x-goog-api-key", out var values));
        Assert.Equal(Key, Assert.Single(values!));
    }

    [Fact]
    public async Task A_call_sends_the_key_in_the_header_and_not_the_url()
    {
        OrchestrationToolInitializer.Register(TestPrompts.Catalog);
        var handler = new RecordingHandler(Answer);

        await new GeminiClient(Gemini, new HttpClient(handler)).GenerateAsync(Request());

        AssertKeyOnlyInHeader(Assert.Single(handler.Requests));
    }

    [Fact]
    public async Task A_streamed_call_sends_the_key_in_the_header_and_not_the_url()
    {
        OrchestrationToolInitializer.Register(TestPrompts.Catalog);
        var handler = new RecordingHandler("data: " + Answer + "\n\n");

        await foreach (var _ in new GeminiClient(Gemini, new HttpClient(handler)).GenerateStreamWithUsageAsync(Request())) { }

        AssertKeyOnlyInHeader(handler.Requests.Single());
    }
}
