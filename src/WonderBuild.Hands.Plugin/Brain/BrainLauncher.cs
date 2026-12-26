using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WonderBuild.Hands.Host.Editor;
using WonderBuild.Hands.Host.Rpc;

namespace WonderBuild.Hands.Host.Brain;

/// <summary>The user's Brain settings (VS Code Hands: the wb.* settings of the same names).</summary>
public sealed record BrainSettings(
    string BrainHost = "wpf",
    string? BrainExecutablePath = null,
    string? GodotEditorPath = null,
    string? GodotProjectPath = null,
    string? GodotBrainExecutablePath = null);

/// <summary>Which bridge this window serves: its pipe, how it got it, and (isolated windows only) the Brain profile folder.</summary>
public sealed record BrainScope(PipeScope Kind, string PipeName, string? ProfileRoot)
{
    /// <summary>
    /// Command-line switches that bind a launched Brain to this scope. Switches, not environment, so other windows can
    /// tell scoped Brains apart by their command line.
    /// </summary>
    public IReadOnlyList<string> Arguments
    {
        get
        {
            var args = new List<string>();
            if (PipeName != PipeNames.Default) args.AddRange(new[] { "--hands-pipe", PipeName });
            if (!string.IsNullOrEmpty(ProfileRoot)) args.AddRange(new[] { "--profile-root", ProfileRoot! });
            return args;
        }
    }
}

/// <summary>How to start the Brain: the program, its arguments before the scope switches, and its working folder.</summary>
public sealed record BrainLaunch(string Host, string Executable, IReadOnlyList<string> Arguments, string WorkingDirectory);

/// <summary>
/// Starts, focuses and closes the Brain from an editor (VS Code Hands: brainlauncher.ts). The WPF Brain by default; the
/// Godot one when the settings say so. A Brain started here is bound to this window's bridge and told which editor and
/// workspace it serves.
/// </summary>
public sealed class BrainLauncher
{
    public const string GodotEnv = "GODOT";

    /// <summary>Passed after Godot's "--" so a Brain run by the Godot editor can be told from the editor itself in a process list.</summary>
    public const string GodotBrainArg = "--wb-brain";

    private readonly Func<BrainSettings> _settings;
    private readonly string? _extensionDirectory;
    private readonly string? _repositoryRoot;
    private readonly Action<string> _log;
    private readonly Func<string, string?> _environment;
    private readonly Func<string, string?>? _downloadedApp;
    private Process? _brain;
    private bool _everConnected;

    /// <summary>True once a Brain has connected to this window since the last launch.</summary>
    public bool EverConnected => _everConnected;

    /// <summary>Records that the Brain connected to this window, so an unconnected Close will not kill a Brain another window may be using.</summary>
    public void MarkConnected() => _everConnected = true;

    /// <param name="extensionDirectory">Where the editor installed Hands; a Brain shipped with it sits in its bin folder.</param>
    /// <param name="repositoryRoot">The repository Hands was built from (development builds): its Brain builds and Godot project.</param>
    /// <param name="downloadedApp">
    /// The program of an app downloaded for this version, for a host ("wpf" or "godot"), or null (AppInstaller.FindInstalled).
    /// Tried after the settings and the development paths.
    /// </param>
    public BrainLauncher(Func<BrainSettings> settings, string? extensionDirectory, string? repositoryRoot, Action<string> log, Func<string, string?>? environment = null, Func<string, string?>? downloadedApp = null)
    {
        _downloadedApp = downloadedApp;
        _settings = settings;
        _extensionDirectory = extensionDirectory;
        _repositoryRoot = repositoryRoot;
        _log = log;
        _environment = environment ?? Environment.GetEnvironmentVariable;
    }

    public bool IsRunning
    {
        get
        {
            try
            {
                return _brain is { HasExited: false };
            }
            catch (InvalidOperationException)
            {
                return false;
            }
        }
    }

    /// <summary>
    /// True when this window started a Brain and that Brain has exited by itself (closed there, or it crashed). False
    /// when this window started none: a Brain started by hand or by another window is not ours to know about.
    /// </summary>
    public bool StartedBrainHasExited
    {
        get
        {
            try
            {
                return _brain is { HasExited: true };
            }
            catch (InvalidOperationException)
            {
                // No process is associated with it any more: it is gone.
                return _brain != null;
            }
        }
    }

