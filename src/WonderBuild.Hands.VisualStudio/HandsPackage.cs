using System;
using System.ComponentModel.Design;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.VisualStudio;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using WonderBuild.Core.Ipc;
using WonderBuild.Hands.Host;
using WonderBuild.Hands.Host.Brain;
using WonderBuild.Hands.Host.Locator;
using WonderBuild.Hands.Host.Rpc;
using WonderBuild.Hands.Host.Workspace;
using Task = System.Threading.Tasks.Task;

namespace WonderBuild.Hands.VisualStudio;

/// <summary>
/// Starts with Visual Studio (in the background) and serves the Hands pipe for this window until it closes. The pipe is
/// <c>WB_HANDS_PIPE</c> when that is set (test and automation windows), else the shared default, else this window's
/// own fallback when another editor window already serves the default (docs/hands-protocol.md, Transport).
/// Tools > WonderBuild starts, focuses and closes the Brain; Tools > Options > WonderBuild holds the settings.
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

    private static readonly Guid CommandSet = new("6a64d980-e395-4d72-a918-267c6cd6e459");
    private const int FocusBrainId = 0x0100;
    private const int LaunchBrainId = 0x0101;
    private const int CloseBrainId = 0x0102;

    /// <summary>How long closing waits for the Brain to take window/hostDetaching (VS Code Hands waits as long).</summary>
    private static readonly TimeSpan DetachTimeout = TimeSpan.FromMilliseconds(500);

    private HandsLog? _log;
    private VsEditorHost? _editor;
    private HandsCommands? _commands;
    private PipeClaim? _pipe;
    private HandsPipeServer? _server;
    private BrainLauncher? _brain;
    private BrainScope? _scope;

    /// <summary>Warns once per connection when the running app is not the one this extension version starts.</summary>
    private StaleAppNotice? _staleApp;

    /// <summary>Gets the app for this extension's version when none is found (released builds only; null in development builds).</summary>
    private AppInstaller? _apps;

    /// <summary>
    /// A test window (an automation agent is bound to it) holds no user work, so it may be restarted over the pipe
    /// (<c>window/reload</c>), as VS Code Hands allows in automation windows.
    /// </summary>
    private static bool IsAutomationWindow => !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(AutomationPipeEnv));

    /// <summary>What this Hands offers.</summary>
    private static HostCapabilities Capabilities => new(
        Decorations: true,
        DiffView: true,
        ReliableSaveSignal: true,
        ProblemsPush: true,
        DiagnosticsForUnopenedFiles: false,
        WindowReload: IsAutomationWindow,
        ClipboardPaste: true);

    private HandsOptions Options => (HandsOptions)GetDialogPage(typeof(HandsOptions));

    protected override async Task InitializeAsync(CancellationToken cancellationToken, IProgress<ServiceProgressData> progress)
    {
        await JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
        _log = await HandsLog.CreateAsync(this, cancellationToken);
        _editor = await VsEditorHost.CreateAsync(this, _log, cancellationToken);
        // A development build (stamped with its repository) uses the repository's builds and never offers a download.
        if (RepositoryRoot == null && _editor.Identity.HandsVersion is { Length: > 0 } appVersion) _apps = AppInstaller.ForVisualStudio(appVersion, _log.Write);
        var apps = _apps;
        _brain = new BrainLauncher(() => Options.ToBrainSettings(), ExtensionDirectory, RepositoryRoot, _log.Write, downloadedApp: apps == null ? null : host => apps.FindInstalled(host));

        var locator = new CoreLocator();
        locator.Warm();
        _commands = new HandsCommands(_editor, locator, Capabilities, _log.Write)
        {
            KnowledgeFiles = () => Options.KnowledgeFileList(),
        };
        if (IsAutomationWindow) _commands.ReloadWindow = RestartAsync;
        // Never in test windows: their drivers call host/getInfo without describing an app.
        if (!IsAutomationWindow)
        {
            _staleApp = new StaleAppNotice(_editor.Identity.HandsVersion, HandsCommands.ProtocolVersion,
                (message, app) => JoinableTaskFactory.RunAsync(() => OfferReopenAsync(message, app)).FileAndForget("WonderBuild/StaleApp"));
            _commands.AppDescribed = _staleApp.AppDescribed;
        }
        var router = _commands.CreateRouter();

        try
        {
            _pipe = PipeNames.Choose(Environment.GetEnvironmentVariable(PipeNameEnv), HostKind, Process.GetCurrentProcess().Id);
            _scope = new BrainScope(_pipe.Scope, _pipe.Name, Environment.GetEnvironmentVariable(ProfileRootEnv)?.Trim() is { Length: > 0 } root ? root : null);
            _server = new HandsPipeServer(_pipe.Name, router, _log.Write);
            _commands.Notify = _server.Notify;
            _server.Connected += () =>
            {
                _staleApp?.Connected();
                _brain?.MarkConnected();
                _ = _commands.OnBrainConnectedAsync(DisposalToken);
            };
            _server.Start();
            await _editor.WatchProblemsAsync(cancellationToken);
            _log.Write($"Hands {_editor.Identity.HandsVersion} serving pipe '{_pipe.Name}' ({_pipe.Scope}).");
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
        {
            _log.Write($"Hands could not serve its pipe: {ex.Message}");
            return;
        }

        _editor.ActiveDocumentChanged += (path, version) =>
        {
            if (!CommitDiff.IsTemporaryFile(path)) _server?.Notify("workspace/activeFileChanged", new { filePath = path, version });
        };

        if (await GetServiceAsync(typeof(IMenuCommandService)) is OleMenuCommandService menus)
        {
            menus.AddCommand(new MenuCommand((_, _) => JoinableTaskFactory.RunAsync(FocusBrainAsync).FileAndForget("WonderBuild/FocusBrain"), new CommandID(CommandSet, FocusBrainId)));
            menus.AddCommand(new MenuCommand((_, _) => JoinableTaskFactory.RunAsync(LaunchBrainAsync).FileAndForget("WonderBuild/LaunchBrain"), new CommandID(CommandSet, LaunchBrainId)));
            menus.AddCommand(new MenuCommand((_, _) => JoinableTaskFactory.RunAsync(CloseBrainAsync).FileAndForget("WonderBuild/CloseBrain"), new CommandID(CommandSet, CloseBrainId)));
        }

        if (Options.AutoLaunchBrain) await LaunchBrainAsync();
    }

    /// <summary>Brings the connected Brain to the front, or starts one (Ctrl+Alt+D).</summary>
    private async Task FocusBrainAsync()
    {
        if (_server is { IsConnected: true })
        {
            _log?.Write("Focus Brain: asking the connected Brain to come to the front.");
            _server.Notify("window/focusBrain", new { });
            return;
        }
        _log?.Write("Focus Brain: no Brain is connected; starting one.");
        await LaunchBrainAsync();
    }

    private async Task LaunchBrainAsync()
    {
        if (_brain == null || _scope == null || _editor == null) return;
        if (_scope.Kind == PipeScope.Isolated && _scope.ProfileRoot == null)
        {
            await _editor.ShowMessageAsync($"Contrepoint: {PipeNameEnv} is set without {ProfileRootEnv}; an isolated window needs its own Contrepoint profile.", isWarning: true, DisposalToken);
            return;
        }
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
        // An app the user set by path is theirs to update: reopening would start the same one, and the warning come back.
        if (UsesUserSetApp())
        {
            _log?.Write($"{message} Not shown: the app is set by path in Tools > Options > Contrepoint.");
            // A protocol change still matters: said without Close and reopen, which would start the same app.
            if (UserSetAppCheck.Warning(HandsCommands.ProtocolVersion, app) is { } protocolWarning)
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
        if (_editor == null || _brain == null || _commands == null) return;
        _log?.Write("Close and reopen: asking the running app to close.");
        if (_server is { IsConnected: true } server)
        {
            var outcome = await CloseConnectedBrainAsync(server);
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
    /// Asks the connected Brain to close (CloseRequest). When it closes, gives it time to write its history; only the
    /// Brain this window started is ended if it then hangs.
    /// </summary>
    private async System.Threading.Tasks.Task<CloseOutcome> CloseConnectedBrainAsync(HandsPipeServer server)
    {
        var outcome = await _commands!.CloseRequests.AskAsync(
            () => server.Notify("window/closeBrain", new { }),
            () => server.IsConnected,
            CloseRequest.AnswerTimeout,
            DisposalToken);
        if (outcome == CloseOutcome.Closing && !await _brain!.WaitForGracefulCloseAsync(() => server.IsConnected, BrainLauncher.GracefulCloseTimeout, DisposalToken))
        {
            _log?.Write($"Close Brain: the Brain did not close within {BrainLauncher.GracefulCloseTimeout.TotalSeconds:0} s; ending the one this window started, if any.");
            _brain.EndStartedBrain();
        }
        return outcome;
    }

    /// <summary>
    /// Asks the Brain to close. It asks its user first when there is work to lose and answers (CloseRequest): cancelled
    /// leaves it open; no answer within 10 s leaves it as it is; closing gives it time to write its history, after which
    /// only the Brain this window started is ended if it hangs. The pipe keeps serving either way.
    /// </summary>
    private async Task CloseBrainAsync()
    {
        if (_brain == null || _scope == null || _editor == null || _commands == null) return;
        if (_server is { IsConnected: true } server)
        {
            var outcome = await CloseConnectedBrainAsync(server);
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
    /// <c>window/reload</c> in a test window: drops unsaved buffers when asked (reloads them from disk), then restarts
    /// Visual Studio, which loads the newest installed Hands. The answer goes out before the restart.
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
        _ = Task.Run(async () =>
        {
            await Task.Delay(250);
            await JoinableTaskFactory.SwitchToMainThreadAsync();
            if (await GetServiceAsync(typeof(SVsShell)) is IVsShell4 shell) shell.Restart((uint)__VSRESTARTTYPE.RESTART_Normal);
        });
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
    /// Stops serving the pipe; Visual Studio disposes packages on its UI thread. A connected Brain is told this window is
    /// leaving (window/hostDetaching) and stays open, as with VS Code; it is never closed from here.
    /// </summary>
    private void Close()
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (_server != null)
        {
            // Never needs the UI thread, and waits at most DetachTimeout: closing Visual Studio does not hang on the Brain.
            ThreadHelper.JoinableTaskFactory.Run(() => _server.DetachAsync(DetachTimeout));
        }
        _server?.Dispose();
        _pipe?.Dispose();
        _commands?.Dispose();
        _editor?.Dispose();
        _apps?.Dispose();
    }
}
