using System.ComponentModel;
using System.Diagnostics;
using System.Formats.Tar;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Serilog;

namespace WonderBuild.Core.Audio.Phonon;

/// <summary>Phonon could not be installed or could not speak. The message is a sentence for the user.</summary>
public sealed class PhononException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>Phonon on this computer: a local English voice, installed only when the user asks.</summary>
public interface IPhononVoice
{
    /// <summary>Why it cannot run on this computer (a sentence for the user), or null when it should.</summary>
    string? UnsupportedReason { get; }

    bool IsInstalled { get; }

    /// <summary>The bytes an install downloads.</summary>
    long DownloadSize { get; }

    /// <summary>Downloads, checks and tries it. <paramref name="progress"/> gets the bytes downloaded so far.</summary>
    /// <exception cref="PhononException">Nothing was installed; the message says why.</exception>
    Task InstallAsync(IProgress<long>? progress, CancellationToken ct);

    /// <exception cref="PhononException">It is in use, or its files cannot be deleted.</exception>
    void Remove();

    /// <summary>Writes <paramref name="text"/>, spoken by <paramref name="voice"/>, to <paramref name="output"/> as WAV.</summary>
    /// <exception cref="PhononException">The program could not be started or failed.</exception>
    Task SpeakAsync(string text, string voice, Stream output, CancellationToken ct);
}

/// <summary>
/// Keeps Gradium's ptts program and the Phonon model in one folder of the app's data, and runs the program once for each
/// text: it reads a file, writes a WAV and exits. Nothing is installed in the system.
/// </summary>
public sealed class PhononVoice : IPhononVoice
{
    private const string StagingSuffix = ".partial";
    private const string TrialText = "Phonon is ready.";
    private const int BufferSize = 81920;
    // Measured on 4 cores with 8 threads: one thread for each core is twice as fast as one for each logical processor.
    private const int MaxThreads = 4;
    private static readonly TimeSpan StallLimit = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan SpeakLimit = TimeSpan.FromMinutes(3);

    private readonly string _root;
    private readonly string _folder;
    private readonly PhononFile? _archive;
    private readonly IReadOnlyList<PhononFile> _files;
    private readonly Func<HttpMessageHandler> _network;
    private readonly Func<ProcessStartInfo, CancellationToken, Task<(int ExitCode, string Error)>> _run;

    public PhononVoice()
        : this(
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Contrepoint", "Models", "Phonon"),
            PhononFiles.UnsupportedReason(),
            PhononFiles.ProgramFor(PhononFiles.CurrentSystem, System.Runtime.InteropServices.RuntimeInformation.OSArchitecture),
            PhononFiles.Shared,
            () => new SocketsHttpHandler(),
            RunAsync)
    {
    }

    /// <summary>Tests replace the folder, the files, the network and the program.</summary>
    internal PhononVoice(
        string root, string? unsupportedReason, PhononFile? archive, IReadOnlyList<PhononFile> files, Func<HttpMessageHandler> network,
        Func<ProcessStartInfo, CancellationToken, Task<(int ExitCode, string Error)>> run)
    {
        _root = root;
        _folder = Path.Combine(root, PhononFiles.Version);
        UnsupportedReason = unsupportedReason;
        _archive = archive;
        _files = files;
        _network = network;
        _run = run;
    }

    public string? UnsupportedReason { get; }

    public long DownloadSize => (_archive?.Size ?? 0) + _files.Sum(file => file.Size);

    private static string ProgramName => OperatingSystem.IsWindows() ? "ptts.exe" : "ptts";

    // The folder appears only when complete (InstallAsync moves it into place), but an antivirus can take a file out later.
    public bool IsInstalled => File.Exists(Path.Combine(_folder, ProgramName)) && _files.All(file => File.Exists(PlaceOf(_folder, file)));

    private static string PlaceOf(string folder, PhononFile file) => Path.Combine(folder, file.Path.Replace('/', Path.DirectorySeparatorChar));

