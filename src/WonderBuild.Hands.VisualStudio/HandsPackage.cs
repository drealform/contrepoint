using System;
using System.ComponentModel.Design;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.VisualStudio;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using WonderBuild.Core.Ipc;
using WonderBuild.Hands.Host.Brain;
using WonderBuild.Hands.Host.Remote;
using WonderBuild.Hands.Host.Rpc;
using Task = System.Threading.Tasks.Task;

namespace WonderBuild.Hands.VisualStudio;

/// <summary>
/// Starts with Visual Studio (in the background) and connects this window to the Contrepoint app, which runs the Hands
/// host: Visual Studio answers the editor protocol (docs/editor-protocol.md) on the app's editor pipe, as the Neovim
/// plugin does. The pipe is the default profile's, or for a test window the one its <c>WB_HANDS_PIPE</c> and
/// <c>WB_BRAIN_PROFILE_ROOT</c> give the app. Tools > Contrepoint starts, focuses and closes the app; Tools > Options >
/// Contrepoint holds the settings.
/// </summary>
[PackageRegistration(UseManagedResourcesOnly = true, AllowsBackgroundLoading = true)]
[Guid(PackageGuidString)]
[ProvideAutoLoad(VSConstants.UICONTEXT.ShellInitialized_string, PackageAutoLoadFlags.BackgroundLoad)]
[ProvideMenuResource("Menus.ctmenu", 1)]
[ProvideOptionPage(typeof(HandsOptions), "Contrepoint", "General", 0, 0, true)]
public sealed class HandsPackage : AsyncPackage
{
    public const string PackageGuidString = "ec864eac-e06a-4c67-a628-3143c1e9ebe8";
    public const string HostKind = "visualstudio";
    public const string PipeNameEnv = "WB_HANDS_PIPE";
    public const string ProfileRootEnv = "WB_BRAIN_PROFILE_ROOT";
    public const string AutomationPipeEnv = "WB_AUTOMATION_PIPE";

    /// <summary>How long Open waits for an app it started to connect: the app serves its editor pipe a few seconds into its start.</summary>
    private static readonly TimeSpan AppStartWait = TimeSpan.FromSeconds(60);

    /// <summary>How long Visual Studio's exit waits for the app to hear the editor leaves (<c>editor/leaving</c>).</summary>
    private static readonly TimeSpan LeaveWait = TimeSpan.FromMilliseconds(1500);

    private static readonly Guid CommandSet = new("6a64d980-e395-4d72-a918-267c6cd6e459");
    private const int FocusBrainId = 0x0100;
    private const int LaunchBrainId = 0x0101;
    private const int CloseBrainId = 0x0102;

    private HandsLog? _log;
    private VsEditorHost? _editor;
    private BrainLauncher? _brain;
    private BrainScope? _scope;

    /// <summary>The connection to the app's editor pipe; null in a test window without a profile of its own.</summary>
    private EditorPluginClient? _client;

    /// <summary>Warns once per connection when the running app is not the one this extension version starts.</summary>
    private StaleAppNotice? _staleApp;

    /// <summary>Gets the app for this extension's version when none is found (released builds only; null in development builds).</summary>
    private AppInstaller? _apps;

