using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace WonderBuild.Hands.Host.Remote;

/// <summary>A plugin in WSL that listens for the app (docs/editor-protocol.md, Transport): its discovery file.</summary>
public sealed record WslEditorEndpoint(string FilePath, int Port, string Token, string Distro, int Pid, int ProtocolVersion)
{
    /// <summary>
    /// The endpoint a discovery file describes, or null when it is not one (half-written, another kind of file, a port
    /// out of range, a short token or a distro name that cannot be part of a path).
    /// </summary>
    public static WslEditorEndpoint? TryRead(string filePath)
    {
        if (!filePath.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) return null;
        try
        {
            // Shared with everyone: the program that renamed the file here may still hold it when the watcher's event
            // arrives, and a read refused then was never tried again (no second event), so the editor was never found.
            using var file = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var document = JsonDocument.Parse(file);
            var root = document.RootElement;
            int? port = RemoteEditorHost.Int(root, "port");
            string? token = RemoteEditorHost.String(root, "token");
            string? distro = RemoteEditorHost.String(root, "distro");
            if (port is not (> 0 and < 65536) || token is not { Length: >= 32 } || distro is not { Length: > 0 }) return null;
            if (distro.IndexOfAny(new[] { '\\', '/', ':' }) >= 0 || distro.Trim() != distro) return null;
            return new WslEditorEndpoint(filePath, port.Value, token, distro, RemoteEditorHost.Int(root, "pid") ?? 0,
                RemoteEditorHost.Int(root, "protocolVersion") ?? 0);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// Connects to the plugin on 127.0.0.1, retrying until <paramref name="within"/>: WSL's localhost forwarding sets up a
    /// new port with a delay (up to about 1 s seen). Null when nothing answered in time.
    /// </summary>
    public async Task<Stream?> ConnectAsync(TimeSpan within, CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow + within;
        while (true)
        {
            var client = new TcpClient { NoDelay = true };
            try
            {
                var connect = client.ConnectAsync(IPAddress.Loopback, Port);
                var finished = await Task.WhenAny(connect, Task.Delay(TimeSpan.FromSeconds(2), cancellationToken)).ConfigureAwait(false);
                if (finished == connect)
                {
                    await connect.ConfigureAwait(false);
                    return new OwnedNetworkStream(client);
                }
                client.Dispose();
            }
            catch (SocketException)
            {
                client.Dispose();
            }
            cancellationToken.ThrowIfCancellationRequested();
            if (DateTime.UtcNow >= deadline) return null;
            await Task.Delay(250, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>A network stream that closes its socket with it.</summary>
    private sealed class OwnedNetworkStream : NetworkStream
    {
        private readonly TcpClient _client;

        public OwnedNetworkStream(TcpClient client) : base(client.Client, ownsSocket: true)
        {
            _client = client;
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (disposing) _client.Dispose();
        }
    }
}

/// <summary>
/// Watches the folder WSL plugins publish their discovery files in (<c>%LOCALAPPDATA%\Contrepoint\wsl</c>) and reports
/// each new or changed endpoint once. Watches without a name filter: plugins write <c>.json.tmp</c> and rename it, and a
/// filtered watcher missed that rename in the spike.
/// </summary>
public sealed class WslEditorDiscovery : IDisposable
{
    private readonly string _folder;
    private readonly Action<WslEditorEndpoint> _found;
    private readonly Action<string> _log;
    // The endpoint (port and token) last reported per file. Under _gate: the watcher raises events on several threads,
    // and a check-then-set without it reported one endpoint twice (two connections to one editor).
    private readonly Dictionary<string, string> _seen = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _gate = new();
    private FileSystemWatcher? _watcher;

    public WslEditorDiscovery(string folder, Action<WslEditorEndpoint> found, Action<string>? log = null)
    {
        _folder = folder;
        _found = found;
        _log = log ?? (_ => { });
    }

    /// <summary>The folder for the user running the app.</summary>
    public static string DefaultFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Contrepoint", "wsl");

    /// <summary>
    /// The folder a profile watches: <see cref="DefaultFolder"/> for the default profile, else <c>wsl</c> in the profile's
    /// own app folder (<c>&lt;root&gt;\Contrepoint\wsl</c>), so an isolated window (tests, e2e) only meets the WSL editors
    /// pointed at it with the plugin's <c>wsl_discovery_dir</c>, as it has its own editor pipe.
    /// </summary>
    public static string FolderFor(string? profileRoot) =>
        profileRoot == null ? DefaultFolder : Path.Combine(profileRoot, "Contrepoint", "wsl");

    public void Start()
    {
        Directory.CreateDirectory(_folder);
        _watcher = new FileSystemWatcher(_folder)
        {
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size,
            IncludeSubdirectories = false,
        };
        _watcher.Created += (_, e) => Consider(e.FullPath);
        _watcher.Changed += (_, e) => Consider(e.FullPath);
        _watcher.Renamed += (_, e) => Consider(e.FullPath);
        _watcher.Deleted += (_, e) => { lock (_gate) _seen.Remove(e.FullPath); };
        _watcher.Error += (_, e) => _log($"Watching WSL editors failed: {e.GetException().Message}");
        _watcher.EnableRaisingEvents = true;
        foreach (string file in Directory.GetFiles(_folder, "*.json")) Consider(file);
        _log($"Watching for editors in WSL: {_folder}");
    }

    /// <summary>
    /// Forgets an endpoint, so the same file is reported again (the app lost its connection and may retry). With
    /// <paramref name="endpoint"/>, only while the file still names that endpoint: a session that ends after the editor
    /// restarted (a new port and token in the same file) must not forget the new one, or it would be reported twice.
    /// </summary>
    public void Forget(string filePath, WslEditorEndpoint? endpoint = null)
    {
        lock (_gate)
        {
            if (endpoint != null && (!_seen.TryGetValue(filePath, out var known) || known != KeyOf(endpoint))) return;
            _seen.Remove(filePath);
        }
    }

    private static string KeyOf(WslEditorEndpoint endpoint) => $"{endpoint.Port}:{endpoint.Token}";

    private void Consider(string path)
    {
        WslEditorEndpoint? endpoint;
        lock (_gate)
        {
            // Read under the lock too: two events for one file read on two threads could otherwise record the older
            // endpoint last. The file is a few hundred bytes.
            endpoint = WslEditorEndpoint.TryRead(path);
            if (endpoint == null) return;
            string key = KeyOf(endpoint);
            if (_seen.TryGetValue(path, out var known) && known == key) return;
            _seen[path] = key;
        }
        try
        {
            _found(endpoint);
        }
        catch (Exception ex)
        {
            _log($"Handling the WSL editor in {Path.GetFileName(path)} failed: {ex.Message}");
        }
    }

    public void Dispose()
    {
        _watcher?.Dispose();
        _watcher = null;
    }
}