    public async Task InstallAsync(IProgress<long>? progress, CancellationToken ct)
    {
        if (UnsupportedReason != null || _archive == null) throw new PhononException(UnsupportedReason ?? "There is no Phonon program for this system.");
        if (IsInstalled) return;

        string staging = Path.Combine(_root, $"{Guid.NewGuid():N}{StagingSuffix}");
        try
        {
            Directory.CreateDirectory(staging);
            DeleteAbandonedDownloads();
            using (var http = new HttpClient(_network()) { Timeout = Timeout.InfiniteTimeSpan })
            {
                long done = 0;
                foreach (var file in _files.Prepend(_archive))
                {
                    await DownloadAsync(http, file, PlaceOf(staging, file), done, progress, ct).ConfigureAwait(false);
                    done += file.Size;
                }
            }
            await ExtractProgramAsync(PlaceOf(staging, _archive), Path.Combine(staging, ProgramName), ct).ConfigureAwait(false);
            File.Delete(PlaceOf(staging, _archive));
            await MoveIntoPlaceAsync(staging, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            throw new PhononException($"Phonon could not be installed: {ex.Message}", ex);
        }
        finally
        {
            DeleteFolder(staging);
        }

        // Tried now, so that a slow first scan by an antivirus, or its refusal, comes here and not at the first Read.
        try
        {
            await SpeakAsync(TrialText, PhononFiles.DefaultVoice, Stream.Null, ct).ConfigureAwait(false);
        }
        catch
        {
            DeleteFolder(_folder);
            throw;
        }
        Log.Information("[Phonon] Installed version {Version} in {Folder}", PhononFiles.Version, _folder);
    }

    // INVARIANT: the size and the hash are checked while the file arrives, before anything uses it.
    private static async Task DownloadAsync(HttpClient http, PhononFile file, string path, long before, IProgress<long>? progress, CancellationToken ct)
    {
        string host = new Uri(file.Url).Host;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var stall = CancellationTokenSource.CreateLinkedTokenSource(ct);
        stall.CancelAfter(StallLimit);
        try
        {
            using var response = await http.GetAsync(file.Url, HttpCompletionOption.ResponseHeadersRead, stall.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) throw new PhononException($"The download from {host} was refused (HTTP {(int)response.StatusCode}).");

            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using var source = await response.Content.ReadAsStreamAsync(stall.Token).ConfigureAwait(false);
            await using var target = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, BufferSize, useAsync: true);
            var buffer = new byte[BufferSize];
            long size = 0;
            int read;
            while ((read = await source.ReadAsync(buffer, stall.Token).ConfigureAwait(false)) > 0)
            {
                stall.CancelAfter(StallLimit);
                size += read;
                if (size > file.Size) break;
                hash.AppendData(buffer, 0, read);
                await target.WriteAsync(buffer.AsMemory(0, read), stall.Token).ConfigureAwait(false);
                progress?.Report(before + size);
            }
            if (size < file.Size) throw new PhononException($"The download from {host} broke off. Try again.");
            if (size > file.Size || !Convert.ToHexString(hash.GetHashAndReset()).Equals(file.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                throw new PhononException($"{Path.GetFileName(new Uri(file.Url).LocalPath)} from {host} is not the file this version of Contrepoint expects, so it was not installed.");
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new PhononException($"{host} sent nothing for {StallLimit.TotalSeconds:0} seconds. Try again.");
        }
        catch (HttpRequestException ex)
        {
            throw new PhononException($"The download from {host} failed: {ex.Message}", ex);
        }
    }

    /// <summary>Takes only the program out of the archive, whatever folder it is in there.</summary>
    private static async Task ExtractProgramAsync(string archive, string program, CancellationToken ct)
    {
        if (archive.EndsWith(".zip", StringComparison.Ordinal))
        {
            using var zip = ZipFile.OpenRead(archive);
            var entry = zip.Entries.FirstOrDefault(e => e.Name == ProgramName) ?? throw new InvalidDataException("the archive has no program.");
            entry.ExtractToFile(program);
            return;
        }

        await using var file = File.OpenRead(archive);
        await using var unzipped = new GZipStream(file, CompressionMode.Decompress);
        await using var tar = new TarReader(unzipped);
        while (await tar.GetNextEntryAsync(cancellationToken: ct).ConfigureAwait(false) is { } entry)
        {
            if (entry.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile) || entry.Name.Split('/')[^1] != ProgramName) continue;
            await entry.ExtractToFileAsync(program, overwrite: false, ct).ConfigureAwait(false);
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(program, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
            return;
        }
        throw new InvalidDataException("the archive has no program.");
    }

    private async Task MoveIntoPlaceAsync(string staging, CancellationToken ct)
    {
        DeleteFolder(_folder); // what is left of an install that lost a file
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                Directory.Move(staging, _folder);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && attempt < 20)
            {
                if (IsInstalled) return; // the other app installed it meanwhile
                await Task.Delay(TimeSpan.FromMilliseconds(250), ct).ConfigureAwait(false); // an antivirus still holds a new file
            }
        }
    }

    /// <summary>Downloads an app that was closed in the middle left behind; a day old, so not one the other app is making.</summary>
    private void DeleteAbandonedDownloads()
    {
        foreach (string folder in Directory.EnumerateDirectories(_root, "*" + StagingSuffix))
        {
            if (Directory.GetCreationTimeUtc(folder) < DateTime.UtcNow.AddDays(-1)) DeleteFolder(folder);
        }
    }