    /// <summary>The app the settings choose: "godot", "terminal" or "wpf".</summary>
    public string Host => AppRelease.IsGodot(_settings().BrainHost) ? "godot" : AppRelease.IsTerminal(_settings().BrainHost) ? "terminal" : "wpf";

    /// <summary>The Brain to start, or null when none is found.</summary>
    public BrainLaunch? Resolve()
    {
        var settings = _settings();
        return AppRelease.IsGodot(settings.BrainHost) ? ResolveGodot(settings)
            : AppRelease.IsTerminal(settings.BrainHost) ? ResolveTerminal(settings) : ResolveWpf(settings);
    }

    /// <summary>Starts the Brain for this window unless the one started before still runs. Returns why it could not, or null.</summary>
    public string? Launch(BrainScope scope, EditorIdentity editor, EditorWorkspace workspace)
    {
        if (IsRunning)
        {
            _log($"Brain process is already running (PID: {_brain!.Id}).");
            return null;
        }

        var launch = Resolve();
        if (launch == null || !File.Exists(launch.Executable))
        {
            bool godot = string.Equals(_settings().BrainHost?.Trim(), "godot", StringComparison.OrdinalIgnoreCase);
            string error = godot
                ? $"The cross-platform app (Godot) was not found. Set the Godot editor path (or the {GodotEnv} environment variable) and build the Godot project, or set an exported cross-platform app (Godot)."
                : AppRelease.IsTerminal(_settings().BrainHost)
                ? "The Contrepoint terminal was not found. It comes with the app: build src/WonderBuild.Brain.Terminal, or set the path of an app that has it beside it in Tools > Options > Contrepoint."
                : "The Contrepoint app was not found. Build the Windows app (WPF), or set its path in Tools > Options > Contrepoint.";
            _log($"ERROR: {error}");
            return error;
        }

        var start = new ProcessStartInfo(launch.Executable, string.Join(" ", launch.Arguments.Concat(scope.Arguments).Select(Quote)))
        {
            UseShellExecute = false,
            WorkingDirectory = launch.WorkingDirectory,
        };
        start.EnvironmentVariables["WB_HOST_PID"] = editor.Pid.ToString();
        start.EnvironmentVariables["WB_WORKSPACE_NAME"] = workspace.Name ?? "";
        start.EnvironmentVariables["WB_WORKSPACE_ROOT"] = workspace.Roots.FirstOrDefault() ?? "";
        foreach (var (name, value) in AutomationEnvironment()) start.EnvironmentVariables[name] = value;

        _log($"Spawning {launch.Host} Brain from: {launch.Executable} {start.Arguments}");
        try
        {
            _brain = Process.Start(start);
            _everConnected = false;
            _log($"Brain spawned (PID: {_brain?.Id}).");
            return null;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            _log($"Failed to spawn the Brain: {ex.Message}");
            return $"The Contrepoint app could not be started: {ex.Message}";
        }
    }

    /// <summary>
    /// How long a Brain asked to close may take before it is ended: longer than its own 3-second teardown, which writes
    /// the pending history and Plan.
    /// </summary>
    public static readonly TimeSpan GracefulCloseTimeout = TimeSpan.FromSeconds(5);

    /// <summary>
    /// After <c>window/closeBrain</c>: waits until the Brain has disconnected (it does so once its history is written)
    /// and the Brain this window started has exited, or until <paramref name="timeout"/>. True when it closed by itself.
    /// </summary>
    public async Task<bool> WaitForGracefulCloseAsync(Func<bool> isConnected, TimeSpan timeout, CancellationToken ct)
    {
        var clock = Stopwatch.StartNew();
        while (isConnected() || IsRunning)
        {
            if (clock.Elapsed >= timeout) return false;
            await Task.Delay(50, ct).ConfigureAwait(false);
        }
        return true;
    }

