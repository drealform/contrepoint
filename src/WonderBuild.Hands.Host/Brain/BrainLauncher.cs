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

    /// <summary>
    /// PowerShell filter for this scope's Brain processes (buildScopeProcessFilter in VS Code Hands): the default scope
    /// owns Brains with neither switch, a fallback scope only Brains on its own pipe, an isolated one its profile root.
    /// </summary>
    public string ProcessFilter()
    {
        if (!string.IsNullOrEmpty(ProfileRoot)) return $"($_.CommandLine -and $_.CommandLine.Contains('{ProfileRoot!.Replace("'", "''")}'))";
        if (Kind == PipeScope.Fallback)
        {
            string pattern = $@"--hands-pipe\s+\x22?{PipeName.Replace(".", @"\.")}\x22?(\s|$)";
            return $"($_.CommandLine -and $_.CommandLine -match '{pattern}')";
        }
        return "-not ($_.CommandLine -and ($_.CommandLine.Contains('--profile-root') -or $_.CommandLine.Contains('--hands-pipe')))";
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

    /// <summary>Passed after Godot's "--" so cleanup can tell a Brain run by the Godot editor from the editor itself.</summary>
    public const string GodotBrainArg = "--wb-brain";

    /// <summary>Brain processes: both Brain programs, and the Godot editor when it runs a Brain started by Hands.</summary>
    public const string BrainProcessWmiFilter =
        "Name='WonderBuild.Brain.Wpf.exe' OR Name='WonderBuild.Brain.Godot.exe' OR Name='Contrepoint.Wpf.exe' OR Name='Contrepoint.Godot.exe' OR (Name LIKE 'Godot%' AND CommandLine LIKE '%" + GodotBrainArg + "%')";

    private readonly Func<BrainSettings> _settings;
    private readonly string? _extensionDirectory;
    private readonly string? _repositoryRoot;
    private readonly Action<string> _log;
    private readonly Func<string, string?> _environment;
    private Process? _brain;

    /// <param name="extensionDirectory">Where the editor installed Hands; a Brain shipped with it sits in its bin folder.</param>
    /// <param name="repositoryRoot">The repository Hands was built from (development builds): its Brain builds and Godot project.</param>
    public BrainLauncher(Func<BrainSettings> settings, string? extensionDirectory, string? repositoryRoot, Action<string> log, Func<string, string?>? environment = null)
    {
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

    /// <summary>The Brain to start, or null when none is found.</summary>
    public BrainLaunch? Resolve()
    {
        var settings = _settings();
        return string.Equals(settings.BrainHost?.Trim(), "godot", StringComparison.OrdinalIgnoreCase) ? ResolveGodot(settings) : ResolveWpf(settings);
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

    /// <summary>Ends this window's Brain and any other Brain process of its scope; Brains of other scopes are left alone.</summary>
    public async Task CloseScopeAsync(BrainScope scope)
    {
        try
        {
            if (IsRunning) _brain!.Kill();
        }
        catch (InvalidOperationException)
        {
            // Already gone.
        }
        _brain = null;

        string script = $"Get-CimInstance Win32_Process -Filter \"{BrainProcessWmiFilter}\" | Where-Object {{ {scope.ProcessFilter()} }} | " +
                        "ForEach-Object { Stop-Process -Id $_.ProcessId -Force; $_.ProcessId }";
        // Encoded, so the script's quotes and backslashes reach PowerShell exactly as written.
        string encoded = Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(script));
        var start = new ProcessStartInfo("powershell.exe", $"-NoProfile -NonInteractive -EncodedCommand {encoded}")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        try
        {
            using var powershell = Process.Start(start)!;
            string stopped = await powershell.StandardOutput.ReadToEndAsync().ConfigureAwait(false);
            string error = await powershell.StandardError.ReadToEndAsync().ConfigureAwait(false);
            powershell.WaitForExit();
            if (stopped.Trim().Length > 0) _log($"Terminated Brain process(es) in scope '{scope.PipeName}': {string.Join(", ", stopped.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))}");
            if (error.Trim().Length > 0) _log($"Brain process cleanup reported: {error.Trim()}");
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            _log($"Brain process cleanup failed: {ex.Message}");
        }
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

    private BrainLaunch? ResolveWpf(BrainSettings settings)
    {
        var candidates = new List<string>();
        if (!string.IsNullOrWhiteSpace(settings.BrainExecutablePath)) candidates.Add(Path.GetFullPath(settings.BrainExecutablePath!.Trim()));
        if (_extensionDirectory != null) candidates.Add(Path.Combine(_extensionDirectory, "bin", "Contrepoint.Wpf.exe"));
        if (_repositoryRoot != null)
        {
            foreach (string configuration in new[] { "Debug", "Release" })
            {
                candidates.Add(Path.Combine(_repositoryRoot, "src", "WonderBuild.Brain.Wpf", "bin", configuration, "net8.0-windows", "Contrepoint.Wpf.exe"));
            }
        }

        string? exe = candidates.FirstOrDefault(File.Exists);
        if (exe != null) _log($"Using the WPF Brain: {exe}");
        return exe == null ? null : new BrainLaunch("wpf", exe, Array.Empty<string>(), Path.GetDirectoryName(exe)!);
    }

    /// <summary>
    /// An exported Godot Brain set in the settings; else the project run from source by the Godot editor (the editor
    /// path setting, else GODOT; the project setting, else the repository's); else the repository's exported Brain.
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
        else if (string.IsNullOrEmpty(editor))
        {
            _log($"No Godot editor: set its path in Tools > Options > Contrepoint, or the {GodotEnv} environment variable.");
        }

        if (project != null)
        {
            string export = Path.GetFullPath(Path.Combine(project, "..", "..", "artifacts", "godot", "Contrepoint.Godot.exe"));
            if (File.Exists(export)) return new BrainLaunch("godot", export, new[] { "--", GodotBrainArg }, Path.GetDirectoryName(export)!);
        }
        return null;
    }

    private static string Quote(string argument) =>
        argument.Length > 0 && argument.IndexOfAny(new[] { ' ', '\t', '"' }) < 0 ? argument : "\"" + argument.Replace("\"", "\\\"") + "\"";
}
