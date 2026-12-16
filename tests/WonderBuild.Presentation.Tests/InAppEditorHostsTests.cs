using System;
using System.Collections.Concurrent;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using WonderBuild.Core.Ipc;
using WonderBuild.Presentation.Services;
using Xunit;

namespace WonderBuild.Presentation.Tests;

/// <summary>The in-app Hands host for thin editor plugins: a plugin on the editor pipe becomes an attach request.</summary>
public sealed class InAppEditorHostsTests
{
    [Fact]
    public async Task A_plugin_on_the_editor_pipe_is_handed_to_the_attach_rules_with_its_own_Hands_pipe()
    {
        string pipe = "ContrepointEditor-test-" + Guid.NewGuid().ToString("N");
        var requests = new BlockingCollection<BrainAttachRequest>();
        await using var hosts = new InAppEditorHosts();
        hosts.Start(pipe, requests.Add, wslFolder: null);

        await using var plugin = new NamedPipeClientStream(".", pipe, PipeDirection.InOut, PipeOptions.Asynchronous);
        await plugin.ConnectAsync(5000);
        using var reader = new StreamReader(plugin, new UTF8Encoding(false), leaveOpen: true);
        string root = Path.GetTempPath().TrimEnd(Path.DirectorySeparatorChar);

        using var hello = JsonDocument.Parse((await reader.ReadLineAsync())!);
        Assert.Equal("editor/hello", hello.RootElement.GetProperty("method").GetString());
        string answer = JsonSerializer.Serialize(new
        {
            jsonrpc = "2.0",
            id = hello.RootElement.GetProperty("id").GetInt64(),
            result = new
            {
                protocolVersion = 1,
                hostKind = "neovim",
                hostName = "Neovim",
                hostVersion = "0.11.6",
                pluginVersion = "0.1.0",
                pid = Environment.ProcessId,
                workspace = new { roots = new[] { root }, name = "tmp" },
                capabilities = new { decorations = true },
                reason = "command",
            },
        }) + "\n";
        await plugin.WriteAsync(Encoding.UTF8.GetBytes(answer));
        await plugin.FlushAsync();
        // Later requests (the Hands host reads the workspace for host/getInfo): the workspace, else null.
        _ = Task.Run(async () =>
        {
            while (await reader.ReadLineAsync() is { } line)
            {
                using var request = JsonDocument.Parse(line);
                if (!request.RootElement.TryGetProperty("id", out var id)) continue;
                object? result = request.RootElement.GetProperty("method").GetString() == "editor/getWorkspace"
                    ? new { roots = new[] { root }, name = "tmp" }
                    : null;
                string reply = JsonSerializer.Serialize(new { jsonrpc = "2.0", id = id.GetInt64(), result }) + "\n";
                await plugin.WriteAsync(Encoding.UTF8.GetBytes(reply));
                await plugin.FlushAsync();
            }
        });

        Assert.True(requests.TryTake(out var request, TimeSpan.FromSeconds(10)), "No attach request arrived.");
        Assert.StartsWith("WonderBuildBridge-neovim-", request!.PipeName);
        Assert.Equal((root, "tmp", BrainControlProtocol.ReasonCommand), (request.WorkspaceRoot, request.WorkspaceName, request.Reason));

        // The session's Hands pipe answers as an editor's would.
        await using var brain = new NamedPipeClientStream(".", request.PipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        await brain.ConnectAsync(5000);
        await brain.WriteAsync(Encoding.UTF8.GetBytes("""{"jsonrpc":"2.0","id":"1","method":"host/getInfo"}""" + "\n"));
        await brain.FlushAsync();
        using var brainReader = new StreamReader(brain, new UTF8Encoding(false));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        string? line;
        do
        {
            line = await brainReader.ReadLineAsync(timeout.Token);
        }
        while (line != null && !line.Contains("\"id\":\"1\"", StringComparison.Ordinal));
        using var info = JsonDocument.Parse(line!);
        Assert.Equal("neovim", info.RootElement.GetProperty("result").GetProperty("hostKind").GetString());
    }
}