    /// <summary>
    /// Waits until the process has exited, or until <paramref name="timeout"/>: an app asked to close is gone before
    /// another is started (a second app on the same profile would find it still holding the profile). True when it
    /// exited, or when no process was given.
    /// </summary>
    public static async Task<bool> WaitForProcessExitAsync(int? pid, TimeSpan timeout, CancellationToken ct, Func<int, bool>? isAlive = null)
    {
        if (pid is not int id || id <= 0) return true;
        var alive = isAlive ?? IsProcessAlive;
        var clock = Stopwatch.StartNew();
        while (alive(id))
        {
            if (clock.Elapsed >= timeout) return false;
            await Task.Delay(50, ct).ConfigureAwait(false);
        }
        return true;
    }

    /// <summary>
    /// The fallback for an app too old to send its process ID: waits until no Contrepoint app process (Windows app or
    /// cross-platform app) runs, or until <paramref name="timeout"/>. An app on another profile only makes this wait the
    /// full timeout; the caller then goes ahead as before. True when none runs.
    /// </summary>
    public static async Task<bool> WaitForAppProcessesExitAsync(TimeSpan timeout, CancellationToken ct, Func<bool>? anyRunning = null)
    {
        var running = anyRunning ?? AnyAppProcessRunning;
        var clock = Stopwatch.StartNew();
        while (running())
        {
            if (clock.Elapsed >= timeout) return false;
            await Task.Delay(100, ct).ConfigureAwait(false);
        }
        return true;
    }

