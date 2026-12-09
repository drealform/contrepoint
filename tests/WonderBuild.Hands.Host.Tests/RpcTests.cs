using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using WonderBuild.Hands.Host.Rpc;

namespace WonderBuild.Hands.Host.Tests;

/// <summary>Framing and errors (docs/hands-protocol.md), and the pipe's "newest Brain wins" rule.</summary>
public sealed class RpcTests
{
    private static CommandRouter Router() => new CommandRouter()
        .Register("test/echo", p => new { text = p.RequireString("text") })
        .Register("test/nothing", _ => null)
        .Register("test/fail", _ => throw new InvalidOperationException("The thing could not be done."));

    private static async Task<JsonElement> AnswerAsync(CommandRouter router, string line) =>
        JsonDocument.Parse((await router.AnswerAsync(line, CancellationToken.None))!).RootElement;

    [Fact]
    public async Task A_request_is_answered_with_its_id_and_result()
    {
        var response = await AnswerAsync(Router(), """{"jsonrpc":"2.0","id":"7","method":"test/echo","params":{"text":"hi"}}""");

        Assert.Equal("7", response.GetProperty("id").GetString());
        Assert.Equal("hi", response.GetProperty("result").GetProperty("text").GetString());
    }

    [Fact]
    public async Task Nothing_to_return_answers_null_and_a_numeric_id_comes_back_as_a_number()
    {
        var response = await AnswerAsync(Router(), """{"jsonrpc":"2.0","id":3,"method":"test/nothing"}""");

        Assert.Equal(3, response.GetProperty("id").GetInt32());
        Assert.Equal(JsonValueKind.Null, response.GetProperty("result").ValueKind);
    }

    [Theory]
    [InlineData("""{"jsonrpc":"2.0","id":"1","method":"test/nope"}""", -32601)]
    [InlineData("""{"jsonrpc":"2.0","id":"1","method":"test/echo","params":{}}""", -32602)]
    [InlineData("""{"jsonrpc":"2.0","id":"1","method":"test/echo","params":{"text":"  "}}""", -32602)]
    [InlineData("""{"jsonrpc":"2.0","id":"1","method":"test/fail"}""", -32603)]
    public async Task Errors_carry_the_documented_codes(string line, int code)
    {
        var response = await AnswerAsync(Router(), line);

        Assert.Equal(code, response.GetProperty("error").GetProperty("code").GetInt32());
        Assert.False(string.IsNullOrWhiteSpace(response.GetProperty("error").GetProperty("message").GetString()));
    }

    [Fact]
    public async Task A_line_that_is_not_json_answers_parse_error_with_id_unknown()
    {
        var response = await AnswerAsync(Router(), "this is not json");

        Assert.Equal("unknown", response.GetProperty("id").GetString());
        Assert.Equal(-32700, response.GetProperty("error").GetProperty("code").GetInt32());
    }

    [Fact]
    public async Task A_notification_gets_no_answer_and_a_byte_order_mark_is_ignored()
    {
        Assert.Null(await Router().AnswerAsync("""{"jsonrpc":"2.0","method":"test/echo","params":{"text":"x"}}""", CancellationToken.None));

        var response = await AnswerAsync(Router(), "﻿" + """{"jsonrpc":"2.0","id":"b","method":"test/nothing"}""");
        Assert.Equal("b", response.GetProperty("id").GetString());
    }

    [Fact]
    public async Task The_newest_brain_wins_and_gets_the_notifications()
    {
        string pipe = "wbt-h-" + Guid.NewGuid().ToString("N")[..12];
        using var server = new HandsPipeServer(pipe, Router(), _ => { });
        server.Start();

        await using var first = await PipeClient.ConnectAsync(pipe);
        Assert.Equal("one", (await first.CallAsync("test/echo", new { text = "one" })).GetProperty("result").GetProperty("text").GetString());

        await using var second = await PipeClient.ConnectAsync(pipe);
        Assert.Equal("two", (await second.CallAsync("test/echo", new { text = "two" })).GetProperty("result").GetProperty("text").GetString());
        Assert.Null(await first.ReadLineAsync(TimeSpan.FromSeconds(5))); // closed by the server

        server.Notify("workspace/activeFileChanged", new { filePath = "a.cs", version = 2 });
        var note = JsonDocument.Parse((await second.ReadLineAsync(TimeSpan.FromSeconds(5)))!).RootElement;
        Assert.Equal("workspace/activeFileChanged", note.GetProperty("method").GetString());
        Assert.False(note.TryGetProperty("id", out _));
        Assert.True(server.IsConnected);
    }

