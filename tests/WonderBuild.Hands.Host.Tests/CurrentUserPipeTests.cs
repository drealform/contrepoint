using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using WonderBuild.Hands.Host.Rpc;
using WonderBuild.Tests.Shared;

namespace WonderBuild.Hands.Host.Tests;

/// <summary>
/// The Hands pipe admits only its own user. Windows' default pipe security let every user and anonymous logons read, and
/// a reader that connected became the active connection (the newest wins) and got the Brain's notifications.
/// </summary>
public sealed class CurrentUserPipeTests
{
    private static string NewName() => TestPipeNames.New("wbt-cu");

    [Fact]
    // Windows-only calls inside the lambdas below: the early return does not reach into them for the analyzer.
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public void Only_this_user_and_system_have_access()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var server = CurrentUserPipe.Create(NewName());
        var rules = server.GetAccessControl().GetAccessRules(true, true, typeof(SecurityIdentifier))
            .Cast<PipeAccessRule>().ToList();

        string me = WindowsIdentity.GetCurrent().User!.Value;
        Assert.Equal(CurrentUserPipe.CurrentUserSid(), me);
        Assert.All(rules, r => Assert.Equal(AccessControlType.Allow, r.AccessControlType));
        Assert.Equal(new[] { "S-1-5-18", me }.OrderBy(s => s), rules.Select(r => r.IdentityReference.Value).OrderBy(s => s));
        Assert.DoesNotContain(rules, r => r.IdentityReference.Value is "S-1-1-0" or "S-1-5-7"); // Everyone, anonymous
        Assert.True(server.GetAccessControl().AreAccessRulesProtected, "nothing inherited");
    }

    [Fact]
    public async Task This_user_connects_and_both_sides_talk()
    {
        if (!OperatingSystem.IsWindows()) return;
        string name = NewName();
        using var server = CurrentUserPipe.Create(name);
        var waiting = server.WaitForConnectionAsync();
        using var client = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
        await client.ConnectAsync(30_000);
        await waiting.WaitAsync(TimeSpan.FromSeconds(30));

        // The pipe has no buffer (as .NET's own): a write completes once the other side reads, so the read starts first.
        var buffer = new byte[16];
        var read = server.ReadAsync(buffer).AsTask();
        await client.WriteAsync(Encoding.UTF8.GetBytes("ping\n")).AsTask().WaitAsync(TimeSpan.FromSeconds(30));
        int n = await read.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal("ping\n", Encoding.UTF8.GetString(buffer, 0, n));

        var answered = client.ReadAsync(buffer).AsTask();
        await server.WriteAsync(Encoding.UTF8.GetBytes("pong\n")).AsTask().WaitAsync(TimeSpan.FromSeconds(30));
        n = await answered.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal("pong\n", Encoding.UTF8.GetString(buffer, 0, n));
    }

    /// <summary>
    /// \\127.0.0.1\pipe\... goes through the network redirector, as a client on another machine would: refused (or, where
    /// the file server does not run, not reachable at all). With the default security it connected.
    /// </summary>
    [Fact]
    public async Task A_client_through_the_network_path_is_refused()
    {
        if (!OperatingSystem.IsWindows()) return;
        string name = NewName();
        using var server = CurrentUserPipe.Create(name);
        // Faults when the server is disposed below: observed, so no other test sees an unobserved exception.
        _ = server.WaitForConnectionAsync().ContinueWith(t => _ = t.Exception, TaskScheduler.Default);
        var attempt = Task.Run(() =>
        {
            using var remote = new NamedPipeClientStream("127.0.0.1", name, PipeDirection.InOut);
            remote.Connect(3000);
        });
        await Assert.ThrowsAnyAsync<Exception>(() => attempt.WaitAsync(TimeSpan.FromSeconds(30)));
        Assert.False(server.IsConnected);
    }
}