    /// <summary>
    /// A test window (an automation agent is bound to it) holds no user work, so it may be restarted from the editor pipe
    /// (<c>window/reload</c>), as VS Code Hands allows in automation windows.
    /// </summary>
    private static bool IsAutomationWindow => !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(AutomationPipeEnv));

    /// <summary>What this editor offers; <c>windowReload</c> follows whether a restart is wired (test windows).</summary>
    private static HostCapabilities Capabilities => new(
        Decorations: true,
        DiffView: true,
        ReliableSaveSignal: true,
        ProblemsPush: true,
        DiagnosticsForUnopenedFiles: false,
        WindowReload: false,
        ClipboardPaste: true);

    private HandsOptions Options => (HandsOptions)GetDialogPage(typeof(HandsOptions));

    /// <summary>
    /// The knowledge files option, read on the UI thread (at start and when the options are saved): each connection's
    /// hello reads it on a pool thread, where the options page must not be touched.
    /// </summary>
    private System.Collections.Generic.IReadOnlyList<string> _knowledgeFiles = Array.Empty<string>();

    protected override async Task InitializeAsync(CancellationToken cancellationToken, IProgress<ServiceProgressData> progress)
    {
        await JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
        _log = await HandsLog.CreateAsync(this, cancellationToken);
        _editor = await VsEditorHost.CreateAsync(this, _log, cancellationToken);
        // A development build (stamped with its repository) uses the repository's builds and never offers a download.
        if (RepositoryRoot == null && _editor.Identity.HandsVersion is { Length: > 0 } appVersion) _apps = AppInstaller.ForVisualStudio(appVersion, _log.Write);
        var apps = _apps;
        _brain = new BrainLauncher(() => Options.ToBrainSettings(), ExtensionDirectory, RepositoryRoot, _log.Write, downloadedApp: apps == null ? null : host => apps.FindInstalled(host));
        string? profileRoot = Environment.GetEnvironmentVariable(ProfileRootEnv)?.Trim() is { Length: > 0 } root ? root : null;

        var options = Options;
        _knowledgeFiles = options.KnowledgeFileList();
        options.Saved += OnOptionsSaved;
        _options = options;
        StartClient(_editor, _log, profileRoot);
        await _editor.WatchProblemsAsync(cancellationToken);

        // Another solution or folder is another workspace: the app learnt the old one in the hello. Closing it leaves
        // the app, as a VS Code window that closes its folder does.
        // Static events: Close() unsubscribes.
        Microsoft.VisualStudio.Shell.Events.SolutionEvents.OnAfterOpenSolution += OnWorkspaceChanged;
        Microsoft.VisualStudio.Shell.Events.SolutionEvents.OnAfterOpenFolder += OnWorkspaceChanged;
        Microsoft.VisualStudio.Shell.Events.SolutionEvents.OnAfterCloseSolution += OnWorkspaceChanged;
        Microsoft.VisualStudio.Shell.Events.SolutionEvents.OnAfterCloseFolder += OnWorkspaceChanged;

        if (await GetServiceAsync(typeof(IMenuCommandService)) is OleMenuCommandService menus)
        {
            menus.AddCommand(new MenuCommand((_, _) => JoinableTaskFactory.RunAsync(FocusBrainAsync).FileAndForget("WonderBuild/FocusBrain"), new CommandID(CommandSet, FocusBrainId)));
            menus.AddCommand(new MenuCommand((_, _) => JoinableTaskFactory.RunAsync(() => LaunchBrainAsync()).FileAndForget("WonderBuild/LaunchBrain"), new CommandID(CommandSet, LaunchBrainId)));
            menus.AddCommand(new MenuCommand((_, _) => JoinableTaskFactory.RunAsync(CloseBrainAsync).FileAndForget("WonderBuild/CloseBrain"), new CommandID(CommandSet, CloseBrainId)));
        }

        // Not a user's command: an app that works with another window keeps it. Opening waits for the app's connection
        // (up to a minute), so it runs beside the package's start rather than inside it.
        if (Options.AutoLaunchBrain)
        {
            JoinableTaskFactory.RunAsync(() => LaunchBrainAsync(EditorProtocol.ReasonStartup)).FileAndForget("WonderBuild/AutoLaunch");
        }
    }

    /// <summary>
    /// Connects this window to the editor pipe of the app its scope starts (the default profile's, or for a test window
    /// the one its <c>WB_HANDS_PIPE</c> and profile give the app), and keeps trying while no app is there.
    /// </summary>
    private void StartClient(VsEditorHost editor, HandsLog log, string? profileRoot)
    {
        string? configured = Environment.GetEnvironmentVariable(PipeNameEnv)?.Trim();
        _scope = string.IsNullOrEmpty(configured)
            ? new BrainScope(PipeScope.Default, PipeNames.Default, profileRoot)
            : new BrainScope(PipeScope.Isolated, configured!, profileRoot);
        // The pipe the app started with this scope's switches serves (MainWindowViewModel: EditorProtocol.PipeName).
        string pipe = EditorProtocol.PipeName(_scope.ProfileRoot, _scope.PipeName);
        if (_scope.Kind == PipeScope.Isolated && _scope.ProfileRoot == null)
        {
            // Without a profile the pipe would be the default one: a test window would reach the user's own app.
            log.Write($"Contrepoint does not connect to an app: {PipeNameEnv} is set without {ProfileRootEnv}; an isolated window needs its own Contrepoint profile.");
            return;
        }
        if (!IsAutomationWindow)
        {
            _staleApp = new StaleAppNotice(editor.Identity.HandsVersion, HandsProtocol.Version,
                (message, app) => JoinableTaskFactory.RunAsync(() => OfferReopenAsync(message, app)).FileAndForget("WonderBuild/StaleApp"));
        }
        _client = new EditorPluginClient(pipe, editor, Capabilities, log.Write, profileRoot: _scope.ProfileRoot)
        {
            // Read for each connection: a change of the option applies when Visual Studio next connects.
            KnowledgeFiles = () => Volatile.Read(ref _knowledgeFiles),
            ReloadWindow = IsAutomationWindow ? RestartAsync : null,
            // The open solution (hello settings.defaultSolution): the app checks that solution's projects, not every
            // solution in the folder. None in Open Folder mode.
            Settings = async ct =>
            {
                await JoinableTaskFactory.SwitchToMainThreadAsync(ct);
                if (await GetServiceAsync(typeof(SVsSolution)) is not IVsSolution solution) return null;
                bool folderMode = ErrorHandler.Succeeded(solution.GetProperty((int)__VSPROPID7.VSPROPID_IsInOpenFolderMode, out object mode)) && mode is true;
                string? file = !folderMode && ErrorHandler.Succeeded(solution.GetProperty((int)__VSPROPID.VSPROPID_SolutionFileName, out object name)) ? name as string : null;
                return string.IsNullOrEmpty(file) ? null : new System.Collections.Generic.Dictionary<string, object?> { ["defaultSolution"] = file };
            },
        };
        _client.Connected += connection =>
        {
            _brain?.MarkConnected();
            _staleApp?.Connected();
            // The hello names the app's version, not its Hands protocol: only the version is compared.
            if (connection.App is { } app) _staleApp?.AppDescribed(new HostInfoRequest(app.AppVersion, null, app.AppPid));
            // An app that crashed or dropped the pipe while a change was armed never clears its highlight: the
            // connection's end does (on the UI thread, where the taggers redraw).
            connection.Closed += _ => JoinableTaskFactory.RunAsync(async () =>
            {
                await JoinableTaskFactory.SwitchToMainThreadAsync(DisposalToken);
                // A newer connection may have set its own highlight by now: only a leftover with no app is cleared.
                if (_client?.Connection != null) return;
                HighlightStore.Clear();
            }).FileAndForget("WonderBuild/ClearHighlights");
        };
        // Windows: the pipe is served but no token proves it the app's (an app older than this extension): said once.
        _client.AppTooOld += message => JoinableTaskFactory.RunAsync(() => editor.ShowMessageAsync($"Contrepoint: {message}", isWarning: true, DisposalToken))
            .FileAndForget("WonderBuild/PipeToken");
        _client.Start();
        log.Write($"Contrepoint for Visual Studio {editor.Identity.HandsVersion}: connecting to the app's editor pipe '{pipe}' ({_scope.Kind}).");
    }

    /// <summary>The options were saved (UI thread): a changed knowledge files option applies when Visual Studio next connects.</summary>
    // The options page subscribed to, unsubscribed at Close.
    private HandsOptions? _options;

    private void OnOptionsSaved(object? sender, EventArgs e) => Volatile.Write(ref _knowledgeFiles, Options.KnowledgeFileList());

    private void OnWorkspaceChanged(object? sender, EventArgs e) => FollowWorkspace();

    /// <summary>A solution or folder opened or closed: leaves the app, or reconnects, when the workspace is no longer the app's.</summary>
    private void FollowWorkspace()
    {
        if (_client is not { } client) return;
        JoinableTaskFactory.RunAsync(async () =>
        {
            try
            {
                await client.FollowWorkspaceAsync(DisposalToken);
            }
            catch (OperationCanceledException)
            {
                // Visual Studio is closing.
            }
        }).FileAndForget("WonderBuild/FollowWorkspace");
    }

    /// <summary>Brings the connected app to the front, or starts one (Ctrl+Alt+D).</summary>
    private async Task FocusBrainAsync()
    {
        if (_client?.Connection is { } connection)
        {
            // editor/attach: the app comes to the front when it works with this window, else it connects (or asks first).
            _log?.Write("Focus Brain: asking the app to come to this window.");
            try
            {
                await connection.AttachAsync();
                // A connection closed just now drops the attach unsent: start or reconnect as when none was there.
                if (connection.IsOpen) return;
                _log?.Write("Focus Brain: the app's connection closed before the request reached it.");
            }
            catch (System.IO.IOException ex)
            {
                // The connection dropped just now: start or reconnect as when none was there.
                _log?.Write($"Focus Brain: the app's connection dropped ({ex.Message}).");
            }
        }
        _log?.Write("Focus Brain: no app is connected; starting one.");
        await LaunchBrainAsync();
    }

    /// <param name="reason">How the app is asked to connect: a command, or the start of Visual Studio.</param>
    // The launch under way: Open at startup and Ctrl+Alt+D (or the menu) meanwhile share it, so the app is never started
    // twice and its questions are not asked twice.
    private Task? _launching;
    private readonly object _launchGate = new();

    private Task LaunchBrainAsync(string reason = EditorProtocol.ReasonCommand)
    {
        lock (_launchGate)
        {
            if (_launching is { IsCompleted: false } running) return running;
            return _launching = LaunchBrainCoreAsync(reason);
        }
    }

    private async Task LaunchBrainCoreAsync(string reason)
    {
        if (_brain == null || _scope == null || _editor == null) return;
        if (_client == null)
        {
            await _editor.ShowMessageAsync($"Contrepoint: {PipeNameEnv} is set without {ProfileRootEnv}; an isolated window needs its own Contrepoint profile.", isWarning: true, DisposalToken);
            return;
        }
        // An app that already runs is asked to connect rather than started a second time.
        if (await _client.ConnectAsync(reason, TimeSpan.Zero, DisposalToken) != null) return;
        if (_apps != null && _brain.Resolve() == null)
        {
            var provided = await _apps.ProvideAsync(_brain.Host, AskAboutAppAsync, PickOwnAppAsync, DisposalToken);
            await JoinableTaskFactory.SwitchToMainThreadAsync(DisposalToken);
            if (provided.Outcome == AppProvision.Cancelled) return;
            if (provided.Outcome == AppProvision.Failed)
            {
                await _editor.ShowMessageAsync($"Contrepoint: {provided.Message}", isWarning: true, DisposalToken);
                return;
            }
            // Only right after a download: the installer logged the full hash, commit, address and attestation command.
            if (provided.Outcome == AppProvision.Installed && provided.Downloaded && _log is { } log)
            {
                await _editor.ShowMessageWithActionAsync(AppRelease.VerifiedMessage(_apps.Version), "Details", () => log.ShowAsync(DisposalToken), DisposalToken);
            }
        }
        var workspace = await _editor.GetWorkspaceAsync(DisposalToken);
        if (_brain.Launch(_scope, _editor.Identity, workspace) is { } error)
        {
            await _editor.ShowMessageAsync($"Contrepoint: {error}", isWarning: true, DisposalToken);
            return;
        }
        if (await _client.ConnectAsync(reason, AppStartWait, DisposalToken) == null)
        {
            _log?.Write($"Open: the app did not connect on '{_client.PipeName}' within {AppStartWait.TotalSeconds:0} s.");
            await _editor.ShowMessageAsync($"Contrepoint: the app did not connect within {AppStartWait.TotalSeconds:0} s. Visual Studio needs a Contrepoint app of this version or newer.", isWarning: true, DisposalToken);
        }
    }

    /// <summary>
    /// The download question, before the first download of a version (an update names the version it replaces). A
    /// standard message box: Yes downloads and verifies, No picks an app the user has, Cancel does nothing; the README
    /// link in the text says how to build it. It says only what the user decides on; the installer logged the full
    /// addresses, folder, hash and attestation command, and the Output window opens on that log behind the question
    /// (a standard message box has no room for a Details button).
    /// </summary>
    private async System.Threading.Tasks.Task<AppChoice> AskAboutAppAsync(AppOffer offer, CancellationToken ct)
    {
        await JoinableTaskFactory.SwitchToMainThreadAsync(ct);
        if (_log != null) await _log.ShowAsync(ct);
        string text = string.Join(Environment.NewLine,
            offer.Summary,
            "",
            "Yes: Download and verify.    No: Use an app I have.    Cancel: not now.",
            $"How to build it: {AppRelease.BuildGuideUrl(offer.Manifest)}",
            "Details: in the Output window, Contrepoint for Visual Studio.");
        int answer = VsShellUtilities.ShowMessageBox(this, text, offer.Title,
            OLEMSGICON.OLEMSGICON_QUERY, OLEMSGBUTTON.OLEMSGBUTTON_YESNOCANCEL, OLEMSGDEFBUTTON.OLEMSGDEFBUTTON_FIRST);
        const int IdYes = 6, IdNo = 7; // Win32 message box results
        if (answer == IdYes)
        {
            _log?.Write($"Downloading the app ({AppRelease.Describe(offer.File)}); progress is logged here.");
            return AppChoice.Download;
        }
        return answer == IdNo ? AppChoice.UseOwn : AppChoice.Cancel;
    }

    /// <summary>Use an app I have: picks its program and stores it in the option the launcher reads. False when nothing was picked.</summary>
    private async System.Threading.Tasks.Task<bool> PickOwnAppAsync(string host, CancellationToken ct)
    {
        await JoinableTaskFactory.SwitchToMainThreadAsync(ct);
        bool godot = AppRelease.IsGodot(host);
        string program = AppRelease.ProgramName(host);
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = godot ? "Choose the cross-platform app (Godot)" : "Choose the Windows app (WPF)",
            Filter = $"{program}|{program}|Programs (*.exe)|*.exe",
            CheckFileExists = true,
        };
        if (dialog.ShowDialog() != true) return false;
        if (godot) Options.GodotBrainExecutablePath = dialog.FileName;
        else Options.BrainExecutablePath = dialog.FileName;
        Options.SaveSettingsToStorage();
        _log?.Write($"Using the app picked by the user: {dialog.FileName}");
        return true;
    }

    /// <summary>The user names the app to start for the app kind in use (a path option): Hands cannot update it.</summary>
    private bool UsesUserSetApp() =>
        Options.BrainHost == BrainHostKind.Godot
            ? !string.IsNullOrWhiteSpace(Options.GodotBrainExecutablePath) || !string.IsNullOrWhiteSpace(Options.GodotEditorPath)
            : !string.IsNullOrWhiteSpace(Options.BrainExecutablePath);

    /// <summary>
    /// The running app is not the one this extension version starts: an info bar says so and offers Close and reopen,
    /// which closes the app the normal way (it writes its history first; its user may cancel) and then opens it as
    /// Ctrl+Alt+D does. Nothing happens without the user's click.
    /// </summary>
    private async Task OfferReopenAsync(string message, HostInfoRequest? app)
    {
        if (_editor == null) return;
        // Raised from the connection's thread: the options page is read on the UI thread only.
        await JoinableTaskFactory.SwitchToMainThreadAsync(DisposalToken);
        // An app the user set by path is theirs to update: reopening would start the same one, and the warning come back.
        if (UsesUserSetApp())
        {
            _log?.Write($"{message} Not shown: the app is set by path in Tools > Options > Contrepoint.");
            // A protocol change still matters: said without Close and reopen, which would start the same app.
            if (UserSetAppCheck.Warning(HandsProtocol.Version, app) is { } protocolWarning)
            {
                await _editor.ShowMessageAsync($"Contrepoint: {protocolWarning}", isWarning: true, DisposalToken);
            }
            return;
        }
        if (!await _editor.ConfirmAsync($"Contrepoint: {message}", StaleAppCheck.ReopenAction, "Not now", DisposalToken)) return;
        await CloseAndReopenAsync(app?.AppPid);
    }

    private async Task CloseAndReopenAsync(int? appPid)
    {
        if (_editor == null || _brain == null || _client == null) return;
        _log?.Write("Close and reopen: asking the running app to close.");
        if (await CloseConnectedBrainAsync() is { } outcome)
        {
            if (outcome == CloseOutcome.Cancelled)
            {
                await _editor.ShowMessageAsync("Contrepoint: the app stays open; closing was cancelled there.", isWarning: false, DisposalToken);
                return;
            }
            if (outcome == CloseOutcome.NoAnswer)
            {
                await _editor.ShowMessageAsync($"Contrepoint: the app did not answer within {CloseRequest.AnswerTimeout.TotalSeconds:0} s, so it was left running.", isWarning: true, DisposalToken);
                return;
            }
            // Gone before the next one starts: a second app on the profile would find it still holding the profile.
            if (appPid is null)
            {
                // An app too old to send its process ID: wait until no Contrepoint app process runs.
                if (!await BrainLauncher.WaitForAppProcessesExitAsync(BrainLauncher.GracefulCloseTimeout, DisposalToken))
                {
                    _log?.Write("Close and reopen: a Contrepoint app process is still running; opening it anyway.");
                }
            }
            else if (!await BrainLauncher.WaitForProcessExitAsync(appPid, BrainLauncher.GracefulCloseTimeout, DisposalToken))
            {
                _log?.Write($"Close and reopen: the app (PID {appPid}) has not exited yet; opening it anyway.");
            }
        }
        await FocusBrainAsync();
    }

    /// <summary>
    /// Asks the connected app to close over the editor pipe (<c>window/closeBrain</c>); it asks its own user first when
    /// there is work to lose. When it closes, gives it time to write its history; only the app this window started is
    /// ended if it then hangs. Null when no app works with this window: nothing was asked.
    /// </summary>
    private async System.Threading.Tasks.Task<CloseOutcome?> CloseConnectedBrainAsync()
    {
        if (_client?.Connection is not { } connection) return null;
        var answer = await connection.CloseAppAsync(DisposalToken);
        if (answer == CloseOutcome.Closing && !await _brain!.WaitForGracefulCloseAsync(() => connection.IsOpen, BrainLauncher.GracefulCloseTimeout, DisposalToken))
        {
            _log?.Write($"Close Brain: the app did not close within {BrainLauncher.GracefulCloseTimeout.TotalSeconds:0} s; ending the one this window started, if any.");
            _brain.EndStartedBrain();
        }
        return answer;
    }

    /// <summary>
    /// Asks the Brain to close. It asks its user first when there is work to lose and answers (CloseRequest): cancelled
    /// leaves it open; no answer within 10 s leaves it as it is; closing gives it time to write its history, after which
    /// only the Brain this window started is ended if it hangs. The window stays ready to connect again either way.
    /// </summary>
    private async Task CloseBrainAsync()
    {
        if (_brain == null || _scope == null || _editor == null) return;
        if (await CloseConnectedBrainAsync() is { } outcome)
        {
            if (outcome == CloseOutcome.Cancelled)
            {
                _log?.Write("Close Brain: the Brain's user kept it open.");
                await _editor.ShowMessageAsync("Contrepoint: the app stays open; closing was cancelled there.", isWarning: false, DisposalToken);
                return;
            }
            if (outcome == CloseOutcome.NoAnswer)
            {
                _log?.Write($"Close Brain: no answer within {CloseRequest.AnswerTimeout.TotalSeconds:0} s; the Brain is left as it is.");
                await _editor.ShowMessageAsync($"Contrepoint: the app did not answer within {CloseRequest.AnswerTimeout.TotalSeconds:0} s, so it was left running.", isWarning: true, DisposalToken);
                return;
            }
            await _editor.ShowMessageAsync("Contrepoint: the Contrepoint app is closed.", isWarning: false, DisposalToken);
            return;
        }

        // Not connected: only end a Brain this window started that never connected. A Brain that already connected once
        // may now be in use by another editor window, so it is left running. One this window started that has already
        // exited is simply closed: there is nothing left running to report.
        if (!_brain.EverConnected || _brain.StartedBrainHasExited)
        {
            _brain.EndStartedBrain();
            await _editor.ShowMessageAsync("Contrepoint: the Contrepoint app is closed.", isWarning: false, DisposalToken);
        }
        else
        {
            _log?.Write("Close Brain: not connected to the Brain (it may be in use by another window); leaving the app running.");
            await _editor.ShowMessageAsync("Contrepoint: the app is not connected to this window and was left running.", isWarning: false, DisposalToken);
        }
    }

    /// <summary>
    /// <c>window/reload</c> in a test window (from the e2e runner, on the editor pipe): drops unsaved buffers when asked
    /// (reloads them from disk), then restarts Visual Studio, which loads the newest installed extension. The answer goes
    /// out before the restart.
    /// </summary>
    private async System.Threading.Tasks.Task<object> RestartAsync(bool discardUnsaved, CancellationToken ct)
    {
        var discarded = new System.Collections.Generic.List<string>();
        if (discardUnsaved && _editor != null)
        {
            foreach (string path in await _editor.GetDirtyFilesAsync(ct))
            {
                if (!await _editor.ReloadFromDiskAsync(path, expectedVersion: null, ct)) throw new InvalidOperationException($"Could not discard unsaved changes in: {path}");
                discarded.Add(path);
            }
        }

        _log?.Write($"Restarting Visual Studio for a fresh Hands (discarded: {discarded.Count}).");
        // After this answer is written; tracked by Visual Studio's own task factory, so a failure is reported, not lost.
        JoinableTaskFactory.RunAsync(async () =>
        {
            await Task.Delay(250, DisposalToken);
            await JoinableTaskFactory.SwitchToMainThreadAsync(DisposalToken);
            if (await GetServiceAsync(typeof(SVsShell)) is IVsShell4 shell) shell.Restart((uint)__VSRESTARTTYPE.RESTART_Normal);
        }).FileAndForget("WonderBuild/Restart");
        return new { scheduled = true, discarded };
    }

    /// <summary>The folder Visual Studio installed Hands in.</summary>
    private static string? ExtensionDirectory => System.IO.Path.GetDirectoryName(typeof(HandsPackage).Assembly.Location);

    /// <summary>The repository this Hands was built from (stamped at build), for its Brain builds and Godot project.</summary>
    private static string? RepositoryRoot =>
        typeof(HandsPackage).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == "RepositoryRoot")?.Value is { Length: > 0 } root
        && System.IO.Directory.Exists(root) ? root : null;

    protected override void Dispose(bool disposing)
    {
#pragma warning disable VSTHRD010 // Visual Studio disposes packages on its UI thread; Close checks it.
        if (disposing) Close();
#pragma warning restore VSTHRD010
        base.Dispose(disposing);
    }

    /// <summary>
    /// Leaves the app (<c>editor/leaving</c> <c>windowClosing</c>, waited for at most <see cref="LeaveWait"/>) and drops the
    /// connection; Visual Studio disposes packages on its UI thread. The app's session for this window ends with it and
    /// the app stays open, as with VS Code; it is never closed from here.
    /// </summary>
    private void Close()
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        Microsoft.VisualStudio.Shell.Events.SolutionEvents.OnAfterOpenSolution -= OnWorkspaceChanged;
        Microsoft.VisualStudio.Shell.Events.SolutionEvents.OnAfterOpenFolder -= OnWorkspaceChanged;
        Microsoft.VisualStudio.Shell.Events.SolutionEvents.OnAfterCloseSolution -= OnWorkspaceChanged;
        Microsoft.VisualStudio.Shell.Events.SolutionEvents.OnAfterCloseFolder -= OnWorkspaceChanged;
        if (_options != null) _options.Saved -= OnOptionsSaved;
        if (_client is { } client)
        {
            try
            {
                // The notice is written off the UI thread (the peer's awaits do not come back to it); bounded, so a
                // stuck app never holds up Visual Studio's exit.
                ThreadHelper.JoinableTaskFactory.Run(async () =>
                {
                    _ = await Task.WhenAny(client.LeaveAsync(EditorProtocol.LeavingWindowClosing), Task.Delay(LeaveWait));
                });
            }
            catch (Exception ex)
            {
                _log?.Write($"Leaving the app failed: {ex.Message}");
            }
        }
        _client?.Dispose();
        _editor?.Dispose();
        _apps?.Dispose();
    }
}