    private static bool DeleteFolder(string folder)
    {
        try
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warning(ex, "[Phonon] Could not delete {Folder}", folder);
            return false;
        }
    }

    public void Remove()
    {
        if (!DeleteFolder(_folder)) throw new PhononException("Phonon's files are in use. Stop the reading, then remove it again.");
    }

    public async Task SpeakAsync(string text, string voice, Stream output, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(output);
        // On Linux and macOS this folder is the user's alone: the text is not for others on the computer.
        string work = Directory.CreateTempSubdirectory("contrepoint-read-").FullName;
        try
        {
            string input = Path.Combine(work, "text.txt"), wav = Path.Combine(work, "speech.wav");
            await File.WriteAllTextAsync(input, text, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), ct).ConfigureAwait(false);
            var (exitCode, error) = await _run(StartInfo(voice, input, wav), ct).ConfigureAwait(false);
            if (exitCode != 0)
            {
                if (!error.Contains("nothing to synthesize", StringComparison.OrdinalIgnoreCase)) throw new PhononException($"Phonon could not read this: {error}");
                await output.WriteAsync(Silence(), ct).ConfigureAwait(false); // only signs, such as "---" or an emoji
                return;
            }
            await using var spoken = File.OpenRead(wav);
            await spoken.CopyToAsync(output, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new PhononException($"Phonon's sound file could not be written or read: {ex.Message}", ex);
        }
        finally
        {
            DeleteFolder(work);
        }
    }

    private ProcessStartInfo StartInfo(string voice, string input, string wav)
    {
        var info = new ProcessStartInfo(Path.Combine(_folder, ProgramName))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardErrorEncoding = Encoding.UTF8,
            WorkingDirectory = _folder,
        };
        int threads = Math.Clamp(Environment.ProcessorCount / 2, 1, MaxThreads);
        string known = PhononFiles.Voices.Any(v => v.Name == voice) ? voice : PhononFiles.DefaultVoice;
        string[] arguments =
        [
            "--model", Path.Combine(_folder, PhononFiles.ModelFolder), "--lang", "en", "--quant", "q8", "--device", "cpu",
            "--threads", threads.ToString(System.Globalization.CultureInfo.InvariantCulture),
            "--voice", Path.Combine(_folder, PhononFiles.VoicesFolder, known + ".safetensors"), "--file", input, "--output", wav,
        ];
        foreach (string argument in arguments) info.ArgumentList.Add(argument);
        info.Environment["HF_HUB_OFFLINE"] = "1"; // everything is here: it never goes online
        info.Environment["RUST_LOG"] = "error";
        info.Environment["NO_COLOR"] = "1";
        return info;
    }

    /// <summary>Runs the program to its end and returns its exit code and the last line it reported.</summary>
    internal static async Task<(int ExitCode, string Error)> RunAsync(ProcessStartInfo info, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        Process process;
        try
        {
            process = Process.Start(info) ?? throw new PhononException("Phonon's program could not be started.");
        }
        catch (Win32Exception ex)
        {
            throw new PhononException($"Phonon's program could not be started: {ex.Message}. An antivirus program or a rule on this computer may block it.", ex);
        }

        using (process)
        using (var limit = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            limit.CancelAfter(SpeakLimit);
            var output = process.StandardOutput.ReadToEndAsync(CancellationToken.None);
            var error = process.StandardError.ReadToEndAsync(CancellationToken.None);
            try
            {
                await process.WaitForExitAsync(limit.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                await StopAsync(process).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                throw new PhononException($"Phonon did not finish within {SpeakLimit.TotalMinutes:0} minutes.");
            }
            await output.ConfigureAwait(false);
            return (process.ExitCode, LastLine(await error.ConfigureAwait(false)));
        }
    }

    private static async Task StopAsync(Process process)
    {
        try
        {
            process.Kill();
            await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false); // it lets go of its files
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
        {
            // It ended by itself meanwhile.
        }
    }

    // INVARIANT: only the last line: the lines before it can repeat the text, which does not belong in a log or a dialog.
    internal static string LastLine(string error)
    {
        string line = error.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault() ?? "it ended with an error.";
        line = line.StartsWith("Error: ", StringComparison.Ordinal) ? line["Error: ".Length..] : line;
        return line.Length <= 300 ? line : line[..300] + "…";
    }

    /// <summary>A tenth of a second of silence, in the program's own format: 24 kHz, mono, 16 bits.</summary>
    private static byte[] Silence()
    {
        const int rate = 24_000, bytes = rate / 10 * 2;
        using var wav = new MemoryStream();
        using var writer = new BinaryWriter(wav);
        writer.Write("RIFF"u8);
        writer.Write(36 + bytes);
        writer.Write("WAVEfmt "u8);
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)1);
        writer.Write(rate);
        writer.Write(rate * 2);
        writer.Write((short)2);
        writer.Write((short)16);
        writer.Write("data"u8);
        writer.Write(bytes);
        writer.Write(new byte[bytes]);
        return wav.ToArray();
    }
}
