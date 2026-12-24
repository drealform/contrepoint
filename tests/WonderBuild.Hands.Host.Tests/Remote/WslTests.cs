using System.Net;
using System.Net.Sockets;
using WonderBuild.Hands.Host.Remote;

namespace WonderBuild.Hands.Host.Tests.Remote;

/// <summary>Neovim in WSL with the app on Windows: path mapping and the discovery files (docs/editor-protocol.md).</summary>
public sealed class WslTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "wb-wsl-" + Guid.NewGuid().ToString("N"));

    public WslTests() => Directory.CreateDirectory(_folder);

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Theory]
    [InlineData("/mnt/c/Users/me/src/x.cs", @"C:\Users\me\src\x.cs")]
    [InlineData("/mnt/d", @"D:\")]
    [InlineData("/home/me/src/x.cs", @"\\wsl.localhost\Ubuntu\home\me\src\x.cs")]
    [InlineData("/", @"\\wsl.localhost\Ubuntu\")]
    public void Paths_map_both_ways(string linux, string windows)
    {
        var mapper = EditorPathMapper.Wsl("Ubuntu");
        Assert.Equal(windows, mapper.ToApp(linux));
        Assert.Equal(linux, mapper.ToEditor(windows));
    }

    [Fact]
    public void An_isolated_profile_watches_its_own_folder_and_the_default_one_the_shared_folder()
    {
        Assert.Equal(WslEditorDiscovery.DefaultFolder, WslEditorDiscovery.FolderFor(null));
        Assert.Equal(Path.Combine(@"G:\profile", "Contrepoint", "wsl"), WslEditorDiscovery.FolderFor(@"G:\profile"));
    }

    [Fact]
    public void The_older_share_name_and_relative_paths_are_understood()
    {
        var mapper = EditorPathMapper.Wsl("Ubuntu");
        Assert.Equal("/home/me", mapper.ToEditor(@"\\wsl$\Ubuntu\home\me"));
        Assert.Equal(@"\\wsl.localhost\Other\x", mapper.ToEditor(@"\\wsl.localhost\Other\x"));
        Assert.Throws<ArgumentException>(() => EditorPathMapper.Wsl(@"a\b"));
    }

    /// <summary>
    /// A WSL editor names only Linux paths. A Windows or UNC path from it would reach the app's file access as it is, and
    /// a UNC path opens a connection to another machine.
    /// </summary>
    [Theory]
    [InlineData(@"\\attacker\share\x.cs")]
    [InlineData(@"C:\Users\me\x.cs")]
    [InlineData("relative/x")]
    [InlineData("")]
    public void A_path_that_is_not_a_linux_path_is_refused(string path)
    {
        Assert.Throws<InvalidDataException>(() => EditorPathMapper.Wsl("Ubuntu").ToApp(path));
    }

    [Fact]
    public void A_linux_path_with_two_leading_slashes_stays_in_the_distribution()
    {
        // Linux reads //x as /x; on Windows it lands under the distribution's share, never on another machine.
        Assert.StartsWith(@"\\wsl.localhost\Ubuntu\", EditorPathMapper.Wsl("Ubuntu").ToApp("//attacker/share/x.cs"));
    }

    [Theory]
    [InlineData("..")]
    [InlineData(".")]
    [InlineData("a:b")]
    [InlineData("a\0b")]
    [InlineData("a b")]
    [InlineData("")]
    public void A_distribution_name_outside_wsls_rule_is_refused(string distro)
    {
        Assert.Throws<ArgumentException>(() => EditorPathMapper.Wsl(distro));
    }

    [Theory]
    [InlineData("Ubuntu-24.04")]
    [InlineData("my_distro")]
    public void Distribution_names_within_wsls_rule_are_accepted(string distro)
    {
        Assert.Equal(@$"\\wsl.localhost\{distro}\home", EditorPathMapper.Wsl(distro).ToApp("/home"));
    }

    [Fact]
    public void A_discovery_file_is_read_only_when_complete_and_sane()
    {
        string good = Write("a.json", """{ "port": 43531, "token": "0123456789abcdef0123456789abcdef", "distro": "Ubuntu", "pid": 9, "protocolVersion": 1 }""");
        var endpoint = WslEditorEndpoint.TryRead(good);
        Assert.Equal((43531, "Ubuntu", 9, 1), (endpoint!.Port, endpoint.Distro, endpoint.Pid, endpoint.ProtocolVersion));

        Assert.Null(WslEditorEndpoint.TryRead(Write("b.json", """{ "port": 43531, "token": "short", "distro": "Ubuntu" }""")));
        Assert.Null(WslEditorEndpoint.TryRead(Write("c.json", """{ "port": 70000, "token": "0123456789abcdef0123456789abcdef", "distro": "Ubuntu" }""")));
        Assert.Null(WslEditorEndpoint.TryRead(Write("d.json", """{ "port": 1, "token": "0123456789abcdef0123456789abcdef", "distro": "..\\x" }""")));
        Assert.Null(WslEditorEndpoint.TryRead(Write("e.json", """{ "port": 1, """)));
        Assert.Null(WslEditorEndpoint.TryRead(Write("f.json.tmp", """{ "port": 43531, "token": "0123456789abcdef0123456789abcdef", "distro": "Ubuntu" }""")));
    }

    [Fact]
    public void A_file_another_program_still_holds_open_is_read()
    {
        string file = Write("held.json", """{ "port": 5000, "token": "0123456789abcdef0123456789abcdef", "distro": "Ubuntu" }""");
        using var held = new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete);

        Assert.Equal(5000, WslEditorEndpoint.TryRead(file)?.Port);
    }

    [Fact]
    public async Task The_watcher_sees_a_file_written_then_renamed_and_reports_it_once()
    {
        var found = new List<WslEditorEndpoint>();
        using var discovery = new WslEditorDiscovery(_folder, e => { lock (found) found.Add(e); });
        discovery.Start();

        string tmp = Write("n.json.tmp", """{ "port": 5000, "token": "0123456789abcdef0123456789abcdef", "distro": "Ubuntu" }""");
        File.Move(tmp, Path.Combine(_folder, "n.json"));
        await WaitUntilAsync(() => { lock (found) return found.Count == 1; });
        File.SetLastWriteTimeUtc(Path.Combine(_folder, "n.json"), DateTime.UtcNow.AddMinutes(1));
        await Task.Delay(300);
        lock (found) Assert.Single(found);
    }

    /// <summary>
    /// A session that ends after its editor restarted (a new port and token in the same file) used to forget the new
    /// endpoint, so the next watcher event reported it again and the app connected twice.
    /// </summary>
    [Fact]
    public async Task Forgetting_an_old_endpoint_keeps_the_newer_one_of_the_same_file()
    {
        var found = new List<WslEditorEndpoint>();
        using var discovery = new WslEditorDiscovery(_folder, e => { lock (found) found.Add(e); });
        discovery.Start();
        string file = Path.Combine(_folder, "r.json");

        Write("r.json", """{ "port": 5001, "token": "0123456789abcdef0123456789abcdef", "distro": "Ubuntu" }""");
        await WaitUntilAsync(() => { lock (found) return found.Count == 1; });
        WslEditorEndpoint old;
        lock (found) old = found[0];

        Write("r.json", """{ "port": 5002, "token": "fedcba9876543210fedcba9876543210", "distro": "Ubuntu" }""");
        await WaitUntilAsync(() => { lock (found) return found.Exists(e => e.Port == 5002); });

        discovery.Forget(file, old);   // the first session ends late
        File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddMinutes(1));
        await Task.Delay(300);
        lock (found) Assert.Single(found, e => e.Port == 5002);

        // Forgetting the current endpoint lets the same file be reported again (a lost connection is retried).
        discovery.Forget(file, WslEditorEndpoint.TryRead(file));
        File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddMinutes(2));
        await WaitUntilAsync(() => { lock (found) return found.FindAll(e => e.Port == 5002).Count == 2; });
    }

    [Fact]
    public async Task Connect_retries_until_the_port_answers()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        int port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        var endpoint = new WslEditorEndpoint("x.json", port, new string('a', 32), "Ubuntu", 1, 1);

        var connecting = endpoint.ConnectAsync(TimeSpan.FromMinutes(1), CancellationToken.None);
        await Task.Delay(600);
        var listener = new TcpListener(IPAddress.Loopback, port);
        listener.Start();
        try
        {
            using var accepted = await listener.AcceptTcpClientAsync().WaitAsync(TimeSpan.FromSeconds(30));
            await using var stream = await connecting;
            Assert.NotNull(stream);
        }
        finally
        {
            listener.Stop();
        }

        var nobody = new WslEditorEndpoint("y.json", port, new string('a', 32), "Ubuntu", 1, 1);
        Assert.Null(await nobody.ConnectAsync(TimeSpan.FromMilliseconds(300), CancellationToken.None));
    }

    private string Write(string name, string text)
    {
        string path = Path.Combine(_folder, name);
        File.WriteAllText(path, text);
        return path;
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline) throw new TimeoutException();
            await Task.Delay(20);
        }
    }
}
