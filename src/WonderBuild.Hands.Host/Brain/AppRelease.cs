using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace WonderBuild.Hands.Host.Brain;

/// <summary>One file of a release, as contrepoint-manifest.json lists it (scripts/release-manifest.ps1).</summary>
public sealed record AppReleaseFile(string Name, string Kind, string Platform, string? Requires, long Size, string Sha256, string Url)
{
    /// <summary>The folder an unpacked app of this file lives in, under its version folder.</summary>
    public string FolderName => AppRelease.FolderName(Kind, Platform);
}

/// <summary>A release's manifest: its version, where it came from, and its files.</summary>
public sealed record AppManifest(
    int Schema,
    string Version,
    string Tag,
    string Commit,
    string Repository,
    string ReleaseUrl,
    string SourceUrl,
    IReadOnlyList<AppReleaseFile> Files);

/// <summary>Why getting the app failed, worded for the user.</summary>
public sealed class AppInstallException : Exception
{
    public AppInstallException(string message, Exception? inner = null) : base(message, inner) { }
}

/// <summary>
/// The pure part of "the editor downloads the app": reading and checking a release's
/// manifest, choosing the build for this machine, finding the program in an unpacked app, and which old versions go.
/// </summary>
public static class AppRelease
{
    public const string DefaultBaseUrl = "https://github.com/drealform/contrepoint/releases/download";
    public const string BaseUrlEnv = "WB_RELEASE_BASE_URL";
    public const string ManifestName = "contrepoint-manifest.json";
    public const string WindowsPlatform = "win-x64";

    public const string KindWpf = "app-wpf";
    public const string KindWpfSmall = "app-wpf-small";
    public const string KindGodot = "app-godot";

    public const string WpfProgram = "Contrepoint.Wpf.exe";
    public const string GodotProgram = "Contrepoint.Godot.exe";

    private static readonly Regex Sha256Pattern = new("^[0-9a-fA-F]{64}$", RegexOptions.CultureInvariant);
    private static readonly Regex RepositoryPattern = new("^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$", RegexOptions.CultureInvariant);

    public static string FolderName(string kind, string platform) => $"{kind}-{platform}";

    /// <summary>The release base address: <see cref="BaseUrlEnv"/> when set, else the GitHub releases.</summary>
    public static string BaseUrl(Func<string, string?> environment) =>
        (environment(BaseUrlEnv)?.Trim() is { Length: > 0 } custom ? custom : DefaultBaseUrl).TrimEnd('/');

    public static string Tag(string version) => "v" + version;

    public static string ManifestUrl(string baseUrl, string version) => $"{baseUrl.TrimEnd('/')}/{Tag(version)}/{ManifestName}";

    public static string FileUrl(string baseUrl, string version, string name) => $"{baseUrl.TrimEnd('/')}/{Tag(version)}/{Uri.EscapeDataString(name)}";

    /// <summary>HTTPS only; plain HTTP only to this machine (tests).</summary>
    public static bool IsAllowedUrl(Uri url) =>
        url.IsAbsoluteUri
        && (url.Scheme == Uri.UriSchemeHttps
            || (url.Scheme == Uri.UriSchemeHttp && (url.Host == "localhost" || url.Host == "127.0.0.1")));

