using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using WonderBuild.Hands.Host.Brain;

namespace WonderBuild.Hands.Host.Tests;

/// <summary>The editor downloads the app: the manifest, the build chosen, and installing it.</summary>
public sealed class AppInstallerTests : IDisposable
{
    private const string Version = "0.9.0";
    private readonly string _root = Path.Combine(Path.GetTempPath(), "wb-app-installer-" + Guid.NewGuid().ToString("N"));

    public AppInstallerTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try
        {
            TestFolders.Delete(_root);
        }
        catch (IOException)
        {
        }
    }

    private static string Sha(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    private static object FileEntry(string name, string kind, byte[] bytes, string platform = "win-x64", string? sha = null, string? requires = null) => new
    {
        name,
        kind,
        platform,
        requires,
        size = bytes.LongLength,
        sha256 = sha ?? Sha(bytes),
        url = $"https://github.com/drealform/contrepoint/releases/download/v{Version}/{name}",
    };

    private static string Manifest(string version = Version, params object[] files) => JsonSerializer.Serialize(new
    {
        schema = 1,
        version,
        tag = "v" + version,
        commit = "abc123",
        repository = "drealform/contrepoint",
        releaseUrl = $"https://github.com/drealform/contrepoint/releases/tag/v{version}",
        sourceUrl = "https://github.com/drealform/contrepoint/tree/abc123",
        files,
    });

    private static byte[] Zip(params (string Path, string Text)[] entries)
    {
        using var memory = new MemoryStream();
        using (var archive = new ZipArchive(memory, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (path, text) in entries)
            {
                using var writer = new StreamWriter(archive.CreateEntry(path).Open());
                writer.Write(text);
            }
        }
        return memory.ToArray();
    }

    [Fact]
    public void A_manifest_must_be_schema_1_for_this_version_with_plain_names_and_full_checksums()
    {
        byte[] bytes = { 1, 2, 3 };
        var manifest = AppRelease.Parse(Manifest(Version, FileEntry("contrepoint-wpf-win-x64-0.9.0.zip", "app-wpf", bytes)), Version);
        Assert.Equal("drealform/contrepoint", manifest.Repository);
        Assert.Equal(Sha(bytes), Assert.Single(manifest.Files).Sha256);

        Assert.Contains("version 0.8.0", Assert.Throws<AppInstallException>(() => AppRelease.Parse(Manifest("0.8.0"), Version)).Message);
        Assert.Contains("SHA-256", Assert.Throws<AppInstallException>(() => AppRelease.Parse(Manifest(Version, FileEntry("a.zip", "app-wpf", bytes, sha: "abc")), Version)).Message);
        Assert.Throws<AppInstallException>(() => AppRelease.Parse(Manifest(Version, FileEntry("../a.zip", "app-wpf", bytes)), Version));
        Assert.Throws<AppInstallException>(() => AppRelease.Parse(Manifest(Version, FileEntry(@"x\a.zip", "app-wpf", bytes)), Version));
        Assert.Throws<AppInstallException>(() => AppRelease.Parse(Manifest(Version).Replace("\"schema\":1", "\"schema\":2"), Version));
        Assert.Throws<AppInstallException>(() => AppRelease.Parse("not json", Version));
    }

    [Fact]
    public void The_small_wpf_build_is_chosen_only_with_a_desktop_runtime_and_godot_takes_its_windows_build()
    {
        byte[] b = { 0 };
        var manifest = AppRelease.Parse(Manifest(Version,
            FileEntry("contrepoint-wpf-win-x64-0.9.0.zip", "app-wpf", b),
            FileEntry("contrepoint-wpf-win-x64-small-0.9.0.zip", "app-wpf-small", b, requires: "dotnet-desktop-runtime-8"),
            FileEntry("contrepoint-godot-linux-x64-0.9.0.tar.gz", "app-godot", b, platform: "linux-x64"),
            FileEntry("contrepoint-godot-win-x64-0.9.0.zip", "app-godot", b)), Version);

        Assert.Equal("app-wpf-small", AppRelease.Select(manifest, "wpf", hasDesktopRuntime: true)?.Kind);
        Assert.Equal("app-wpf", AppRelease.Select(manifest, "wpf", hasDesktopRuntime: false)?.Kind);
        Assert.Equal("contrepoint-godot-win-x64-0.9.0.zip", AppRelease.Select(manifest, "godot", hasDesktopRuntime: true)?.Name);
        Assert.Contains("small: needs the .NET Desktop Runtime 10 or later", AppRelease.Describe(AppRelease.Select(manifest, "wpf", true)!));
    }

    [Fact]
    public void A_desktop_runtime_counts_from_version_10_under_dotnet_root_or_program_files()
    {
        var env = new Dictionary<string, string?> { ["ProgramFiles"] = @"C:\PF", ["DOTNET_ROOT"] = @"D:\dn" };
        var folders = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
        bool Has() => AppRelease.HasDesktopRuntime(n => env.GetValueOrDefault(n), f => folders.GetValueOrDefault(f) ?? Array.Empty<string>());

        Assert.False(Has());
        folders[Path.Combine(@"C:\PF", "dotnet", "shared", "Microsoft.WindowsDesktop.App")] = new[] { "6.0.36", "7.0.20" };
        Assert.False(Has());
        // The small build targets .NET 10: a runtime 8 cannot run it.
        folders[Path.Combine(@"D:\dn", "shared", "Microsoft.WindowsDesktop.App")] = new[] { "8.0.11" };
        Assert.False(Has());
        folders[Path.Combine(@"D:\dn", "shared", "Microsoft.WindowsDesktop.App")] = new[] { "8.0.11", "10.0.5" };
        Assert.True(Has());
        folders.Clear();
        folders[Path.Combine(@"C:\PF", "dotnet", "shared", "Microsoft.WindowsDesktop.App")] = new[] { "10.0.1" };
        Assert.True(Has());
    }

    [Fact]
    public void Versions_compare_semantically_and_only_version_names_are_versions()
    {
        Assert.True(AppRelease.IsVersion("0.8.1-beta.2"));
        Assert.False(AppRelease.IsVersion("notes"));
        Assert.False(AppRelease.IsVersion(".remove-0.8.0-ab12cd34"));
        Assert.True(AppRelease.CompareVersions("0.9.0-rc.1", "0.9.0") < 0);
        Assert.True(AppRelease.CompareVersions("0.10.0", "0.9.0") > 0);
    }

    [Fact]
    public void The_question_says_only_what_the_user_decides_on_and_the_log_has_the_rest()
    {
        string sha = new string('a', 12) + new string('b', 52);
        var manifest = new AppManifest(1, "0.9.1", "v0.9.1", "0123456789abcdef0123456789abcdef01234567", "drealform/contrepoint",
            "https://github.com/drealform/contrepoint/releases/tag/v0.9.1",
            "https://github.com/drealform/contrepoint/tree/0123456789abcdef0123456789abcdef01234567", Array.Empty<AppReleaseFile>());
        var file = new AppReleaseFile("contrepoint-wpf-win-x64-0.9.1.zip", AppRelease.KindWpf, "win-x64", null, (long)(72.4 * 1024 * 1024), sha, "");
        string fileUrl = AppRelease.FileUrl(AppRelease.DefaultBaseUrl, "0.9.1", file.Name);
        string releasePage = AppRelease.ReleasePageUrl(AppRelease.DefaultBaseUrl, "0.9.1");

        Assert.Equal("https://github.com/drealform/contrepoint/releases/tag/v0.9.1", releasePage);
        Assert.Equal("http://localhost:9/rel/v0.9.1", AppRelease.ReleasePageUrl("http://localhost:9/rel/", "0.9.1"));
        Assert.Equal("Download the Contrepoint app 0.9.1?", AppRelease.OfferTitle("0.9.1", null));
        Assert.Equal("Update the Contrepoint app from 0.9.0 to 0.9.1?", AppRelease.OfferTitle("0.9.1", "0.9.0"));
        Assert.Equal(string.Join(Environment.NewLine,
            "Windows app 0.9.1, 72.4 MB.",
            "It comes from the project's GitHub release v0.9.1 (commit 0123456).",
            "Its SHA-256 (aaaaaaaaaaaa…) is checked before the app runs."), AppRelease.OfferSummary(manifest, file));
        Assert.StartsWith("Cross-platform app 0.9.1,", AppRelease.OfferSummary(manifest, file with { Kind = AppRelease.KindGodot }));

        string logged = string.Join("\n", AppRelease.OfferLogLines(manifest, file, fileUrl, releasePage, @"C:\storage\app\0.9.1\app-wpf-win-x64", "0.9.0"));
        foreach (string full in new[] { fileUrl, releasePage, manifest.SourceUrl, @"C:\storage\app\0.9.1\app-wpf-win-x64", sha, "gh attestation verify contrepoint-wpf-win-x64-0.9.1.zip --repo drealform/contrepoint", "update from 0.9.0" })
        {
            Assert.Contains(full, logged);
        }

        Assert.Equal("Contrepoint 0.9.1 downloaded and verified: its SHA-256 matches the release. Starting the app…", AppRelease.VerifiedMessage("0.9.1"));
        string verified = string.Join("\n", AppRelease.VerifiedLogLines(manifest, file, fileUrl));
        foreach (string full in new[] { sha, manifest.Commit, manifest.SourceUrl, fileUrl, "gh attestation verify" }) Assert.Contains(full, verified);

        Assert.Equal("0.9.0", AppRelease.HighestOlderVersion(new[] { "0.8.5", "0.9.0", "0.10.0", "notes" }, "0.9.1"));
        Assert.Null(AppRelease.HighestOlderVersion(new[] { "0.9.1", "1.0.0" }, "0.9.1"));
    }

    [Fact]
    public void The_program_is_found_up_to_two_levels_down()
    {
        string folder = Path.Combine(_root, "app");
        Directory.CreateDirectory(Path.Combine(folder, "a", "b", "c"));
        Assert.Null(AppRelease.FindProgram(folder, "Contrepoint.Wpf.exe"));
        File.WriteAllText(Path.Combine(folder, "a", "b", "c", "Contrepoint.Wpf.exe"), "");
        Assert.Null(AppRelease.FindProgram(folder, "Contrepoint.Wpf.exe")); // three levels: too deep
        File.WriteAllText(Path.Combine(folder, "a", "b", "Contrepoint.Wpf.exe"), "");
        Assert.Equal(Path.Combine(folder, "a", "b", "Contrepoint.Wpf.exe"), AppRelease.FindProgram(folder, "Contrepoint.Wpf.exe"));
    }

    [Fact]
    public void Only_https_or_this_machine_is_allowed()
    {
        Assert.True(AppRelease.IsAllowedUrl(new Uri("https://github.com/x")));
        Assert.True(AppRelease.IsAllowedUrl(new Uri("http://localhost:1234/x")));
        Assert.True(AppRelease.IsAllowedUrl(new Uri("http://127.0.0.1/x")));
        Assert.False(AppRelease.IsAllowedUrl(new Uri("http://github.com/x")));
        Assert.False(AppRelease.IsAllowedUrl(new Uri("ftp://localhost/x")));
    }

    [Fact]
    public async Task The_app_installs_into_its_version_folder_through_a_redirect_and_is_reused()
    {
        byte[] zip = Zip(("Contrepoint/Contrepoint.Wpf.exe", "exe"), ("Contrepoint/readme.txt", "hi"));
        const string name = "contrepoint-wpf-win-x64-0.9.0.zip";
        using var server = new FakeRelease();
        server.Add($"/v{Version}/contrepoint-manifest.json", Encoding.UTF8.GetBytes(Manifest(Version, FileEntry(name, "app-wpf", zip))));
        server.Redirect($"/v{Version}/{name}", $"/cdn/{name}");
        server.Add($"/cdn/{name}", zip);
        // 0.7.0 in the shared folder; 0.8.0 in the editor's own folder of 1.0.2 and before.
        Directory.CreateDirectory(Path.Combine(_root, "app", "0.7.0", "app-wpf-win-x64"));
        string own = Path.Combine(_root, "VisualStudio");
        Directory.CreateDirectory(Path.Combine(own, "app", "0.8.0", "app-wpf-win-x64"));
        var log = new List<string>();
        using var installer = new AppInstaller(Version, own, server.BaseUrl, log.Add, hasDesktopRuntime: () => false, sharedRoot: _root);

        int asked = 0;
        var result = await installer.ProvideAsync("wpf", (offer, _) =>
        {
            asked++;
            Assert.Equal("Update the Contrepoint app from 0.8.0 to 0.9.0?", offer.Title);
            Assert.DoesNotContain(Sha(zip), offer.Summary);
            Assert.Contains(Sha(zip).Substring(0, 12) + "…", offer.Summary);
            // The full details are in the log once the question is asked.
            string logged = string.Join("\n", log);
            Assert.Contains($"gh attestation verify {name} --repo drealform/contrepoint", logged);
            Assert.Contains(Sha(zip), logged);
            Assert.Contains(Path.Combine(_root, "app", Version, "app-wpf-win-x64"), logged);
            Assert.Contains($"{server.BaseUrl}/v{Version}/{name}", logged);
            return Task.FromResult(AppChoice.Download);
        }, (_, _) => Task.FromResult(false), CancellationToken.None);

        Assert.Equal(AppProvision.Installed, result.Outcome);
        Assert.True(result.Downloaded);
        Assert.Contains("App 0.9.0 downloaded and verified: its SHA-256 matches the release.", log);
        Assert.Equal(Path.Combine(_root, "app", Version, "app-wpf-win-x64", "Contrepoint", "Contrepoint.Wpf.exe"), result.Executable);
        Assert.Equal(1, asked);
        Assert.Equal(new[] { "app-wpf-win-x64" }, Directory.GetFileSystemEntries(Path.Combine(_root, "app", Version)).Select(Path.GetFileName)); // no marker
        Assert.False(Directory.Exists(Path.Combine(_root, "app", "0.7.0"))); // older than the one kept
        Assert.True(Directory.Exists(Path.Combine(own, "app", "0.8.0"))); // the newest older one, in the editor's own folder
        Assert.Equal(result.Executable, installer.FindInstalled("wpf"));

        // A newer version stays (a rollback keeps it for the next upgrade); a newer older one takes 0.8.0's place.
        Directory.CreateDirectory(Path.Combine(_root, "app", "0.8.5", "app-wpf-win-x64"));
        Directory.CreateDirectory(Path.Combine(_root, "app", "1.0.0", "app-wpf-win-x64"));
        Assert.Equal(new[] { "0.8.0" }, installer.RemoveOldVersions());
        Assert.True(Directory.Exists(Path.Combine(_root, "app", "0.8.5")));
        Assert.True(Directory.Exists(Path.Combine(_root, "app", "1.0.0")));
        Assert.True(Directory.Exists(Path.Combine(_root, "app", Version)));
        Directory.Delete(Path.Combine(_root, "app", "0.8.5"), recursive: true);

        // A version folder without an app (left by a failed download, or a partial unpack of any editor) is not an older app.
        Directory.CreateDirectory(Path.Combine(_root, "app", "0.8.7"));
        Directory.CreateDirectory(Path.Combine(_root, "app", "0.8.8", "app-wpf-win-x64.partial-1-2"));
        Directory.CreateDirectory(Path.Combine(_root, "app", "0.8.9", ".partial-x"));
        Directory.CreateDirectory(Path.Combine(own, "app", "0.8.6", "app-wpf-win-x64"));
        Assert.Equal("0.8.6", installer.PreviousVersion());
        foreach (string v in new[] { "0.8.7", "0.8.8", "0.8.9" }) Directory.Delete(Path.Combine(_root, "app", v), recursive: true);

        // Present: used as it is, nothing fetched.
        int requests = server.Requests;
        var again = await installer.ProvideAsync("wpf", (_, _) => throw new InvalidOperationException("asked again"), (_, _) => Task.FromResult(false), CancellationToken.None);
        Assert.Equal(result.Executable, again.Executable);
        Assert.False(again.Downloaded); // started again: no "downloaded and verified"
        Assert.Equal(requests, server.Requests);

        // Gone: downloaded again without asking (the answer is remembered for this version).
        Directory.Delete(Path.Combine(_root, "app", Version), recursive: true);
        var silent = await installer.ProvideAsync("wpf", (_, _) => throw new InvalidOperationException("asked again"), (_, _) => Task.FromResult(false), CancellationToken.None);
        Assert.Equal(AppProvision.Installed, silent.Outcome);
        Assert.True(silent.Downloaded);

        // Already installed (as after another window won): InstallAsync returns that folder's program.
        var offer = await installer.PrepareAsync("wpf", CancellationToken.None);
        Assert.Equal(result.Executable, await installer.InstallAsync(offer, CancellationToken.None));
    }

    /// <summary>A version folder holding a build, under <paramref name="root"/>\app.</summary>
    private static void WithApp(string root, string version) => Directory.CreateDirectory(Path.Combine(root, "app", version, "app-godot-win-x64"));

    [Fact]
    public void After_an_install_this_version_and_the_newest_older_one_stay_across_the_shared_and_every_old_folder()
    {
        string own = Path.Combine(_root, "VisualStudio");
        string neovim = Path.Combine(_root, "Neovim");
        string vsCode = Path.Combine(_root, "Code", "User", "globalStorage", "drealform.contrepoint");
        WithApp(own, "1.0.1");
        WithApp(vsCode, "1.0.1");
        WithApp(neovim, "1.0.2");
        WithApp(vsCode, "1.0.3");
        WithApp(_root, "1.0.4");
        WithApp(_root, "2.0.0"); // newer: kept for the next upgrade
        Directory.CreateDirectory(Path.Combine(_root, "app", ".remove-0.6.0-ab12cd34", "x")); // an unfinished removal
        Directory.CreateDirectory(Path.Combine(_root, "app", "notes"));
        using var installer = new AppInstaller("1.0.4", own, "https://localhost", _ => { }, hasDesktopRuntime: () => false, sharedRoot: _root, otherEditorRoots: new[] { neovim, vsCode });

        Assert.Equal(new[] { "1.0.1", "1.0.2" }, installer.RemoveOldVersions().OrderBy(v => v, StringComparer.Ordinal));
        Assert.Equal(new[] { "1.0.4", "2.0.0", "notes" }, Directory.GetDirectories(Path.Combine(_root, "app")).Select(Path.GetFileName).OrderBy(n => n, StringComparer.Ordinal));
        Assert.Equal(new[] { "1.0.3" }, Directory.GetDirectories(Path.Combine(vsCode, "app")).Select(Path.GetFileName));
        Assert.Empty(Directory.GetFileSystemEntries(Path.Combine(own, "app")));
        Assert.Empty(Directory.GetFileSystemEntries(Path.Combine(neovim, "app")));
        Assert.Equal(new[] { "app-godot-win-x64" }, Directory.GetFileSystemEntries(Path.Combine(vsCode, "app", "1.0.3")).Select(Path.GetFileName)); // no marker
    }

    [Fact]
    public void Versions_compare_as_numbers_and_an_older_folder_without_an_app_is_not_the_one_kept()
    {
        WithApp(_root, "1.0.2");
        WithApp(_root, "1.0.9");
        Directory.CreateDirectory(Path.Combine(_root, "app", "1.0.10-rc.1")); // left empty by a failed download
        WithApp(_root, "1.0.10");
        using var installer = new AppInstaller("1.0.10", _root, "https://localhost", _ => { }, hasDesktopRuntime: () => false);

        Assert.Equal(new[] { "1.0.10-rc.1", "1.0.2" }, installer.RemoveOldVersions().OrderBy(v => v, StringComparer.Ordinal));
        Assert.Equal(new[] { "1.0.10", "1.0.9" }, Directory.GetDirectories(Path.Combine(_root, "app")).Select(Path.GetFileName).OrderBy(n => n, StringComparer.Ordinal));
    }

    [Fact]
    public void The_other_editors_old_folders_are_neovims_under_the_shared_one_and_vs_codes_extension_storage()
    {
        Assert.Equal(new[] { Path.Combine("S", "Neovim"), Path.Combine("R", "Code", "User", "globalStorage", "drealform.contrepoint") }, AppInstaller.OtherEditorRoots("S", "R"));
    }

    [Fact]
    public void An_app_in_the_editors_own_folder_is_moved_into_the_shared_one()
    {
        string own = Path.Combine(_root, "VisualStudio");
        string legacy = Path.Combine(own, "app", Version, "app-godot-win-x64");
        Directory.CreateDirectory(legacy);
        File.WriteAllText(Path.Combine(legacy, "Contrepoint.Godot.exe"), "exe");
        using var installer = new AppInstaller(Version, own, "https://localhost", _ => { }, hasDesktopRuntime: () => false, sharedRoot: _root);

        string shared = Path.Combine(_root, "app", Version, "app-godot-win-x64", "Contrepoint.Godot.exe");
        Assert.Equal(shared, installer.FindInstalled("godot"));
        Assert.Equal(new[] { "app-godot-win-x64" }, Directory.GetFileSystemEntries(Path.Combine(_root, "app", Version)).Select(Path.GetFileName)); // no marker
        Assert.False(Directory.Exists(Path.Combine(own, "app", Version))); // emptied, so removed
        Assert.Equal(shared, installer.FindInstalled("godot"));
        Assert.Null(installer.FindInstalled("wpf"));
    }

    /// <summary>Starts a copy of PING.EXE named <paramref name="program"/> (a running app's stand-in), from another folder.</summary>
    private System.Diagnostics.Process StartCopyOfPing(string program)
    {
        File.Copy(Path.Combine(Environment.SystemDirectory, "PING.EXE"), program, overwrite: true);
        var start = new System.Diagnostics.ProcessStartInfo(program, "-n 30 127.0.0.1")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            WorkingDirectory = Path.GetTempPath(),
        };
        var process = System.Diagnostics.Process.Start(start)!;
        // Its program counts as running once Windows has loaded it.
        SpinWait.SpinUntil(() => AppInstaller.HasRunningProgram(Path.GetDirectoryName(program)!), TimeSpan.FromSeconds(30));
        return process;
    }

    /// <summary>Ends it and waits until its file is free: Windows can hold it a moment longer than the process lives.</summary>
    private static void Stop(System.Diagnostics.Process process, string program)
    {
        try
        {
            process.Kill();
            process.WaitForExit(5000);
        }
        catch (InvalidOperationException)
        {
        }
        process.Dispose();
        SpinWait.SpinUntil(() => !AppInstaller.HasRunningProgram(Path.GetDirectoryName(program)!), TimeSpan.FromSeconds(30));
    }

    [Fact]
    public void A_running_app_is_not_moved_and_its_version_is_not_removed()
    {
        if (!OperatingSystem.IsWindows()) return; // runs a copy of PING.EXE
        string own = Path.Combine(_root, "VisualStudio");
        string neovim = Path.Combine(_root, "Neovim");
        string legacy = Path.Combine(own, "app", "1.0.4", "app-godot-win-x64");
        Directory.CreateDirectory(legacy);
        string program = Path.Combine(legacy, "Contrepoint.Godot.exe");
        string old = Path.Combine(neovim, "app", "1.0.2", "app-godot-win-x64");
        Directory.CreateDirectory(old);
        string oldProgram = Path.Combine(old, "Contrepoint.Godot.exe");
        WithApp(_root, "1.0.1");
        WithApp(_root, "1.0.3");
        using var installer = new AppInstaller("1.0.4", own, "https://localhost", _ => { }, hasDesktopRuntime: () => false, sharedRoot: _root, otherEditorRoots: new[] { neovim });

        var running = StartCopyOfPing(program);
        var runningOld = StartCopyOfPing(oldProgram);
        try
        {
            Assert.True(AppInstaller.HasRunningProgram(legacy));
            Assert.Equal(program, installer.FindInstalled("godot")); // used where it is
            Assert.Equal(new[] { "1.0.1" }, installer.RemoveOldVersions()); // 1.0.2 runs, 1.0.3 is the one kept
            Assert.True(File.Exists(oldProgram));
        }
        finally
        {
            Stop(running, program);
            Stop(runningOld, oldProgram);
        }
        Assert.False(AppInstaller.HasRunningProgram(legacy));
        Assert.Equal(new[] { "1.0.2" }, installer.RemoveOldVersions());
        Assert.DoesNotContain(Directory.GetDirectories(Path.Combine(neovim, "app")), d => Path.GetFileName(d).StartsWith(".remove-", StringComparison.Ordinal));
        Assert.True(Directory.Exists(Path.Combine(_root, "app", "1.0.3")));
        Assert.Equal(Path.Combine(_root, "app", "1.0.4", "app-godot-win-x64", "Contrepoint.Godot.exe"), installer.FindInstalled("godot")); // moved now
    }

    [Fact]
    public async Task A_wrong_checksum_leaves_nothing_behind_and_says_so()
    {
        byte[] zip = Zip(("Contrepoint.Wpf.exe", "exe"));
        const string name = "contrepoint-wpf-win-x64-0.9.0.zip";
        using var server = new FakeRelease();
        server.Add($"/v{Version}/contrepoint-manifest.json", Encoding.UTF8.GetBytes(Manifest(Version, FileEntry(name, "app-wpf", zip, sha: new string('0', 64)))));
        server.Add($"/v{Version}/{name}", zip);
        using var installer = new AppInstaller(Version, _root, server.BaseUrl, _ => { }, hasDesktopRuntime: () => false);

        var result = await installer.ProvideAsync("wpf", (_, _) => Task.FromResult(AppChoice.Download), (_, _) => Task.FromResult(false), CancellationToken.None);

        Assert.Equal(AppProvision.Failed, result.Outcome);
        Assert.Contains("does not match its checksum", result.Message);
        Assert.Contains("Use an app I have", result.Message);
        Assert.False(Directory.Exists(Path.Combine(_root, "app", Version)));
        Assert.Null(installer.FindInstalled("wpf"));

        // A failed download is not remembered as the answer: the next launch asks again.
        int asked = 0;
        await installer.ProvideAsync("wpf", (_, _) => { asked++; return Task.FromResult(AppChoice.Cancel); }, (_, _) => Task.FromResult(false), CancellationToken.None);
        Assert.Equal(1, asked);
    }

    [Fact]
    public async Task A_folder_left_without_its_program_is_replaced()
    {
        byte[] zip = Zip(("Contrepoint.Wpf.exe", "exe"));
        const string name = "contrepoint-wpf-win-x64-0.9.0.zip";
        using var server = new FakeRelease();
        server.Add($"/v{Version}/contrepoint-manifest.json", Encoding.UTF8.GetBytes(Manifest(Version, FileEntry(name, "app-wpf", zip))));
        server.Add($"/v{Version}/{name}", zip);
        string stale = Path.Combine(_root, "app", Version, "app-wpf-win-x64");
        Directory.CreateDirectory(stale);
        File.WriteAllText(Path.Combine(stale, "readme.txt"), "left over"); // the program was removed
        using var installer = new AppInstaller(Version, _root, server.BaseUrl, _ => { }, hasDesktopRuntime: () => false);

        var result = await installer.ProvideAsync("wpf", (_, _) => Task.FromResult(AppChoice.Download), (_, _) => Task.FromResult(false), CancellationToken.None);

        Assert.Equal(AppProvision.Installed, result.Outcome);
        Assert.Equal(Path.Combine(stale, "Contrepoint.Wpf.exe"), result.Executable);
        Assert.False(File.Exists(Path.Combine(stale, "readme.txt")));
    }

    [Fact]
    public async Task A_stale_folder_that_cannot_be_replaced_fails_with_a_message_naming_it()
    {
        if (!OperatingSystem.IsWindows()) return; // only Windows refuses to delete a folder holding a file in use

        byte[] zip = Zip(("Contrepoint.Wpf.exe", "exe"));
        const string name = "contrepoint-wpf-win-x64-0.9.0.zip";
        using var server = new FakeRelease();
        server.Add($"/v{Version}/contrepoint-manifest.json", Encoding.UTF8.GetBytes(Manifest(Version, FileEntry(name, "app-wpf", zip))));
        server.Add($"/v{Version}/{name}", zip);
        string stale = Path.Combine(_root, "app", Version, "app-wpf-win-x64");
        Directory.CreateDirectory(stale);
        string locked = Path.Combine(stale, "readme.txt"); // no program, and a file another process holds open
        using var hold = new FileStream(locked, FileMode.Create, FileAccess.ReadWrite, FileShare.None);
        using var installer = new AppInstaller(Version, _root, server.BaseUrl, _ => { }, hasDesktopRuntime: () => false);

        var result = await installer.ProvideAsync("wpf", (_, _) => Task.FromResult(AppChoice.Download), (_, _) => Task.FromResult(false), CancellationToken.None);

        Assert.Equal(AppProvision.Failed, result.Outcome);
        Assert.Contains(stale, result.Message);

        var offer = await installer.PrepareAsync("wpf", CancellationToken.None);
        var ex = await Assert.ThrowsAsync<AppInstallException>(() => installer.InstallAsync(offer, CancellationToken.None));
        Assert.Contains(stale, ex.Message);
    }

    [Fact]
    public async Task A_manifest_over_the_limit_is_refused()
    {
        using var server = new FakeRelease();
        server.Add($"/v{Version}/contrepoint-manifest.json", new byte[1024 * 1024 + 1]);
        using var installer = new AppInstaller(Version, _root, server.BaseUrl, _ => { }, hasDesktopRuntime: () => false);

        var result = await installer.ProvideAsync("wpf", (_, _) => Task.FromResult(AppChoice.Download), (_, _) => Task.FromResult(false), CancellationToken.None);

        Assert.Equal(AppProvision.Failed, result.Outcome);
        Assert.Contains("too large", result.Message);
    }

    [Fact]
    public async Task An_unreachable_release_is_named_and_own_and_cancel_answers_are_remembered_or_not()
    {
        using var server = new FakeRelease(); // serves nothing: 404
        using var installer = new AppInstaller(Version, _root, server.BaseUrl, _ => { }, hasDesktopRuntime: () => false);
        var failed = await installer.ProvideAsync("wpf", (_, _) => Task.FromResult(AppChoice.Download), (_, _) => Task.FromResult(false), CancellationToken.None);
        Assert.Equal(AppProvision.Failed, failed.Outcome);
        Assert.Contains("Could not reach the release", failed.Message);

        byte[] zip = Zip(("Contrepoint.Godot.exe", "exe"));
        server.Add($"/v{Version}/contrepoint-manifest.json", Encoding.UTF8.GetBytes(Manifest(Version, FileEntry("contrepoint-godot-win-x64-0.9.0.zip", "app-godot", zip))));

        int asked = 0;
        Task<AppChoice> Ask(AppChoice choice)
        {
            asked++;
            return Task.FromResult(choice);
        }
        Assert.Equal(AppProvision.Cancelled, (await installer.ProvideAsync("godot", (_, _) => Ask(AppChoice.Cancel), (_, _) => Task.FromResult(true), CancellationToken.None)).Outcome);
        Assert.Equal(AppProvision.Cancelled, (await installer.ProvideAsync("godot", (_, _) => Ask(AppChoice.UseOwn), (_, _) => Task.FromResult(false), CancellationToken.None)).Outcome);
        Assert.Equal(AppProvision.UsingOwn, (await installer.ProvideAsync("godot", (_, _) => Ask(AppChoice.UseOwn), (_, _) => Task.FromResult(true), CancellationToken.None)).Outcome);
        Assert.Equal(AppProvision.Declined, (await installer.ProvideAsync("godot", (_, _) => Ask(AppChoice.Download), (_, _) => Task.FromResult(true), CancellationToken.None)).Outcome);
        Assert.Equal(3, asked);

        // The answer is per version.
        using var next = new AppInstaller("1.0.0", _root, server.BaseUrl, _ => { }, hasDesktopRuntime: () => false);
        Assert.Equal(AppProvision.Failed, (await next.ProvideAsync("godot", (_, _) => Ask(AppChoice.Download), (_, _) => Task.FromResult(true), CancellationToken.None)).Outcome);
    }

    [Fact]
    public void The_launcher_takes_a_downloaded_app_after_the_settings_and_development_paths()
    {
        string downloaded = Path.Combine(_root, "dl", "Contrepoint.Wpf.exe");
        string? FindDownloaded(string host) => host == "wpf" ? downloaded : Path.Combine(_root, "dl", "Contrepoint.Godot.exe");
        var settings = new BrainSettings();
        var launcher = new BrainLauncher(() => settings, null, null, _ => { }, _ => null, FindDownloaded);

        Assert.Equal(downloaded, launcher.Resolve()?.Executable);
        string configured = Path.Combine(_root, "own.exe");
        File.WriteAllText(configured, "");
        settings = new BrainSettings(BrainExecutablePath: configured);
        Assert.Equal(configured, launcher.Resolve()?.Executable);

        settings = new BrainSettings(BrainHost: "godot");
        Assert.Equal("godot", launcher.Host);
        var godot = launcher.Resolve();
        Assert.Equal(Path.Combine(_root, "dl", "Contrepoint.Godot.exe"), godot?.Executable);
        Assert.Equal(new[] { "--", BrainLauncher.GodotBrainArg }, godot?.Arguments);
    }

    /// <summary>A release on http://localhost: fixed answers and redirects, counting requests.</summary>
    private sealed class FakeRelease : IDisposable
    {
        private readonly HttpListener _listener = new();
        private readonly Dictionary<string, byte[]> _files = new();
        private readonly Dictionary<string, string> _redirects = new();
        private int _requests;

        public FakeRelease()
        {
            var probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            int port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
            BaseUrl = $"http://localhost:{port}";
            _listener.Prefixes.Add(BaseUrl + "/");
            _listener.Start();
            _ = ServeAsync();
        }

        public string BaseUrl { get; }

        public int Requests => Volatile.Read(ref _requests);

        public void Add(string path, byte[] bytes)
        {
            lock (_files) _files[path] = bytes;
        }

        public void Redirect(string path, string to)
        {
            lock (_files) _redirects[path] = to;
        }

        private async Task ServeAsync()
        {
            while (_listener.IsListening)
            {
                HttpListenerContext context;
                try
                {
                    context = await _listener.GetContextAsync();
                }
                catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException or InvalidOperationException)
                {
                    return;
                }
                Interlocked.Increment(ref _requests);
                string path = context.Request.Url!.AbsolutePath;
                byte[]? body;
                string? redirect;
                lock (_files)
                {
                    _files.TryGetValue(path, out body);
                    _redirects.TryGetValue(path, out redirect);
                }
                try
                {
                    if (redirect != null)
                    {
                        context.Response.StatusCode = 302;
                        context.Response.RedirectLocation = redirect;
                    }
                    else if (body != null)
                    {
                        context.Response.ContentLength64 = body.Length;
                        await context.Response.OutputStream.WriteAsync(body);
                    }
                    else
                    {
                        context.Response.StatusCode = 404;
                    }
                    context.Response.Close();
                }
                catch (HttpListenerException)
                {
                }
            }
        }

        public void Dispose() => _listener.Close();
    }
}