    [Fact]
    public async Task Detach_tells_the_connected_brain_the_window_is_leaving_then_closes_and_stops_listening()
    {
        string pipe = "wbt-hd-" + Guid.NewGuid().ToString("N")[..12];
        using var server = new HandsPipeServer(pipe, Router(), _ => { });
        server.Start();
        await using var brain = await PipeClient.ConnectAsync(pipe);
        await brain.CallAsync("test/nothing", new { });

        // The Brain always has a read pending (the pipe has no buffer: a write completes as the Brain reads it).
        var read = brain.ReadLineAsync(TimeSpan.FromSeconds(5));
        var detach = server.DetachAsync(TimeSpan.FromSeconds(5));

        var note = JsonDocument.Parse((await read)!).RootElement;
        await detach;
        Assert.Equal("window/hostDetaching", note.GetProperty("method").GetString());
        Assert.Equal(JsonValueKind.Object, note.GetProperty("params").ValueKind);
        Assert.False(note.TryGetProperty("id", out _));
        Assert.Null(await brain.ReadLineAsync(TimeSpan.FromSeconds(5)));
        Assert.False(server.IsConnected);
        await Assert.ThrowsAsync<TimeoutException>(() => PipeClient.ConnectAsync(pipe, timeoutMs: 300));
    }

    [Fact]
    public async Task Detach_with_no_brain_sends_nothing_and_returns_at_once()
    {
        string pipe = "wbt-hn-" + Guid.NewGuid().ToString("N")[..12];
        var log = new List<string>();
        using var server = new HandsPipeServer(pipe, Router(), line => { lock (log) log.Add(line); });
        server.Start();

        var detach = server.DetachAsync(TimeSpan.FromSeconds(30));

        Assert.Same(detach, await Task.WhenAny(detach, Task.Delay(TimeSpan.FromSeconds(5))));
        lock (log) Assert.DoesNotContain(log, l => l.Contains("leaving", StringComparison.Ordinal));
        await Assert.ThrowsAsync<TimeoutException>(() => PipeClient.ConnectAsync(pipe, timeoutMs: 300));
    }

    [Fact]
    public void Pipe_names_follow_the_window_rules()
    {
        using (var isolated = PipeNames.Choose("WonderBuildBridge-e2e", "visualstudio", 42, _ => true))
        {
            Assert.Equal(("WonderBuildBridge-e2e", PipeScope.Isolated), (isolated.Name, isolated.Scope));
        }

        using (var taken = PipeNames.Choose(null, "visualstudio", 42, name => name == PipeNames.Default))
        {
            Assert.Equal(("WonderBuildBridge-visualstudio-42", PipeScope.Fallback), (taken.Name, taken.Scope));
        }

        using var mine = PipeNames.Choose(null, "visualstudio", 42, _ => false);
        Assert.Equal((PipeNames.Default, PipeScope.Default), (mine.Name, mine.Scope));
        // A second window of the same editor, starting while this one holds the default, takes its own pipe.
        using var other = PipeNames.Choose(null, "visualstudio", 43, _ => false);
        Assert.Equal(("WonderBuildBridge-visualstudio-43", PipeScope.Fallback), (other.Name, other.Scope));
    }

    [Fact]
    public void A_pipe_counts_as_served_only_while_a_server_holds_it()
    {
        // IsServed calls WaitNamedPipe (kernel32): the Visual Studio Hands it serves runs on Windows only.
        if (!OperatingSystem.IsWindows()) return;
        string pipe = "wbt-hs-" + Guid.NewGuid().ToString("N")[..12];
        Assert.False(PipeNames.IsServed(pipe));

        using (new NamedPipeServerStream(pipe, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous))
        {
            Assert.True(PipeNames.IsServed(pipe));
        }
    }

    private sealed class PipeClient : IAsyncDisposable
    {
        private readonly NamedPipeClientStream _pipe;
        private readonly StreamReader _reader;
        private readonly StreamWriter _writer;
        private int _id;

        private PipeClient(NamedPipeClientStream pipe)
        {
            _pipe = pipe;
            _reader = new StreamReader(pipe, new UTF8Encoding(false));
            _writer = new StreamWriter(pipe, new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };
        }

        public static async Task<PipeClient> ConnectAsync(string name, int timeoutMs = 5000)
        {
            var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
            try
            {
                await pipe.ConnectAsync(timeoutMs);
            }
            catch
            {
                pipe.Dispose();
                throw;
            }
            return new PipeClient(pipe);
        }

        public async Task<JsonElement> CallAsync(string method, object @params)
        {
            string id = (++_id).ToString();
            await _writer.WriteLineAsync(JsonSerializer.Serialize(new { jsonrpc = "2.0", id, method, @params }));
            while (true)
            {
                string line = await ReadLineAsync(TimeSpan.FromSeconds(10)) ?? throw new IOException("The pipe closed.");
                var message = JsonDocument.Parse(line).RootElement;
                if (message.TryGetProperty("id", out var got) && got.GetString() == id) return message;
            }
        }

        public async Task<string?> ReadLineAsync(TimeSpan timeout)
        {
            try
            {
                return await _reader.ReadLineAsync().WaitAsync(timeout);
            }
            catch (IOException)
            {
                return null;
            }
        }

        public ValueTask DisposeAsync()
        {
            _pipe.Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