    /// <summary>Reads a manifest and checks it is the one for <paramref name="expectedVersion"/>; throws <see cref="AppInstallException"/> when not.</summary>
    public static AppManifest Parse(string json, string expectedVersion)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json);
        }
        catch (JsonException ex)
        {
            throw Invalid(expectedVersion, $"it is not JSON ({ex.Message})");
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) throw Invalid(expectedVersion, "it is not an object");
            if (!root.TryGetProperty("schema", out var schema) || schema.ValueKind != JsonValueKind.Number || !schema.TryGetInt32(out int schemaNumber) || schemaNumber != 1)
            {
                throw Invalid(expectedVersion, "its schema is not 1");
            }
            string version = Text(root, "version") ?? throw Invalid(expectedVersion, "it has no version");
            if (version != expectedVersion) throw Invalid(expectedVersion, $"it is for version {version}");
            string repository = Text(root, "repository") ?? "";
            if (!RepositoryPattern.IsMatch(repository) || repository.Contains("..")) throw Invalid(expectedVersion, "its repository is not owner/name");

            if (!root.TryGetProperty("files", out var filesElement) || filesElement.ValueKind != JsonValueKind.Array) throw Invalid(expectedVersion, "it has no files");
            var files = new List<AppReleaseFile>();
            foreach (var file in filesElement.EnumerateArray())
            {
                if (file.ValueKind != JsonValueKind.Object) throw Invalid(expectedVersion, "a file entry is not an object");
                string name = Text(file, "name") ?? "";
                if (!IsPlainFileName(name)) throw Invalid(expectedVersion, $"the file name '{name}' is not a plain file name");
                string sha = Text(file, "sha256") ?? "";
                if (!Sha256Pattern.IsMatch(sha)) throw Invalid(expectedVersion, $"the SHA-256 of {name} is not 64 hexadecimal digits");
                if (!file.TryGetProperty("size", out var sizeElement) || sizeElement.ValueKind != JsonValueKind.Number || !sizeElement.TryGetInt64(out long size) || size < 0)
                {
                    throw Invalid(expectedVersion, $"the size of {name} is not a number");
                }
                files.Add(new AppReleaseFile(
                    name,
                    Text(file, "kind") ?? "",
                    Text(file, "platform") ?? "",
                    Text(file, "requires"),
                    size,
                    sha.ToLowerInvariant(),
                    Text(file, "url") ?? ""));
            }

            return new AppManifest(
                schemaNumber,
                version,
                Text(root, "tag") ?? Tag(version),
                Text(root, "commit") ?? "",
                repository,
                Text(root, "releaseUrl") ?? "",
                Text(root, "sourceUrl") ?? "",
                files);
        }
    }

    /// <summary>
    /// The build for this machine (Windows): the WPF host takes the small build when a .NET Desktop Runtime
    /// <see cref="SmallBuildRuntimeMajor"/>+ is
    /// installed, else the one with .NET included; the Godot host takes the Windows Godot build. Zip files only.
    /// </summary>
    public static AppReleaseFile? Select(AppManifest manifest, string host, bool hasDesktopRuntime)
    {
        AppReleaseFile? Find(string kind) => manifest.Files.FirstOrDefault(f =>
            f.Kind == kind && f.Platform == WindowsPlatform && f.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase));

        if (IsGodot(host)) return Find(KindGodot);
        return hasDesktopRuntime ? Find(KindWpfSmall) ?? Find(KindWpf) : Find(KindWpf);
    }

    /// <summary>The folders (kind-platform) a downloaded app of this host may be in, best first.</summary>
    public static IReadOnlyList<string> InstalledFolders(string host, bool hasDesktopRuntime)
    {
        if (IsGodot(host)) return new[] { FolderName(KindGodot, WindowsPlatform) };
        // The small build needs the runtime; without it only the standalone one runs.
        return hasDesktopRuntime
            ? new[] { FolderName(KindWpfSmall, WindowsPlatform), FolderName(KindWpf, WindowsPlatform) }
            : new[] { FolderName(KindWpf, WindowsPlatform) };
    }

    public static string ProgramName(string host) => IsGodot(host) ? GodotProgram : WpfProgram;

    public static bool IsGodot(string? host) => string.Equals(host?.Trim(), "godot", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The lowest .NET Desktop Runtime the small WPF build runs on (it rolls forward to newer majors).
    /// INVARIANT: the major of ContrepointTargetFramework in Directory.Build.props, which the WPF Brain targets.
    /// </summary>
    public const int SmallBuildRuntimeMajor = 10;

    /// <summary>
    /// Whether a .NET Desktop Runtime <see cref="SmallBuildRuntimeMajor"/> or later is installed: a folder
    /// <c>shared/Microsoft.WindowsDesktop.App/&lt;major&gt;.x.y</c> with that major or a later one under DOTNET_ROOT or %ProgramFiles%\dotnet. <paramref name="listDirectories"/> gives a folder's
    /// subfolder names (empty when it does not exist).
    /// </summary>
    public static bool HasDesktopRuntime(Func<string, string?> environment, Func<string, IEnumerable<string>> listDirectories)
    {
        var roots = new List<string>();
        if (environment("DOTNET_ROOT")?.Trim() is { Length: > 0 } dotnetRoot) roots.Add(dotnetRoot);
        if (environment("ProgramFiles")?.Trim() is { Length: > 0 } programFiles) roots.Add(Path.Combine(programFiles, "dotnet"));
        foreach (string root in roots)
        {
            foreach (string name in listDirectories(Path.Combine(root, "shared", "Microsoft.WindowsDesktop.App")))
            {
                string major = name.Split('.')[0];
                if (int.TryParse(major, NumberStyles.None, CultureInfo.InvariantCulture, out int number) && number >= SmallBuildRuntimeMajor) return true;
            }
        }
        return false;
    }

    /// <summary>The real machine's answer to <see cref="HasDesktopRuntime(Func{string, string?}, Func{string, IEnumerable{string}})"/>.</summary>
    public static bool HasDesktopRuntime() => HasDesktopRuntime(Environment.GetEnvironmentVariable, SubfolderNames);

    /// <summary>The program in an unpacked app: the folder itself, then up to two levels below it (layout not assumed).</summary>
    public static string? FindProgram(string folder, string programName)
    {
        if (!Directory.Exists(folder)) return null;
        var level = new List<string> { folder };
        for (int depth = 0; depth <= 2 && level.Count > 0; depth++)
        {
            foreach (string directory in level.OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
            {
                string candidate = Path.Combine(directory, programName);
                if (File.Exists(candidate)) return candidate;
            }
            level = level.SelectMany(SafeSubfolders).ToList();
        }
        return null;
    }

    /// <summary>
    /// Version folders to delete after <paramref name="installed"/> was installed: the versions below it, but the
    /// highest of them that holds an app (<paramref name="hasApp"/>; a folder left empty by a failed download is not
    /// kept in place of a real app). Newer versions are kept, so a rollback to an older extension does not delete the
    /// build the user gets back on upgrading. Folders that are not versions are never named.
    /// </summary>
    public static IReadOnlyList<string> VersionsToRemove(IEnumerable<string> versionFolders, string installed, Func<string, bool>? hasApp = null)
    {
        var older = versionFolders
            .Where(v => TryParseVersion(v, out _) && v != installed && CompareVersions(v, installed) < 0)
            .OrderBy(v => v, VersionComparer.Instance)
            .ToList();
        string? keep = older.LastOrDefault(v => hasApp?.Invoke(v) ?? true);
        return older.Where(v => v != keep).ToList();
    }

    /// <summary>Semantic version order (major.minor.patch, a pre-release below its release); ordinal for anything unparsable.</summary>
    public static int CompareVersions(string a, string b)
    {
        if (!TryParseVersion(a, out var x) || !TryParseVersion(b, out var y)) return string.CompareOrdinal(a, b);
        for (int i = 0; i < 3; i++)
        {
            int c = x.Numbers[i].CompareTo(y.Numbers[i]);
            if (c != 0) return c;
        }
        if (x.PreRelease == null || y.PreRelease == null)
        {
            return x.PreRelease == null ? (y.PreRelease == null ? 0 : 1) : -1;
        }
        string[] xs = x.PreRelease.Split('.'), ys = y.PreRelease.Split('.');
        for (int i = 0; i < Math.Min(xs.Length, ys.Length); i++)
        {
            bool xNumber = long.TryParse(xs[i], NumberStyles.None, CultureInfo.InvariantCulture, out long xn);
            bool yNumber = long.TryParse(ys[i], NumberStyles.None, CultureInfo.InvariantCulture, out long yn);
            int c = xNumber && yNumber ? xn.CompareTo(yn) : xNumber ? -1 : yNumber ? 1 : string.CompareOrdinal(xs[i], ys[i]);
            if (c != 0) return c;
        }
        return xs.Length.CompareTo(ys.Length);
    }

    /// <summary>What a build is, for the question: "Windows app (WPF), .NET included — 72.4 MB".</summary>
    public static string Describe(AppReleaseFile file)
    {
        string what = file.Kind switch
        {
            KindWpfSmall => $"Windows app (WPF), small: needs the .NET Desktop Runtime {SmallBuildRuntimeMajor} or later",
            KindWpf => "Windows app (WPF), .NET included",
            KindGodot => "Cross-platform app (Godot)",
            _ => file.Kind,
        };
        return $"{what} — {FormatSize(file.Size)}";
    }

    public static string FormatSize(long bytes) => (bytes / (1024.0 * 1024.0)).ToString("0.0", CultureInfo.InvariantCulture) + " MB";

    /// <summary>What the user sees: the Windows or the cross-platform app.</summary>
    public static string AppName(AppReleaseFile file) => file.Kind == KindGodot ? "Cross-platform app" : "Windows app";

    public static string ShortCommit(string commit) => commit.Length > 7 ? commit.Substring(0, 7) : commit;

    public static string ShortSha256(string sha256) => sha256.Length > 12 ? sha256.Substring(0, 12) : sha256;

    /// <summary>
    /// The release page of a version: <c>…/releases/tag/v&lt;version&gt;</c> for a GitHub release address, else the
    /// version folder of the release address (a fake release in tests, a draft). Built from the address the files come
    /// from, not from the manifest.
    /// </summary>
    public static string ReleasePageUrl(string baseUrl, string version)
    {
        const string download = "/releases/download";
        string trimmed = baseUrl.TrimEnd('/');
        return trimmed.EndsWith(download, StringComparison.Ordinal)
            ? $"{trimmed.Substring(0, trimmed.Length - "/download".Length)}/tag/{Tag(version)}"
            : $"{trimmed}/{Tag(version)}";
    }

    /// <summary>The highest version folder below <paramref name="current"/>, or null: an older app makes the download an update.</summary>
    public static string? HighestOlderVersion(IEnumerable<string> versionFolders, string current) =>
        versionFolders.Where(v => TryParseVersion(v, out _) && CompareVersions(v, current) < 0)
            .OrderByDescending(v => v, VersionComparer.Instance)
            .FirstOrDefault();

    /// <summary>The question's title: an update names both versions.</summary>
    public static string OfferTitle(string version, string? previousVersion) => previousVersion != null
        ? $"Update the Contrepoint app from {previousVersion} to {version}?"
        : $"Download the Contrepoint app {version}?";

    /// <summary>The question's text: only what the user decides on. The rest goes to the log (<see cref="OfferLogLines"/>).</summary>
    public static string OfferSummary(AppManifest manifest, AppReleaseFile file)
    {
        string commit = ShortCommit(manifest.Commit);
        return string.Join(Environment.NewLine, new[]
        {
            $"{AppName(file)} {manifest.Version}, {FormatSize(file.Size)}.",
            $"It comes from the project's GitHub release {Tag(manifest.Version)}{(commit.Length > 0 ? $" (commit {commit})" : "")}.",
            $"Its SHA-256 ({ShortSha256(file.Sha256)}…) is checked before the app runs.",
        });
    }

    /// <summary>The full details of an offer, for the log when the question opens.</summary>
    public static IReadOnlyList<string> OfferLogLines(AppManifest manifest, AppReleaseFile file, string fileUrl, string releasePage, string targetFolder, string? previousVersion) => new[]
    {
        $"App {manifest.Version}: {(previousVersion != null ? $"update from {previousVersion} offered" : "download offered")}: {Describe(file)}",
        $"  File: {fileUrl}",
        $"  Release: {releasePage}",
        $"  Source: {manifest.SourceUrl}",
        $"  Saved in: {targetFolder}",
        $"  SHA-256: {file.Sha256}",
        $"  To check where it was built: {AttestationCommand(manifest, file)}",
        $"  How to build it: {BuildGuideUrl(manifest)}",
    };

    /// <summary>Said while the app starts, right after a download whose SHA-256 matched.</summary>
    public static string VerifiedMessage(string version) =>
        $"Contrepoint {version} downloaded and verified: its SHA-256 matches the release. Starting the app…";

    /// <summary>The full details of a verified download, for the log.</summary>
    public static IReadOnlyList<string> VerifiedLogLines(AppManifest manifest, AppReleaseFile file, string fileUrl) => new[]
    {
        $"App {manifest.Version} downloaded and verified: its SHA-256 matches the release.",
        $"  SHA-256: {file.Sha256}",
        $"  Source commit: {manifest.Commit} ({manifest.SourceUrl})",
        $"  Downloaded from: {fileUrl}",
        $"  To check where it was built: {AttestationCommand(manifest, file)}",
    };

    public static string AttestationCommand(AppManifest manifest, AppReleaseFile file) => $"gh attestation verify {file.Name} --repo {manifest.Repository}";

    public static string BuildGuideUrl(AppManifest manifest) => $"https://github.com/{manifest.Repository}/blob/main/docs/building.md";

    internal static bool IsPlainFileName(string name) =>
        name.Length > 0 && name != "." && name != ".." && name.IndexOfAny(new[] { '/', '\\', ':' }) < 0 && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0;

    private static bool TryParseVersion(string text, out (int[] Numbers, string? PreRelease) version)
    {
        version = default;
        string core = text.Split('+')[0];
        string? pre = null;
        int dash = core.IndexOf('-');
        if (dash >= 0)
        {
            pre = core.Substring(dash + 1);
            core = core.Substring(0, dash);
            if (pre.Length == 0) return false;
        }
        string[] parts = core.Split('.');
        if (parts.Length != 3) return false;
        var numbers = new int[3];
        for (int i = 0; i < 3; i++)
        {
            if (!int.TryParse(parts[i], NumberStyles.None, CultureInfo.InvariantCulture, out numbers[i])) return false;
        }
        version = (numbers, pre);
        return true;
    }

    private sealed class VersionComparer : IComparer<string>
    {
        public static readonly VersionComparer Instance = new();
        public int Compare(string? x, string? y) => CompareVersions(x ?? "", y ?? "");
    }

    private static string? Text(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static AppInstallException Invalid(string version, string why) =>
        new($"The release manifest for Contrepoint {version} is not valid: {why}.");

    private static IEnumerable<string> SubfolderNames(string folder)
    {
        try
        {
            return Directory.Exists(folder) ? Directory.GetDirectories(folder).Select(Path.GetFileName).ToList() : Enumerable.Empty<string>();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Enumerable.Empty<string>();
        }
    }

    private static IEnumerable<string> SafeSubfolders(string folder)
    {
        try
        {
            return Directory.GetDirectories(folder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Array.Empty<string>();
        }
    }
}
