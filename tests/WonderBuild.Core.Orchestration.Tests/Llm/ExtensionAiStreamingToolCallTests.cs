using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.AI;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Llm.Providers;
using WonderBuild.Core.Llm.Schemas;
using WonderBuild.Core.Llm.Transport;
using Xunit;

namespace WonderBuild.Core.Tests.Llm;

/// <summary>
/// A streamed call that requires a tool call: the answer is that tool's arguments only (prose streams as reasoning), and
/// a reply without the call fails with MissingTool, after one reminder when the tool was not forced (AnyTool).
/// </summary>
public sealed class ExtensionAiStreamingToolCallTests
{
    private static readonly StructuredOutputSpec Output = UnifiedToolRegistry.StageSingleCodeSpec;

    [Fact]
    public async Task Prose_before_the_tool_call_streams_as_reasoning_and_the_answer_is_only_the_arguments()
    {
        var inner = new ScriptedChatClient(new[] { Prose("I will now write the file."), ToolCall(Output.ToolName, "x") });
        var adapter = Adapter(inner);

        var chunks = await ReadAsync(adapter, Request(anyTool: false));

        Assert.Equal("{\"code\":\"x\"}", Answer(chunks));
        var prose = Assert.Single(chunks, c => c.Text == "I will now write the file.");
        Assert.True(prose.IsReasoning);
        Assert.False(LlmTransportDispatcher.IsAnswer(prose));
        Assert.True(LlmTransportDispatcher.IsAnswer(chunks.Single(c => c.Text == "{\"code\":\"x\"}")));
    }

    [Fact]
    public async Task Prose_and_the_tool_call_in_one_update_are_split_into_reasoning_and_answer()
    {
        var update = ToolCall(Output.ToolName, "y");
        update.Contents.Insert(0, new TextContent("Writing it."));
        var adapter = Adapter(new ScriptedChatClient(new[] { update }));

        var chunks = await ReadAsync(adapter, Request(anyTool: false));

        Assert.Equal("{\"code\":\"y\"}", Answer(chunks));
        Assert.Contains(chunks, c => c.Text == "Writing it." && c.IsReasoning);
    }

    [Fact]
    public async Task A_forced_tool_that_never_arrives_fails_with_MissingTool_without_a_retry()
    {
        var inner = new ScriptedChatClient(new[] { Prose("Here is the code in text.", ChatFinishReason.Stop) });
        var adapter = Adapter(inner);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => ReadAsync(adapter, Request(anyTool: false)));

        Assert.Contains($"did not return the required '{Output.ToolName}' tool call", error.Message);
        Assert.Single(inner.Calls);
    }

    [Fact]
    public async Task With_AnyTool_a_missing_tool_call_is_asked_once_more_with_a_reminder()
    {
        var inner = new ScriptedChatClient(
            new[] { Prose("Text instead of a call.", ChatFinishReason.Stop), Usage(10, 5) },
            new[] { ToolCall(Output.ToolName, "z"), Usage(20, 7) });
        var adapter = Adapter(inner);

        var chunks = await ReadAsync(adapter, Request(anyTool: true));

        Assert.Equal("{\"code\":\"z\"}", Answer(chunks));
        Assert.Equal(2, inner.Calls.Count);
        Assert.Contains($"`{Output.ToolName}`", inner.Calls[1].Last().Text);
        // The run counts both calls.
        var lastUsage = chunks.Last(c => c.Usage != null).Usage!;
        Assert.Equal(30, lastUsage.InputTokens);
        Assert.Equal(12, lastUsage.OutputTokens);
    }

    [Fact]
    public async Task With_AnyTool_a_second_reply_without_the_call_fails_with_MissingTool()
    {
        var inner = new ScriptedChatClient(
            new[] { Prose("First.", ChatFinishReason.Stop) },
            new[] { Prose("Second.", ChatFinishReason.Stop) });
        var adapter = Adapter(inner);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => ReadAsync(adapter, Request(anyTool: true)));

        Assert.Contains("did not return the required", error.Message);
        Assert.Equal(2, inner.Calls.Count);
    }

    [Fact]
    public async Task With_AnyTool_a_reply_cut_off_at_the_output_limit_is_not_asked_again()
    {
        var inner = new ScriptedChatClient(new[] { Prose("Cut", ChatFinishReason.Length) });
        var adapter = Adapter(inner);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => ReadAsync(adapter, Request(anyTool: true)));

        Assert.Contains("finish reason length", error.Message);
        Assert.Single(inner.Calls);
    }

    private static ExtensionAiChatClientAdapter Adapter(IChatClient inner) => new("deepseek", "model", inner);

    private static LlmRequest Request(bool anyTool) =>
        new(new[] { new LlmChatMessage(LlmRole.User, "Write the file.") }, Output: Output, UseToolCall: true, AnyTool: anyTool);

    private static async Task<List<LlmStreamChunk>> ReadAsync(ExtensionAiChatClientAdapter adapter, LlmRequest request)
    {
        var chunks = new List<LlmStreamChunk>();
        await foreach (var chunk in adapter.GenerateStreamWithUsageAsync(request)) chunks.Add(chunk);
        return chunks;
    }

    /// <summary>The answer as the dispatcher builds it: non-reasoning text only.</summary>
    private static string Answer(IEnumerable<LlmStreamChunk> chunks)
    {
        var builder = new StringBuilder();
        foreach (var chunk in chunks)
        {
            if (!string.IsNullOrEmpty(chunk.Text) && !chunk.IsReasoning) builder.Append(chunk.Text);
        }
        return builder.ToString();
    }

    private static ChatResponseUpdate Prose(string text, ChatFinishReason? finishReason = null) =>
        new(ChatRole.Assistant, text) { FinishReason = finishReason };

    private static ChatResponseUpdate ToolCall(string toolName, string code) =>
        new(ChatRole.Assistant, new List<AIContent>
        {
            new FunctionCallContent("call-1", toolName, new Dictionary<string, object?> { ["code"] = code }),
        })
        { FinishReason = ChatFinishReason.ToolCalls };

    private static ChatResponseUpdate Usage(int input, int output) =>
        new(ChatRole.Assistant, new List<AIContent>
        {
            new UsageContent(new UsageDetails { InputTokenCount = input, OutputTokenCount = output, TotalTokenCount = input + output }),
        });

    /// <summary>Streams one scripted reply per call and records each call's messages.</summary>
    private sealed class ScriptedChatClient(params ChatResponseUpdate[][] replies) : IChatClient
    {
        public List<List<ChatMessage>> Calls { get; } = new();

        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages, ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            Calls.Add(messages.ToList());
            foreach (var update in replies[Calls.Count - 1])
            {
                await Task.Yield();
                yield return update;
            }
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose() { }
    }
}
