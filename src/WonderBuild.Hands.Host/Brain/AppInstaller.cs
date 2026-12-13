using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace WonderBuild.Hands.Host.Brain;

/// <summary>What the user answered to the download question.</summary>
public enum AppChoice
{
    Download,
    UseOwn,
    Cancel,
}

/// <summary>How getting the app ended.</summary>
public enum AppProvision
{
    /// <summary>Downloaded (or already there); <see cref="AppProvisionResult.Executable"/> is the program.</summary>
    Installed,

    /// <summary>The user picked an app they have (the editor stored its path in its settings).</summary>
    UsingOwn,

    /// <summary>The user said before, for this version, that they use their own app: not asked again.</summary>
    Declined,

    /// <summary>Cancelled; nothing remembered.</summary>
    Cancelled,

    /// <summary>Could not get it; <see cref="AppProvisionResult.Message"/> says what failed.</summary>
    Failed,
}

/// <param name="Downloaded">True right after a download whose SHA-256 matched; false when an installed app was found.</param>
public sealed record AppProvisionResult(AppProvision Outcome, string? Executable = null, string? Message = null, bool Downloaded = false);

/// <summary>
/// The download offered to the user: the release, the build, where it comes from and goes, the version it replaces
/// (null for a first install), and the question's text. The full details go to the log (<see cref="LogLines"/>).
/// </summary>
public sealed record AppOffer(AppManifest Manifest, AppReleaseFile File, string FileUrl, string TargetFolder, string Host, string ReleasePage, string? PreviousVersion)
{
    public string Title => AppRelease.OfferTitle(Manifest.Version, PreviousVersion);

    public string Summary => AppRelease.OfferSummary(Manifest, File);

    public IReadOnlyList<string> LogLines => AppRelease.OfferLogLines(Manifest, File, FileUrl, ReleasePage, TargetFolder, PreviousVersion);
}

/// <summary>
/// Gets the app for an editor that has none: asks once per version, downloads the release
/// file for this machine, checks its size and SHA-256 against the manifest before unpacking, unpacks it beside its
/// final folder and moves it into place, and keeps only this version and the one before it. Files live under
/// <c>&lt;storage&gt;\app\&lt;version&gt;\&lt;kind&gt;-&lt;platform&gt;\</c>; the remembered answers in <c>&lt;storage&gt;\app-choices.json</c>.
/// </summary>
public sealed class AppInstaller : IDisposable
{
    public const int MaxRedirects = 5;
    private const long MaxManifestBytes = 1024 * 1024;
    private const string ChoiceDownload = "download";
    private const string ChoiceOwn = "own";

    /// <summary>What to tell the user after a failure.</summary>
    public const string OwnAppHint = "To use an app you have, choose Use an app I have, or set its path in Tools > Options > Contrepoint.";

    private readonly string _storageRoot;
    private readonly string _baseUrl;
    private readonly Action<string> _log;
    private readonly Func<bool> _hasDesktopRuntime;
    private readonly HttpClient _http;

    /// <param name="version">The app version to get: the editor extension's own.</param>
    /// <param name="storageRoot">Where downloaded apps and the remembered answers live.</param>
    /// <param name="baseUrl">The release base address (<see cref="AppRelease.BaseUrl"/>).</param>
    /// <param name="handler">The HTTP handler; it must not follow redirects itself (they are checked here). Owned by this installer.</param>
    public AppInstaller(string version, string storageRoot, string baseUrl, Action<string> log, Func<bool>? hasDesktopRuntime = null, HttpMessageHandler? handler = null)
    {
        Version = version;
        _storageRoot = storageRoot;
        _baseUrl = baseUrl.TrimEnd('/');
        _log = log;
        _hasDesktopRuntime = hasDesktopRuntime ?? AppRelease.HasDesktopRuntime;
        _http = new HttpClient(handler ?? new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromMinutes(2) };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("Contrepoint-Hands");
    }

    /// <summary>The installer Visual Studio uses: %LOCALAPPDATA%\Contrepoint\VisualStudio, and the release base from the environment.</summary>
    public static AppInstaller ForVisualStudio(string version, Action<string> log) => new(
        version,
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Contrepoint", "VisualStudio"),
        AppRelease.BaseUrl(Environment.GetEnvironmentVariable),
        log);

