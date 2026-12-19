using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using WonderBuild.Core.Ipc;
using WonderBuild.Hands.Host.Remote;
using WonderBuild.Presentation.Services;
using Xunit;

namespace WonderBuild.Presentation.Tests;

/// <summary>The in-app Hands host for thin editor plugins: a plugin on the editor pipe becomes an attach request.</summary>
public sealed class InAppEditorHostsTests
{
    [Fact]
    public async Task A_plugin_on_the_editor_pipe_is_handed_to_the_attach_rules_with_its_own_Hands_pipe()
    {
        string pipe = "ContrepointEditor-test-" + Guid.NewGuid().ToString("N")[..8];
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

        // Live, it is there; once its plugin is gone, a request for it has nothing to connect to. A pipe this host never
        // served (an editor window serving its own) is never called gone.
        Assert.False(hosts.IsSessionGone(request.PipeName));
        Assert.False(hosts.IsSessionGone("WonderBuildBridge-not-ours"));
        await plugin.DisposeAsync();
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!hosts.IsSessionGone(request.PipeName) && DateTime.UtcNow < deadline) await Task.Delay(20);
        Assert.True(hosts.IsSessionGone(request.PipeName));
    }

    [Fact]
    public async Task The_editor_asked_to_open_a_folder_comes_back_on_it_as_folder_opened_once()
    {
        string pipe = "ContrepointEditor-test-" + Guid.NewGuid().ToString("N")[..8];
        string root = Directory.CreateTempSubdirectory("cp-reopen-").FullName;
        string sub = Directory.CreateDirectory(Path.Combine(root, "src")).FullName;
        try
        {
            var requests = new BlockingCollection<BrainAttachRequest>();
            await using var hosts = new InAppEditorHosts();
            hosts.Start(pipe, requests.Add, wslFolder: null);

            async Task<BrainAttachRequest> ConnectAsync(string folder, int pid, List<IAsyncDisposable> plugins)
            {
                plugins.Add(await ConnectPluginAsync(pipe, folder, pid));
                Assert.True(requests.TryTake(out var request, TimeSpan.FromSeconds(10)), "No attach request arrived.");
                return request!;
            }

            var plugins = new List<IAsyncDisposable>();
            try
            {
                var first = await ConnectAsync(sub, 4242, plugins);
                Assert.Equal(BrainControlProtocol.ReasonStartup, first.Reason);
                var session = Assert.Single(hosts.Sessions, s => s.HandsPipeName == first.PipeName);
                Assert.True(await session.Editor.OpenFolderAsync(root, CancellationToken.None));

                // Another editor on that folder is asked about as usual; the one asked to open it is not, once.
                Assert.Equal(BrainControlProtocol.ReasonStartup, (await ConnectAsync(root, 4343, plugins)).Reason);
                Assert.Equal(HostAttachPolicy.FolderOpenedReason, (await ConnectAsync(root, 4242, plugins)).Reason);
                Assert.Equal(BrainControlProtocol.ReasonStartup, (await ConnectAsync(root, 4242, plugins)).Reason);
            }
            finally
            {
                foreach (var plugin in plugins) await plugin.DisposeAsync();
            }
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch (IOException) { }
        }
    }

    [Fact]
    public async Task On_Windows_the_app_writes_a_fresh_pipe_token_once_it_has_the_pipe_sends_it_in_the_hello_and_keeps_it_when_it_stops()
    {
        if (!OperatingSystem.IsWindows()) return;
        string pipe = "ContrepointEditor-test-" + Guid.NewGuid().ToString("N")[..8];
        string profile = Directory.CreateTempSubdirectory("cp-pipe-token-").FullName;
        try
        {
            // An isolated profile's file: <root>\Contrepoint\pipe\<editor pipe>.token, as the plugins look for it.
            string file = EditorPipeToken.FileFor(profile, pipe);
            Assert.Equal(Path.Combine(profile, "Contrepoint", "pipe", pipe + ".token"), file);

            string first;
            await using (var hosts = new InAppEditorHosts())
            {
                hosts.Start(pipe, _ => { }, wslFolder: null, pipeTokenFile: file);
                // Written before the first editor is taken: the first hello carries it.
                string? sent = await HelloTokenAsync(pipe);
                first = EditorPipeToken.Read(file)!;
                Assert.Matches("^[0-9a-f]{64}$", first);
                Assert.Equal(first, sent);
                Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(file)!, "*.tmp"));

                // A second app on the same profile cannot claim the pipe, so it leaves the live app's token alone.
                await using (var second = new InAppEditorHosts())
                {
                    second.Start(pipe, _ => { }, wslFolder: null, pipeTokenFile: file);
                    await Task.Delay(1500);
                    Assert.Equal(first, EditorPipeToken.Read(file));
                }
                Assert.Equal(first, await HelloTokenAsync(pipe));
            }
            // Kept after the app closes: a pipe another program serves meanwhile cannot show this token.
            Assert.Equal(first, EditorPipeToken.Read(file));

            // The next start: another token over it.
            await using (var hosts = new InAppEditorHosts())
            {
                hosts.Start(pipe, _ => { }, wslFolder: null, pipeTokenFile: file);
                string? sent = await HelloTokenAsync(pipe);
                Assert.NotEqual(first, sent);
                Assert.Equal(EditorPipeToken.Read(file), sent);
            }
            Assert.True(File.Exists(file));
        }
        finally
        {
            try { Directory.Delete(profile, recursive: true); } catch (IOException) { }
        }
    }

    /// <summary>Connects to the editor pipe as a plugin would and returns the pipe token of the app's hello (null: none).</summary>
    private static async Task<string?> HelloTokenAsync(string pipe)
    {
        await using var plugin = new NamedPipeClientStream(".", pipe, PipeDirection.InOut, PipeOptions.Asynchronous);
        await plugin.ConnectAsync(5000);
        using var reader = new StreamReader(plugin, new UTF8Encoding(false), leaveOpen: true);
        using var hello = JsonDocument.Parse((await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(10)))!);
        return hello.RootElement.GetProperty("params").TryGetProperty(EditorPipeToken.HelloParam, out var token) ? token.GetString() : null;
    }

    [Fact]
    public async Task On_Windows_a_token_write_retried_in_the_background_has_ended_once_the_app_is_disposed()
    {
        if (!OperatingSystem.IsWindows()) return;
        string pipe = "ContrepointEditor-test-" + Guid.NewGuid().ToString("N")[..8];
        string profile = Directory.CreateTempSubdirectory("cp-pipe-retry-").FullName;
        try
        {
            // A file where the token's folder should be: every write fails, and is tried again in the background.
            string file = EditorPipeToken.FileFor(profile, pipe);
            File.WriteAllText(Path.Combine(profile, "Contrepoint"), "not a folder");
            Task? retry;
            await using (var hosts = new InAppEditorHosts())
            {
                hosts.Start(pipe, _ => { }, wslFolder: null, pipeTokenFile: file);
                for (int i = 0; i < 500 && hosts.TokenRetry == null; i++) await Task.Delay(10);
                retry = hosts.TokenRetry;
                Assert.NotNull(retry);
            }
            // Awaited by the dispose: a late write can never land over the token of an app started after this one.
            Assert.True(retry.IsCompleted);
            Assert.False(File.Exists(file));
        }
        finally
        {
            try { Directory.Delete(profile, recursive: true); } catch (IOException) { }
        }
    }

    [Theory]
    [InlineData(" ")]
    [InlineData(@"relative\Contrepoint\pipe\x.token")]
    [InlineData(@"\rooted-but-no-drive\x.token")]
    public async Task On_Windows_a_token_file_that_is_not_a_full_path_is_refused_and_nothing_is_written(string file)
    {
        if (!OperatingSystem.IsWindows()) return;
        string pipe = "ContrepointEditor-test-" + Guid.NewGuid().ToString("N")[..8];
        await using (var hosts = new InAppEditorHosts())
        {
            hosts.Start(pipe, _ => { }, wslFolder: null, pipeTokenFile: file);
            Assert.Null(await HelloTokenAsync(pipe));
        }
        if (!string.IsNullOrWhiteSpace(file)) Assert.False(File.Exists(Path.GetFullPath(file)));
    }

    [Fact]
    public async Task Without_a_token_file_the_hello_carries_no_pipe_token()
    {
        string pipe = "ContrepointEditor-test-" + Guid.NewGuid().ToString("N")[..8];
        await using var hosts = new InAppEditorHosts();
        hosts.Start(pipe, _ => { }, wslFolder: null);
        await using var plugin = new NamedPipeClientStream(".", pipe, PipeDirection.InOut, PipeOptions.Asynchronous);
        await plugin.ConnectAsync(5000);
        using var reader = new StreamReader(plugin, new UTF8Encoding(false), leaveOpen: true);
        using var hello = JsonDocument.Parse((await reader.ReadLineAsync())!);
        Assert.False(hello.RootElement.GetProperty("params").TryGetProperty(EditorPipeToken.HelloParam, out _));
    }

    [Fact]
    public void An_expected_reopen_matches_the_same_editor_and_folder_once_within_its_window()
    {
        var now = new DateTime(2026, 12, 18, 12, 0, 0, DateTimeKind.Utc);
        var reopens = new ExpectedReopens(() => now);

        reopens.Expect(7, @"C:\Dev\Repo");
        Assert.False(reopens.Take(8, @"C:\Dev\Repo"));
        Assert.False(reopens.Take(7, @"C:\Dev\Repo\src"));
        Assert.True(reopens.Take(7, "c:/dev/repo/")); // the folder as the app keys a workspace
        Assert.False(reopens.Take(7, @"C:\Dev\Repo"));

        reopens.Expect(7, @"C:\Dev\Repo");
        now += ExpectedReopens.Window;
        Assert.False(reopens.Take(7, @"C:\Dev\Repo"));
        Assert.False(reopens.Take(7, null));
    }

    /// <summary>
    /// A plugin on the editor pipe that offers openFolder: answers the hello (reason startup) with <paramref name="root"/>
    /// and <paramref name="pid"/>, then the workspace with its root, openFolder with true and anything else with null.
    /// </summary>
    private static async Task<IAsyncDisposable> ConnectPluginAsync(string pipe, string root, int pid)
    {
        var plugin = new NamedPipeClientStream(".", pipe, PipeDirection.InOut, PipeOptions.Asynchronous);
        await plugin.ConnectAsync(5000);
        var reader = new StreamReader(plugin, new UTF8Encoding(false), leaveOpen: true);
        using var hello = JsonDocument.Parse((await reader.ReadLineAsync())!);
        Assert.Equal("editor/hello", hello.RootElement.GetProperty("method").GetString());
        var workspace = new { roots = new[] { root }, name = Path.GetFileName(root) };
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
                pid,
                workspace,
                capabilities = new { decorations = true, openFolder = true },
                reason = "startup",
            },
        }) + "\n";
        await plugin.WriteAsync(Encoding.UTF8.GetBytes(answer));
        await plugin.FlushAsync();
        _ = Task.Run(async () =>
        {
            try
            {
                while (await reader.ReadLineAsync() is { } line)
                {
                    using var request = JsonDocument.Parse(line);
                    if (!request.RootElement.TryGetProperty("id", out var id)) continue;
                    object? result = request.RootElement.GetProperty("method").GetString() switch
                    {
                        "editor/getWorkspace" => workspace,
                        "editor/openFolder" => true,
                        _ => null,
                    };
                    string reply = JsonSerializer.Serialize(new { jsonrpc = "2.0", id = id.GetInt64(), result }) + "\n";
                    await plugin.WriteAsync(Encoding.UTF8.GetBytes(reply));
                    await plugin.FlushAsync();
                }
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException)
            {
                // The test closed the plugin.
            }
        });
        return plugin;
    }
}
