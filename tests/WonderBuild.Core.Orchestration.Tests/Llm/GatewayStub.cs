using System.ClientModel.Primitives;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.AI;
using OpenAI;
using WonderBuild.Core.Llm.Providers;

namespace WonderBuild.Core.Orchestration.Tests.Llm;

/// <summary>
/// The local proxy's HTTP side, scripted: the real OpenAI client and <see cref="ExtensionAiChatClientAdapter"/>
/// send to it, so a test sees the request body they serialize and the response ids they read.
/// </summary>
internal sealed class GatewayStub : HttpMessageHandler
{
    private readonly Queue<Func<HttpResponseMessage>> _responses = new();

    public List<JsonElement> Bodies { get; } = new();

    public GatewayStub Then(Func<HttpResponseMessage> response)
    {
        _responses.Enqueue(response);
        return this;
    }

    public JsonElement LastBody => Bodies[^1];

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        string body = request.Content == null ? "{}" : await request.Content.ReadAsStringAsync(cancellationToken);
        Bodies.Add(JsonDocument.Parse(body).RootElement.Clone());
        if (_responses.Count == 0) throw new InvalidOperationException("The gateway stub has no scripted response left.");
        return _responses.Dequeue()();
    }

    public ExtensionAiChatClientAdapter Adapter(string model = "gemini-4-hydrogen", string providerId = "gateway")
    {
        var options = new OpenAIClientOptions
        {
            Transport = new HttpClientPipelineTransport(new HttpClient(this)),
            RetryPolicy = new ClientRetryPolicy(maxRetries: 0),
            Endpoint = new Uri("http://gateway.test/v1/"),
        };
        var chatClient = new OpenAIClient(new System.ClientModel.ApiKeyCredential("stub"), options).GetChatClient(model).AsIChatClient();
        return new ExtensionAiChatClientAdapter(providerId, model, chatClient);
    }

    public static HttpResponseMessage Completion(string id, string text) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(
            $$$"""{"id":"{{{id}}}","object":"chat.completion","created":1700000000,"model":"gemini-4-hydrogen","choices":[{"index":0,"message":{"role":"assistant","content":{{{JsonSerializer.Serialize(text)}}}},"finish_reason":"stop"}],"usage":{"prompt_tokens":3,"completion_tokens":2,"total_tokens":5}}""",
            Encoding.UTF8, "application/json")
    };

    /// <summary>An SSE stream of one chunk per (id, text); the last chunk carries the finish reason.</summary>
    public static HttpResponseMessage Stream(params (string Id, string Text)[] chunks)
    {
        var sse = new StringBuilder();
        for (int i = 0; i < chunks.Length; i++)
        {
            string finish = i == chunks.Length - 1 ? "\"stop\"" : "null";
            sse.Append($$$"""data: {"id":"{{{chunks[i].Id}}}","object":"chat.completion.chunk","created":1700000000,"model":"gemini-4-hydrogen","choices":[{"index":0,"delta":{"content":{{{JsonSerializer.Serialize(chunks[i].Text)}}}},"finish_reason":{{{finish}}}}]}""");
            sse.Append("\n\n");
        }

        sse.Append("data: [DONE]\n\n");
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(sse.ToString(), Encoding.UTF8, "text/event-stream") };
    }

    /// <summary>
    /// The stream of an answer the gateway replaced after it was streamed, for a request with <c>wb_replace_ok</c>: the
    /// streamed deltas, one chunk with an empty delta and the whole final answer in <c>wb_replace_content</c>, then the
    /// finish chunk, all with <paramref name="id"/>.
    /// </summary>
    public static HttpResponseMessage StreamThenReplace(string id, string replacement, params string[] streamed)
    {
        var sse = new StringBuilder();
        void Chunk(string delta, string finish, string extra = "") =>
            sse.Append($$$"""data: {"id":"{{{id}}}","object":"chat.completion.chunk","created":1700000000,"model":"gemini-4-hydrogen","choices":[{"index":0,"delta":{{{delta}}},"finish_reason":{{{finish}}}}]{{{extra}}}}""").Append("\n\n");

        foreach (string text in streamed) Chunk($"{{\"content\":{JsonSerializer.Serialize(text)}}}", "null");
        Chunk("{}", "null", $",\"wb_replace_content\":{JsonSerializer.Serialize(replacement)}");
        Chunk("{}", "\"stop\"");
        sse.Append("data: [DONE]\n\n");
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(sse.ToString(), Encoding.UTF8, "text/event-stream") };
    }

    /// <summary>An error body of the form {"detail": "..."}, as a local proxy may send its errors.</summary>
    public static HttpResponseMessage Error(HttpStatusCode status, string detail) => new(status)
    {
        Content = new StringContent(JsonSerializer.Serialize(new { detail }), Encoding.UTF8, "application/json")
    };

    public static bool Has(JsonElement body, string property) => body.TryGetProperty(property, out _);
}
