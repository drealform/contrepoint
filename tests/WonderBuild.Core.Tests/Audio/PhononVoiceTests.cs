using System.Diagnostics;
using System.Formats.Tar;
using System.IO.Compression;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using WonderBuild.Core.Audio.Phonon;
using Cpu = System.Runtime.InteropServices.Architecture;

namespace WonderBuild.Core.Tests.Audio;

public sealed class PhononVoiceTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("phonon-test-").FullName;
    private readonly Dictionary<string, byte[]> _server = [];
    private readonly List<ProcessStartInfo> _runs = [];
    private Func<ProcessStartInfo, (int, string)> _program = info =>
    {
        File.WriteAllText(info.ArgumentList[info.ArgumentList.IndexOf("--output") + 1], "sound");
        return (0, "");
    };

    private static string ProgramName => OperatingSystem.IsWindows() ? "ptts.exe" : "ptts";

    [Theory]
    [InlineData(".zip")]
    [InlineData(".tar.gz")]
    public async Task Install_KeepsOnlyTheProgramAndTheFiles_AndTriesIt(string archive)
    {
        var phonon = NewPhonon(archive);
        var progress = new Progress();

        await phonon.InstallAsync(progress, CancellationToken.None);

        Assert.True(phonon.IsInstalled);
        string folder = Assert.Single(Directory.GetDirectories(_root));
        Assert.Equal("the program", File.ReadAllText(Path.Combine(folder, ProgramName)));
        Assert.Equal(new[] { ProgramName, "config.json" }.Order(), Directory.GetFiles(folder, "*", SearchOption.AllDirectories).Select(Path.GetFileName).Order());
        Assert.Equal(phonon.DownloadSize, progress.Last);
        Assert.Single(_runs);
        // Only Windows gets a .zip, and it has no such mark.
        if (!OperatingSystem.IsWindows() && archive == ".tar.gz") Assert.True(File.GetUnixFileMode(Path.Combine(folder, ProgramName)).HasFlag(UnixFileMode.UserExecute));

        phonon.Remove();
        Assert.False(phonon.IsInstalled);
        Assert.Empty(Directory.GetDirectories(_root));
    }

    [Theory]
    [InlineData("the modeL", "is not the file")] // same size, other content
    [InlineData("the model and more", "is not the file")]
    [InlineData("the", "broke off")]
    [InlineData(null, "refused (HTTP 404)")]
    public async Task AFileThatIsNotTheExpectedOne_InstallsNothing(string? served, string reason)
    {
        var phonon = NewPhonon();
        if (served == null) _server.Remove("https://models.test/config.json");
        else _server["https://models.test/config.json"] = Encoding.UTF8.GetBytes(served);

        var error = await Assert.ThrowsAsync<PhononException>(() => phonon.InstallAsync(null, CancellationToken.None));

        Assert.Contains(reason, error.Message);
        AssertNothingInstalled(phonon);
        Assert.Empty(_runs);
    }

    [Fact]
    public async Task AProgramThatCannotRunHere_IsNotKept()
    {
        _program = _ => throw new PhononException("blocked");
        var phonon = NewPhonon();

        Assert.Equal("blocked", (await Assert.ThrowsAsync<PhononException>(() => phonon.InstallAsync(null, CancellationToken.None))).Message);

        AssertNothingInstalled(phonon);
    }

    [Fact]
    public async Task ACancelledInstall_LeavesNothing()
    {
        using var cancel = new CancellationTokenSource();
        var phonon = NewPhonon();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => phonon.InstallAsync(new Progress(cancel.Cancel), cancel.Token));

        AssertNothingInstalled(phonon);
    }

    [Fact]
    public async Task AnUnsupportedSystem_SaysWhy()
    {
        var phonon = NewPhonon(unsupported: "Not here.");

        Assert.Equal("Not here.", (await Assert.ThrowsAsync<PhononException>(() => phonon.InstallAsync(null, CancellationToken.None))).Message);
    }

    [Fact]
    public async Task Speak_GivesTheTextInAFile_OfflineAndWithAKnownVoice()
    {
        string? text = null;
        _program = info =>
        {
            text = File.ReadAllText(info.ArgumentList[info.ArgumentList.IndexOf("--file") + 1]);
            File.WriteAllText(info.ArgumentList[info.ArgumentList.IndexOf("--output") + 1], "sound");
            return (0, "");
        };
        using var output = new MemoryStream();

        await NewPhonon().SpeakAsync("--help \"quoted\" ünï", "../../evil", output, CancellationToken.None);

        var run = Assert.Single(_runs);
        Assert.Equal("sound", Encoding.UTF8.GetString(output.ToArray()));
        Assert.Equal("--help \"quoted\" ünï", text);
        Assert.DoesNotContain(run.ArgumentList, argument => argument.Contains("quoted") || argument.Contains("evil"));
        Assert.Equal("1", run.Environment["HF_HUB_OFFLINE"]);
        Assert.False(File.Exists(run.ArgumentList[run.ArgumentList.IndexOf("--file") + 1])); // the text does not stay behind
    }

    [Fact]
    public async Task ATextWithoutWords_IsAShortSilence()
    {
        _program = _ => (1, "nothing to synthesize: the text is empty");
        using var output = new MemoryStream();

        await NewPhonon().SpeakAsync("---", "Harper", output, CancellationToken.None);

        var wav = output.ToArray();
        Assert.Equal("RIFF", Encoding.ASCII.GetString(wav, 0, 4));
        Assert.Equal(wav.Length - 8, BitConverter.ToInt32(wav, 4));
        Assert.Equal(wav.Length - 44, BitConverter.ToInt32(wav, 40));
    }

    [Fact]
    public void OnlyTheLastLineOfAnError_IsShown() =>
        Assert.Equal("no checkpoint", PhononVoice.LastLine("INFO normalizing the user's secret text\nError: no checkpoint\n"));

    [Fact]
    public async Task AProgramThatDoesNotStart_IsAReadableError()
    {
        var error = await Assert.ThrowsAsync<PhononException>(() =>
            PhononVoice.RunAsync(new ProcessStartInfo(Path.Combine(_root, "missing")) { RedirectStandardError = true, RedirectStandardOutput = true }, CancellationToken.None));

        Assert.Contains("could not be started", error.Message);
    }

    [Fact]
    public void EverySystemWithAProgram_GetsItsOwnArchive()
    {
        var archives = new[]
        {
            PhononFiles.ProgramFor(OSPlatform.Windows, Cpu.X64), PhononFiles.ProgramFor(OSPlatform.Linux, Cpu.X64),
            PhononFiles.ProgramFor(OSPlatform.Linux, Cpu.Arm64), PhononFiles.ProgramFor(OSPlatform.OSX, Cpu.Arm64),
            PhononFiles.ProgramFor(OSPlatform.OSX, Cpu.X64)
        };

        Assert.All(archives, archive => Assert.Contains(PhononFiles.Version, archive!.Url));
        Assert.Equal(5, archives.Select(archive => archive!.Sha256).Distinct().Count());
        Assert.Null(PhononFiles.ProgramFor(OSPlatform.Windows, Cpu.Arm64));
        Assert.All(PhononFiles.Shared, file => Assert.Equal(64, file.Sha256.Length));
        Assert.Contains(PhononFiles.Voices, voice => voice.Name == PhononFiles.DefaultVoice);
    }

    private void AssertNothingInstalled(PhononVoice phonon)
    {
        Assert.False(phonon.IsInstalled);
        Assert.Empty(Directory.GetDirectories(_root));
    }

    private PhononVoice NewPhonon(string archive = ".zip", string? unsupported = null)
    {
        var packed = archive == ".zip" ? Zip() : TarGz();
        _server["https://programs.test/ptts" + archive] = packed;
        _server["https://models.test/config.json"] = "the model"u8.ToArray();
        PhononFile FileOf(string url, string path) => new(url, path, _server[url].Length, Convert.ToHexString(SHA256.HashData(_server[url])));
        return new PhononVoice(_root, unsupported, FileOf("https://programs.test/ptts" + archive, "ptts" + archive),
            [FileOf("https://models.test/config.json", "model/config.json")], () => new Network(_server),
            (info, _) => { _runs.Add(info); return Task.FromResult(_program(info)); });
    }

    private static byte[] Zip()
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, text) in Entries())
            {
                using var writer = new StreamWriter(zip.CreateEntry(name).Open());
                writer.Write(text);
            }
        }
        return stream.ToArray();
    }

    private static byte[] TarGz()
    {
        using var stream = new MemoryStream();
        using (var gzip = new GZipStream(stream, CompressionMode.Compress, leaveOpen: true))
        using (var tar = new TarWriter(gzip))
        {
            foreach (var (name, text) in Entries())
            {
                tar.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, name) { DataStream = new MemoryStream(Encoding.UTF8.GetBytes(text)) });
            }
        }
        return stream.ToArray();
    }

    private static (string, string)[] Entries() => [("ptts-1/README.md", "read me"), ("../outside", "no"), ("ptts-1/" + ProgramName, "the program")];

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private sealed class Progress(Action? onReport = null) : IProgress<long>
    {
        public long Last { get; private set; }

        public void Report(long value)
        {
            Last = value;
            onReport?.Invoke();
        }
    }

    private sealed class Network(Dictionary<string, byte[]> files) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(files.TryGetValue(request.RequestUri!.AbsoluteUri, out var bytes)
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) }
                : new HttpResponseMessage(HttpStatusCode.NotFound));
    }
}