    private static bool AnyAppProcessRunning()
    {
        foreach (var program in new[] { AppRelease.WpfProgram, AppRelease.GodotProgram, AppRelease.TerminalProgram })
        {
            var processes = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(program));
            try
            {
                if (processes.Length > 0) return true;
            }
            finally
            {
                foreach (var process in processes) process.Dispose();
            }
        }
        return false;
    }

    private static bool IsProcessAlive(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return !process.HasExited;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            return false; // no such process
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return true; // there, but not ours to inspect
        }
    }

    /// <summary>
    /// Ends the Brain this window started, if it is still running: a Brain that said it was closing and then hung. A
    /// Brain started by hand or by another window is never ended.
    /// </summary>
    public void EndStartedBrain()
    {
        try
        {
            if (IsRunning)
            {
                _log($"Ending the Brain this window started (PID: {_brain!.Id}).");
                _brain.Kill();
            }
        }
        catch (InvalidOperationException)
        {
            // Already gone.
        }
        _brain = null;
        _everConnected = false;
    }

    /// <summary>Test windows only: the automation agent switches, when both are set (WB_AUTOMATION_PIPE and WB_AUTOMATION_AGENT).</summary>
    private IEnumerable<(string, string)> AutomationEnvironment()
    {
        string? pipe = _environment("WB_AUTOMATION_PIPE")?.Trim();
        string? agent = _environment("WB_AUTOMATION_AGENT")?.Trim();
        if (string.IsNullOrEmpty(pipe) || string.IsNullOrEmpty(agent)) yield break;
        yield return ("WB_AUTOMATION_PIPE", pipe!);
        yield return ("WB_AUTOMATION_AGENT", agent!);
    }

    /// <summary>
    /// The terminal front end: beside the app set in the settings, else the repository's build, else the one that came
    /// with the app downloaded for this version. The editor has no console, so it opens in a console window of its own.
    /// </summary>
    private BrainLaunch? ResolveTerminal(BrainSettings settings)
    {
        var folders = new[] { settings.BrainExecutablePath, settings.GodotBrainExecutablePath }
            .Where(app => !string.IsNullOrWhiteSpace(app)).Select(app => Path.GetDirectoryName(Path.GetFullPath(app!.Trim()))!).ToList();
        if (_repositoryRoot != null)
        {
            folders.AddRange(new[] { "Debug", "Release" }.Select(c => Path.Combine(_repositoryRoot, "src", "WonderBuild.Brain.Terminal", "bin", c)));
        }

        string? exe = folders.Select(folder => Path.Combine(folder, AppRelease.TerminalProgram)).FirstOrDefault(File.Exists) ?? _downloadedApp?.Invoke("terminal");
        if (exe != null) _log($"Using the terminal: {exe}");
        return exe == null ? null : new BrainLaunch("terminal", exe, Array.Empty<string>(), Path.GetDirectoryName(exe)!);
    }

    private BrainLaunch? ResolveWpf(BrainSettings settings)
    {
        var candidates = new List<string>();
        if (!string.IsNullOrWhiteSpace(settings.BrainExecutablePath)) candidates.Add(Path.GetFullPath(settings.BrainExecutablePath!.Trim()));
        if (_extensionDirectory != null) candidates.Add(Path.Combine(_extensionDirectory, "bin", "Contrepoint.Wpf.exe"));
        if (_repositoryRoot != null)
        {
            foreach (string configuration in new[] { "Debug", "Release" })
            {
                candidates.Add(Path.Combine(_repositoryRoot, "src", "WonderBuild.Brain.Wpf", "bin", configuration, "Contrepoint.Wpf.exe"));
            }
        }

        string? exe = candidates.FirstOrDefault(File.Exists) ?? _downloadedApp?.Invoke("wpf");
        if (exe != null) _log($"Using the WPF Brain: {exe}");
        return exe == null ? null : new BrainLaunch("wpf", exe, Array.Empty<string>(), Path.GetDirectoryName(exe)!);
    }

    /// <summary>
    /// An exported Godot Brain set in the settings; else the project run from source by the Godot editor (the editor
    /// path setting, else GODOT; the project setting, else the repository's); else the repository's exported Brain; else
    /// the one downloaded for this version.
    /// </summary>
    private BrainLaunch? ResolveGodot(BrainSettings settings)
    {
        if (!string.IsNullOrWhiteSpace(settings.GodotBrainExecutablePath))
        {
            string exported = Path.GetFullPath(settings.GodotBrainExecutablePath!.Trim());
            if (File.Exists(exported)) return new BrainLaunch("godot", exported, new[] { "--", GodotBrainArg }, Path.GetDirectoryName(exported)!);
            _log($"The exported Godot Brain does not exist: {exported}");
        }

        string? project = new[] { settings.GodotProjectPath?.Trim(), _repositoryRoot == null ? null : Path.Combine(_repositoryRoot, "src", "WonderBuild.Brain.Godot") }
            .Where(p => !string.IsNullOrEmpty(p)).Select(p => Path.GetFullPath(p!))
            .FirstOrDefault(p => File.Exists(Path.Combine(p, "project.godot")));
        string? editor = !string.IsNullOrWhiteSpace(settings.GodotEditorPath) ? settings.GodotEditorPath!.Trim() : _environment(GodotEnv)?.Trim();
        if (!string.IsNullOrEmpty(editor) && project != null)
        {
            string resolved = Path.GetFullPath(editor!);
            if (File.Exists(resolved)) return new BrainLaunch("godot", resolved, new[] { "--path", project, "--", GodotBrainArg }, project);
            _log($"The Godot editor does not exist: {resolved}");
        }
        else if (project != null)
        {
            // Without a project (a user's install) a Godot editor would not help, so none is asked for.
            _log($"No Godot editor: set its path in Tools > Options > Contrepoint, or the {GodotEnv} environment variable.");
        }

        if (project != null)
        {
            string export = Path.GetFullPath(Path.Combine(project, "..", "..", "artifacts", "godot", "Contrepoint.Godot.exe"));
            if (File.Exists(export)) return new BrainLaunch("godot", export, new[] { "--", GodotBrainArg }, Path.GetDirectoryName(export)!);
        }

        string? downloaded = _downloadedApp?.Invoke("godot");
        return downloaded == null ? null : new BrainLaunch("godot", downloaded, new[] { "--", GodotBrainArg }, Path.GetDirectoryName(downloaded)!);
    }

    /// <summary>One command-line argument as CommandLineToArgvW reads it: backslashes double only before a quote (or the closing one).</summary>
    internal static string Quote(string argument)
    {
        if (argument.Length > 0 && argument.IndexOfAny(new[] { ' ', '\t', '"' }) < 0) return argument;
        var quoted = new System.Text.StringBuilder("\"");
        int backslashes = 0;
        foreach (char c in argument)
        {
            if (c == '\\')
            {
                backslashes++;
                continue;
            }
            if (c == '"') quoted.Append('\\', backslashes * 2 + 1);
            else quoted.Append('\\', backslashes);
            backslashes = 0;
            quoted.Append(c);
        }
        quoted.Append('\\', backslashes * 2);
        return quoted.Append('"').ToString();
    }
}