    public string Version { get; }

    public string AppsRoot => Path.Combine(_storageRoot, "app");

    public string VersionFolder => Path.Combine(AppsRoot, Version);

    private string ChoicesFile => Path.Combine(_storageRoot, "app-choices.json");

    /// <summary>The program of an app already downloaded for this version, or null.</summary>
    public string? FindInstalled(string host)
    {
        foreach (string folder in AppRelease.InstalledFolders(host, _hasDesktopRuntime()))
        {
            if (AppRelease.FindProgram(Path.Combine(VersionFolder, folder), AppRelease.ProgramName(host)) is { } program) return program;
        }
        return null;
    }

    /// <summary>
    /// Gets the app of <paramref name="host"/> ("wpf" or "godot") for this version: the one already downloaded; else,
    /// unless the user said they use their own, asks (once per version) and downloads it. <paramref name="ask"/> shows
    /// the question; <paramref name="pickOwn"/> lets the user pick their own app and store its path (true when done).
    /// </summary>
    public async Task<AppProvisionResult> ProvideAsync(
        string host,
        Func<AppOffer, CancellationToken, Task<AppChoice>> ask,
        Func<string, CancellationToken, Task<bool>> pickOwn,
        CancellationToken ct)
    {
        // One offer at a time: a second Launch while the question or a download is open waits for it, then finds the
        // app it installed instead of starting a second download.
        await _offerGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await ProvideOnceAsync(host, ask, pickOwn, ct).ConfigureAwait(false);
        }
        finally
        {
            _offerGate.Release();
        }
    }

    private readonly SemaphoreSlim _offerGate = new(1, 1);

    private async Task<AppProvisionResult> ProvideOnceAsync(
        string host,
        Func<AppOffer, CancellationToken, Task<AppChoice>> ask,
        Func<string, CancellationToken, Task<bool>> pickOwn,
        CancellationToken ct)
    {
        if (FindInstalled(host) is { } installed) return new AppProvisionResult(AppProvision.Installed, installed);

        string? remembered = GetChoice();
        if (remembered == ChoiceOwn)
        {
            _log($"The app for Contrepoint {Version} is not downloaded: the user uses their own.");
            return new AppProvisionResult(AppProvision.Declined);
        }

        AppOffer offer;
        try
        {
            offer = await PrepareAsync(host, ct).ConfigureAwait(false);
        }
        catch (AppInstallException ex)
        {
            _log($"ERROR: {ex.Message}");
            return new AppProvisionResult(AppProvision.Failed, Message: $"{ex.Message} {OwnAppHint}");
        }

        if (remembered != ChoiceDownload)
        {
            foreach (string line in offer.LogLines) _log(line);
            switch (await ask(offer, ct).ConfigureAwait(false))
            {
                case AppChoice.Download:
                    break; // kept only once the install works, so a failed one asks again next time
                case AppChoice.UseOwn:
                    if (!await pickOwn(host, ct).ConfigureAwait(false)) return new AppProvisionResult(AppProvision.Cancelled);
                    SetChoice(ChoiceOwn);
                    return new AppProvisionResult(AppProvision.UsingOwn);
                default:
                    return new AppProvisionResult(AppProvision.Cancelled);
            }
        }

        try
        {
            var (program, downloaded) = await InstallCoreAsync(offer, ct).ConfigureAwait(false);
            if (remembered != ChoiceDownload) SetChoice(ChoiceDownload);
            RemoveOldVersions();
            return new AppProvisionResult(AppProvision.Installed, program, Downloaded: downloaded);
        }
        catch (AppInstallException ex)
        {
            _log($"ERROR: {ex.Message}");
            return new AppProvisionResult(AppProvision.Failed, Message: $"{ex.Message} {OwnAppHint}");
        }
    }

    /// <summary>Reads this version's manifest and picks the build for this machine.</summary>
    public async Task<AppOffer> PrepareAsync(string host, CancellationToken ct)
    {
        string manifestUrl = AppRelease.ManifestUrl(_baseUrl, Version);
        string json;
        try
        {
            using var response = await GetAsync(manifestUrl, ct).ConfigureAwait(false);
            if (response.Content.Headers.ContentLength > MaxManifestBytes) throw new AppInstallException($"Could not read the release of Contrepoint {Version}: its manifest is too large.");
            json = await ReadLimitedAsync(response.Content, MaxManifestBytes, ct).ConfigureAwait(false)
                ?? throw new AppInstallException($"Could not read the release of Contrepoint {Version}: its manifest is too large.");
        }
        catch (HttpRequestException ex)
        {
            throw Unreachable(manifestUrl, ex.Message, ex);
        }
        catch (TaskCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw Unreachable(manifestUrl, "it timed out", ex);
        }

        var manifest = AppRelease.Parse(json, Version);
        var file = AppRelease.Select(manifest, host, _hasDesktopRuntime())
            ?? throw new AppInstallException($"The release of Contrepoint {Version} has no {(AppRelease.IsGodot(host) ? "cross-platform app (Godot)" : "Windows app (WPF)")} for this computer.");
        return new AppOffer(manifest, file, AppRelease.FileUrl(_baseUrl, Version, file.Name), Path.Combine(VersionFolder, file.FolderName), host,
            AppRelease.ReleasePageUrl(_baseUrl, Version), PreviousVersion());
    }

    /// <summary>
    /// The highest version below this one with a downloaded app in it, or null. A version folder holding no app (only
    /// a partial unpack, or nothing) does not count.
    /// </summary>
    public string? PreviousVersion()
    {
        try
        {
            if (!Directory.Exists(AppsRoot)) return null;
            var withApp = Directory.GetDirectories(AppsRoot).Where(HasApp).Select(Path.GetFileName);
            return AppRelease.HighestOlderVersion(withApp, Version);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log($"Could not look for an older app: {ex.Message}");
            return null;
        }
    }

    /// <summary>Whether a version folder holds an app: a folder that is not a partial unpack.</summary>
    private static bool HasApp(string versionFolder)
    {
        try
        {
            return Directory.GetDirectories(versionFolder).Any(app => !Path.GetFileName(app).StartsWith(".partial-", StringComparison.Ordinal));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Reads text of at most <paramref name="maxBytes"/> bytes, or null when there is more.</summary>
    private static async Task<string?> ReadLimitedAsync(HttpContent content, long maxBytes, CancellationToken ct)
    {
        using var stream = await content.ReadAsStreamAsync().ConfigureAwait(false);
        using var buffer = new MemoryStream();
        var chunk = new byte[16 * 1024];
        int read;
        while ((read = await stream.ReadAsync(chunk, 0, chunk.Length, ct).ConfigureAwait(false)) > 0)
        {
            if (buffer.Length + read > maxBytes) return null;
            buffer.Write(chunk, 0, read);
        }
        return Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length).TrimStart('\uFEFF');
    }

    /// <summary>
    /// Downloads the offered file beside its folder, checks its size and SHA-256, unpacks it into a partial folder and
    /// moves that into place. When another window got there first, its folder is used. Returns the program.
    /// </summary>
    public async Task<string> InstallAsync(AppOffer offer, CancellationToken ct) => (await InstallCoreAsync(offer, ct).ConfigureAwait(false)).Program;

    /// <summary><see cref="InstallAsync"/>, and whether this call downloaded and verified the file (false when it was there).</summary>
    private async Task<(string Program, bool Downloaded)> InstallCoreAsync(AppOffer offer, CancellationToken ct)
    {
        string program = AppRelease.ProgramName(offer.Host);
        if (AppRelease.FindProgram(offer.TargetFolder, program) is { } existing) return (existing, false);

        bool createdVersionFolder = !Directory.Exists(VersionFolder);
        try
        {
            Directory.CreateDirectory(VersionFolder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new AppInstallException($"The app folder {VersionFolder} could not be created: {ex.Message}", ex);
        }
        string token = Guid.NewGuid().ToString("N").Substring(0, 8);
        string download = Path.Combine(VersionFolder, $".download-{token}.zip");
        string partial = Path.Combine(VersionFolder, $".partial-{token}");
        try
        {
            await DownloadAsync(offer, download, ct).ConfigureAwait(false);
            Verify(offer.File, download);
            foreach (string line in AppRelease.VerifiedLogLines(offer.Manifest, offer.File, offer.FileUrl)) _log(line);
            Unpack(offer.File, download, partial);
            if (AppRelease.FindProgram(partial, program) == null) throw new AppInstallException($"The downloaded file {offer.File.Name} has no {program}.");

            try
            {
                // A folder left without its program (removed by antivirus or by hand) would block every install: replace it.
                if (Directory.Exists(offer.TargetFolder) && AppRelease.FindProgram(offer.TargetFolder, program) == null)
                {
                    _log($"The app folder {offer.TargetFolder} has no {program}; replacing it.");
                    Directory.Delete(offer.TargetFolder, recursive: true);
                }

                Directory.Move(partial, offer.TargetFolder);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Another window may have installed it first; otherwise the folder could not be replaced (a file in use,
                // e.g. scanned by antivirus, or no access), which the user is told instead of the install failing silently.
                if (AppRelease.FindProgram(offer.TargetFolder, program) is { } installed)
                {
                    _log($"Another window installed {offer.TargetFolder} first; using it.");
                    return (installed, true);
                }
                throw new AppInstallException($"The app could not be put in {offer.TargetFolder}: {ex.Message}", ex);
            }

            return (AppRelease.FindProgram(offer.TargetFolder, program)
                ?? throw new AppInstallException($"The app folder {offer.TargetFolder} has no {program}."), true);
        }
        finally
        {
            TryDelete(download);
            TryDeleteFolder(partial);
            if (createdVersionFolder && Directory.Exists(VersionFolder) && !Directory.EnumerateFileSystemEntries(VersionFolder).Any()) TryDeleteFolder(VersionFolder);
        }
    }

    /// <summary>Keeps this version and the highest one below it; deletes other version folders (never this one).</summary>
    public void RemoveOldVersions()
    {
        if (!Directory.Exists(AppsRoot)) return;
        var folders = Directory.GetDirectories(AppsRoot).Select(Path.GetFileName).ToList();
        foreach (string version in AppRelease.VersionsToRemove(folders, Version, v => HasApp(Path.Combine(AppsRoot, v))))
        {
            if (version == Version) continue;
            _log($"Removing the app of Contrepoint {version}.");
            TryDeleteFolder(Path.Combine(AppsRoot, version));
        }
    }

    public void Dispose()
    {
        _http.Dispose();
        _offerGate.Dispose();
    }

    private async Task DownloadAsync(AppOffer offer, string path, CancellationToken ct)
    {
        _log($"Downloading {offer.FileUrl} ({AppRelease.FormatSize(offer.File.Size)}) to {offer.TargetFolder}.");
        try
        {
            using var response = await GetAsync(offer.FileUrl, ct).ConfigureAwait(false);
            using var source = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
            using var target = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true);
            var buffer = new byte[81920];
            long total = 0;
            int lastReported = -1;
            int read;
            while ((read = await source.ReadAsync(buffer, 0, buffer.Length, ct).ConfigureAwait(false)) > 0)
            {
                total += read;
                if (total > offer.File.Size) throw new AppInstallException($"The downloaded file {offer.File.Name} is larger than its {offer.File.Size} bytes in the manifest; it was deleted.");
                await target.WriteAsync(buffer, 0, read, ct).ConfigureAwait(false);
                int percent = offer.File.Size == 0 ? 100 : (int)(total * 100 / offer.File.Size);
                if (percent / 10 > lastReported / 10)
                {
                    lastReported = percent;
                    _log($"Downloading the app: {percent}%");
                }
            }
        }
        catch (HttpRequestException ex)
        {
            throw Unreachable(offer.FileUrl, ex.Message, ex);
        }
        catch (TaskCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw Unreachable(offer.FileUrl, "it timed out", ex);
        }
        catch (IOException ex)
        {
            throw new AppInstallException($"Could not download {offer.File.Name}: {ex.Message}", ex);
        }
    }

    private static void Verify(AppReleaseFile file, string path)
    {
        long size = new FileInfo(path).Length;
        if (size != file.Size) throw new AppInstallException($"The downloaded file {file.Name} has {size} bytes, not the {file.Size} in the manifest; it was deleted.");
        string actual;
        using (var sha = SHA256.Create())
        using (var stream = File.OpenRead(path))
        {
            actual = Hex(sha.ComputeHash(stream));
        }
        if (actual != file.Sha256) throw new AppInstallException($"The downloaded file {file.Name} does not match its checksum (expected SHA-256 {file.Sha256}, got {actual}); it was deleted.");
    }

    /// <summary>Unpacks entry by entry, refusing any entry that would land outside the folder.</summary>
    private static void Unpack(AppReleaseFile file, string zip, string folder)
    {
        try
        {
            string root = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            Directory.CreateDirectory(root);
            using var archive = ZipFile.OpenRead(zip);
            foreach (var entry in archive.Entries)
            {
                string destination = Path.GetFullPath(Path.Combine(root, entry.FullName));
                if (!destination.StartsWith(root, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException($"the entry {entry.FullName} points outside its folder");
                if (entry.FullName.EndsWith("/", StringComparison.Ordinal) || entry.FullName.EndsWith("\\", StringComparison.Ordinal))
                {
                    Directory.CreateDirectory(destination);
                    continue;
                }
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                entry.ExtractToFile(destination, overwrite: false);
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            throw new AppInstallException($"The downloaded file {file.Name} could not be unpacked: {ex.Message}", ex);
        }
    }

    /// <summary>GET with redirects checked here: at most <see cref="MaxRedirects"/>, each to an allowed address.</summary>
    private async Task<HttpResponseMessage> GetAsync(string url, CancellationToken ct)
    {
        var current = new Uri(url);
        for (int redirects = 0; ; redirects++)
        {
            if (!AppRelease.IsAllowedUrl(current)) throw new AppInstallException($"Could not reach the release: {current} is not an HTTPS address.");
            var response = await _http.GetAsync(current, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            int status = (int)response.StatusCode;
            if (status is 301 or 302 or 303 or 307 or 308)
            {
                var location = response.Headers.Location;
                response.Dispose();
                if (location == null) throw Unreachable(url, $"a redirect from {current} has no address", null);
                if (redirects >= MaxRedirects) throw Unreachable(url, $"more than {MaxRedirects} redirects", null);
                current = location.IsAbsoluteUri ? location : new Uri(current, location);
                continue;
            }
            if (!response.IsSuccessStatusCode)
            {
                string reason = response.StatusCode == HttpStatusCode.NotFound ? "(not found)" : response.ReasonPhrase ?? "";
                response.Dispose();
                throw Unreachable(url, $"HTTP {status} {reason}".TrimEnd(), null);
            }
            return response;
        }
    }

    private AppInstallException Unreachable(string url, string why, Exception? inner) =>
        new($"Could not reach the release of Contrepoint {Version} ({url}): {why}.", inner);

    private string? GetChoice()
    {
        var choices = ReadChoices();
        return choices.TryGetValue(Version, out string? choice) ? choice : null;
    }

    private void SetChoice(string choice)
    {
        var choices = ReadChoices();
        choices[Version] = choice;
        try
        {
            Directory.CreateDirectory(_storageRoot);
            File.WriteAllText(ChoicesFile, JsonSerializer.Serialize(choices, new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log($"Could not remember the app choice: {ex.Message}");
        }
    }

    private Dictionary<string, string> ReadChoices()
    {
        try
        {
            if (File.Exists(ChoicesFile)) return JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(ChoicesFile)) ?? new();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            _log($"Could not read the remembered app choices: {ex.Message}");
        }
        return new Dictionary<string, string>();
    }

    private static string Hex(byte[] bytes)
    {
        var text = new StringBuilder(bytes.Length * 2);
        foreach (byte b in bytes) text.Append(b.ToString("x2"));
        return text.ToString();
    }

    private void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log($"Could not delete {path}: {ex.Message}");
        }
    }

    private void TryDeleteFolder(string path)
    {
        try
        {
            if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log($"Could not delete {path}: {ex.Message}");
        }
    }
}
