using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Godot;
using Serilog;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.Ipc;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.Common.Interop;

namespace WonderBuild.Brain.Godot.Adapters;

/// <summary>Host window requests for Godot: focus, focus host editor, and close. The Brain is a standalone window; it never docks.</summary>
public sealed class GodotHostDockingService : IHostDockingService
{
    private readonly Func<Window?> _windowAccessor;
    private readonly Action _requestClose;
    private readonly Func<Task<bool>>? _confirmClose;
    private readonly bool _suppressFocusRequests;
    private readonly IEditorPeripheral _peripheral;
    private bool _supportsWindowActivation;
    private int _activationProbeVersion;
    private long _lastActivationGesture;
    private int _hostPid;
    private HostEditorProfile _hostProfile = HostEditorProfiles.VsCodeFamily;
    private readonly object _windowGate = new();
    private string? _workspaceName;
    private IntPtr _brainHwnd = IntPtr.Zero;
    private IntPtr _hostHwnd = IntPtr.Zero;
    private int _unixFocusInFlight;
    // DisplayServer can only be read on the main thread, but FocusHost is often called from a pool thread (an await
    // with ConfigureAwait(false)), so the backend is read once on the main thread and kept.
    private string? _displayBackend;
    private readonly Action<string, string>? _notifyIfUnfocused;
    // One notice a run for each reason the app steps aside.
    private int _pasteNoticeShown;
    private int _showCodeNoticeShown;
    // The window's mode before it stepped aside for a paste, so coming back restores a maximized window as maximized.
    private Window.ModeEnum? _modeBeforeStepAside;

    public GodotHostDockingService(Func<Window?> windowAccessor, Action requestClose, IEditorPeripheral peripheral, bool suppressFocusRequests = false, Func<Task<bool>>? confirmClose = null, Action<string, string>? notifyIfUnfocused = null)
    {
        _confirmClose = confirmClose;
        _notifyIfUnfocused = notifyIfUnfocused;
        _windowAccessor = windowAccessor ?? throw new ArgumentNullException(nameof(windowAccessor));
        _requestClose = requestClose ?? throw new ArgumentNullException(nameof(requestClose));
        _peripheral = peripheral ?? throw new ArgumentNullException(nameof(peripheral));
        _suppressFocusRequests = suppressFocusRequests;
        _workspaceName = System.Environment.GetEnvironmentVariable("WB_WORKSPACE_NAME");
        if (int.TryParse(System.Environment.GetEnvironmentVariable("WB_HOST_PID"), out var envPid))
        {
            _hostPid = envPid;
        }

        bool onMainThread = OS.GetMainThreadId() == OS.GetThreadCallerId();
        if (OperatingSystem.IsWindows() && onMainThread)
        {
            TryCacheBrainWindowHandleOnMainThread();
        }

        if (OperatingSystem.IsLinux())
        {
            if (onMainThread) CacheDisplayBackendOnMainThread();
            else Callable.From(CacheDisplayBackendOnMainThread).CallDeferred();
        }
    }

    private void CacheDisplayBackendOnMainThread()
    {
        try
        {
            string backend = DisplayServer.GetName();
            if (!string.IsNullOrWhiteSpace(backend)) Volatile.Write(ref _displayBackend, backend);
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "[GodotHostDocking] Failed to read the display backend.");
        }
    }

    public void RequestFocus()
    {
        if (_suppressFocusRequests)
        {
            Log.Debug("[GodotHostDocking] Focus request ignored: automation run.");
            return;
        }

        if (OperatingSystem.IsWindows())
        {
            IntPtr cachedHwnd;
            lock (_windowGate) cachedHwnd = _brainHwnd;

            if (WindowsWindowFocus.IsWindowValid(cachedHwnd) && WindowsWindowFocus.BringToFrontAndFocus(cachedHwnd))
            {
                return;
            }
        }

        if (OS.GetMainThreadId() != OS.GetThreadCallerId())
        {
            Callable.From(RequestFocusOnMainThread).CallDeferred();
            return;
        }

        RequestFocusOnMainThread();
    }

    private IntPtr TryCacheBrainWindowHandleOnMainThread()
    {
        try
        {
            var window = _windowAccessor();
            int windowId = window != null && GodotObject.IsInstanceValid(window)
                ? window.GetWindowId()
                : (int)DisplayServer.MainWindowId;
            var hwnd = (IntPtr)DisplayServer.WindowGetNativeHandle(DisplayServer.HandleType.WindowHandle, windowId);
            if (hwnd != IntPtr.Zero)
            {
                lock (_windowGate) _brainHwnd = hwnd;
            }
            return hwnd;
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "[GodotHostDocking] Failed to resolve Brain window handle.");
            return IntPtr.Zero;
        }
    }

    private void RequestFocusOnMainThread()
    {
        try
        {
            var window = _windowAccessor();
            int windowId = window != null && GodotObject.IsInstanceValid(window)
                ? window.GetWindowId()
                : (int)DisplayServer.MainWindowId;

            if (OperatingSystem.IsWindows())
            {
                var hwnd = TryCacheBrainWindowHandleOnMainThread();
                if (hwnd != IntPtr.Zero)
                {
                    if (WindowsWindowFocus.BringToFrontAndFocus(hwnd)) return;
                    Log.Debug("[GodotHostDocking] Win32 foreground focus failed; falling back to DisplayServer.WindowMoveToForeground.");
                }

                DisplayServer.WindowMoveToForeground(windowId);
                return;
            }

            if (window != null && GodotObject.IsInstanceValid(window) && window.Mode == Window.ModeEnum.Minimized)
            {
                window.Mode = _modeBeforeStepAside is { } before && before != Window.ModeEnum.Minimized ? before : Window.ModeEnum.Windowed;
            }
            _modeBeforeStepAside = null;

            DisplayServer.WindowMoveToForeground(windowId);
            if (!DisplayServer.WindowIsFocused(windowId))
            {
                DisplayServer.WindowRequestAttention(windowId);
            }
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "[GodotHostDocking] Failed to bring window to foreground.");
        }
    }

    /// <inheritdoc/>
    public Task<bool> ConfirmCloseAsync() => _confirmClose?.Invoke() ?? Task.FromResult(true);

    public void RequestClose()
    {
        try
        {
            Callable.From(_requestClose).CallDeferred();
        }
        catch (Exception ex)
        {
            Log.Error(ex, "[GodotHostDocking] Failed to request that the Brain close.");
        }
    }

    public void FocusHost()
    {
        HostEditorProfile revealProfile;
        lock (_windowGate) revealProfile = _hostProfile;
        EditorTabReveal.AfterFocus(_peripheral, revealProfile);
        if (OperatingSystem.IsWindows())
        {
            FocusHostWindows();
            return;
        }

        if (!(OperatingSystem.IsMacOS() || OperatingSystem.IsLinux())) return;
        if (Interlocked.CompareExchange(ref _unixFocusInFlight, 1, 0) != 0) return;

        string? workspace;
        HostEditorProfile profile;
        lock (_windowGate) (workspace, profile) = (_workspaceName, _hostProfile);
        if (OperatingSystem.IsLinux() && OS.GetMainThreadId() == OS.GetThreadCallerId()) CacheDisplayBackendOnMainThread();
        string? backend = Volatile.Read(ref _displayBackend);
        _ = Task.Run(() =>
        {
            try
            {
                if (!UnixHostWindowFocus.FocusHostWindow(workspace, backend, profile))
                {
                    Log.Debug("[GodotHostDocking] Could not focus host editor window (workspace '{Workspace}', backend '{Backend}').",
                        workspace, backend ?? "unknown");
                }
            }
            catch (Exception ex)
            {
                Log.Debug(ex, "[GodotHostDocking] Failed to focus host editor window.");
            }
            finally
            {
                Volatile.Write(ref _unixFocusInFlight, 0);
            }
        });
    }

    internal void RecordActivationGesture() => _lastActivationGesture = Stopwatch.GetTimestamp();

    public string? PrepareHostActivation()
    {
        if (!OperatingSystem.IsLinux() || _suppressFocusRequests || !_peripheral.IsConnected ||
            !Volatile.Read(ref _supportsWindowActivation) ||
            !string.Equals(Volatile.Read(ref _displayBackend), "X11", StringComparison.OrdinalIgnoreCase) ||
            string.IsNullOrEmpty(System.Environment.GetEnvironmentVariable("WAYLAND_DISPLAY")) ||
            !X11EditorActivation.IsAvailable ||
            OS.GetMainThreadId() != OS.GetThreadCallerId() || _lastActivationGesture == 0 ||
            // Only proves the click started this; the X time is read now. Arm may first wait for a disarm round trip.
            Stopwatch.GetElapsedTime(_lastActivationGesture) > TimeSpan.FromSeconds(1) ||
            _windowAccessor()?.HasFocus() != true)
            return null;

        _lastActivationGesture = 0;
        try
        {
            return X11EditorActivation.CreateStartupId();
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or InvalidOperationException)
        {
            Log.Debug(ex, "[GodotHostDocking] Could not start Linux editor activation.");
            return null;
        }
    }

    public async Task FocusHostAsync(string? activationToken, CancellationToken ct = default)
    {
        if (!OperatingSystem.IsLinux() || activationToken == null)
        {
            FocusHost();
            return;
        }

        if (await TryActivateWithTokenAsync(activationToken, ct).ConfigureAwait(false)) return;

        ct.ThrowIfCancellationRequested();
        FocusHost();
    }

    /// <inheritdoc/>
    public async Task FocusHostOrStepAsideAsync(string? activationToken, bool forPaste, CancellationToken ct = default)
    {
        if (!OperatingSystem.IsLinux() || _suppressFocusRequests || !IsWaylandSession())
        {
            await FocusHostAsync(activationToken, ct).ConfigureAwait(false);
            return;
        }

        if (activationToken != null && await TryActivateWithTokenAsync(activationToken, ct).ConfigureAwait(false)) return;
        // No token (no click just before, or no startup notification here): an editor that can raise itself without
        // one (VS Code under XWayland with wb.raiseWithCommandLine) still can.
        if (activationToken == null && Volatile.Read(ref _supportsWindowActivation) && _peripheral.IsConnected &&
            await TryActivateWithoutTokenAsync(ct).ConfigureAwait(false)) return;
        ct.ThrowIfCancellationRequested();

        string? workspace;
        HostEditorProfile profile;
        lock (_windowGate) (workspace, profile) = (_workspaceName, _hostProfile);
        string? backend = Volatile.Read(ref _displayBackend);
        bool focused;
        try
        {
            focused = await Task.Run(() => UnixHostWindowFocus.FocusHostWindow(workspace, backend, profile), ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Debug(ex, "[GodotHostDocking] Failed to focus host editor window.");
            focused = false;
        }
        if (focused) return;

        // GNOME on Wayland lets no app raise another's window, and stock VS Code takes no activation token: the app
        // steps aside instead, so the desktop gives the focus to the window below it, normally the editor. Unless the
        // user turned that off (Settings › General › Minimize to Show the Editor): then they switch to the editor.
        if (!UserSettingsManager.Instance.Current.MinimizeToShowEditor)
        {
            Log.Information("[GodotHostDocking] The desktop does not let the app bring the editor forward; the app stays in front (Minimize to Show the Editor is off).");
            return;
        }
        Callable.From(() => StepAside(forPaste)).CallDeferred();
    }

    private static bool IsWaylandSession() =>
        !string.IsNullOrEmpty(System.Environment.GetEnvironmentVariable("WAYLAND_DISPLAY")) ||
        string.Equals(System.Environment.GetEnvironmentVariable("XDG_SESSION_TYPE"), "wayland", StringComparison.OrdinalIgnoreCase);

    private void StepAside(bool forPaste)
    {
        try
        {
            var window = _windowAccessor();
            if (window == null || !GodotObject.IsInstanceValid(window) || window.Mode == Window.ModeEnum.Minimized) return;

            _modeBeforeStepAside = window.Mode;
            window.Mode = Window.ModeEnum.Minimized;
            Log.Information("[GodotHostDocking] The desktop does not let the app bring the editor forward: the app stepped aside ({Purpose}).",
                forPaste ? "for the paste" : "to show the editor");

            // Once a run, and only when the focus went somewhere: the minimize has to settle before the app is unfocused.
            if (_notifyIfUnfocused != null && Interlocked.Exchange(ref forPaste ? ref _pasteNoticeShown : ref _showCodeNoticeShown, 1) == 0)
            {
                window.GetTree()?.CreateTimer(0.5).Connect(SceneTreeTimer.SignalName.Timeout, Callable.From(() => _notifyIfUnfocused(
                    forPaste ? "Paste the change in your editor" : "The code is open in your editor",
                    "This desktop does not let Contrepoint bring the editor forward, so the app stepped aside. If the editor is not in front, click it"
                        + (forPaste ? $", then paste ({EditorKeyHints.For(() => _peripheral.HostInfo.Keys).Paste})." : "."))));
            }
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "[GodotHostDocking] Failed to step aside.");
        }
    }

    /// <summary>Hands the token to the editor; true when the editor came forward with it. Ends an unused token.</summary>
    private async Task<bool> TryActivateWithTokenAsync(string activationToken, CancellationToken ct)
    {
        bool activated = false;
        try
        {
            ct.ThrowIfCancellationRequested();
            activated = await _peripheral.ActivateWindowAsync(activationToken, ct).ConfigureAwait(false);
            if (!activated) Log.Debug("[GodotHostDocking] The editor declined the Linux activation request.");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Debug(ex, "[GodotHostDocking] Linux editor activation failed.");
        }
        finally
        {
            // An unused token keeps the desktop's busy cursor until its timeout; ending a used one is harmless. The
            // editor may also come forward without using it (VS Code raised by its command line under XWayland).
            CancelHostActivation(activationToken);
        }
        return activated;
    }

    private async Task<bool> TryActivateWithoutTokenAsync(CancellationToken ct)
    {
        try
        {
            bool activated = await _peripheral.ActivateWindowAsync(null, ct).ConfigureAwait(false);
            if (!activated) Log.Debug("[GodotHostDocking] The editor could not come forward without an activation token.");
            return activated;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Debug(ex, "[GodotHostDocking] Linux editor activation without a token failed.");
            return false;
        }
    }

    public void CancelHostActivation(string? activationToken)
    {
        if (!OperatingSystem.IsLinux() || string.IsNullOrEmpty(activationToken) || !X11EditorActivation.IsAvailable) return;
        try
        {
            X11EditorActivation.CompleteStartupId(activationToken);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or InvalidOperationException)
        {
            Log.Debug(ex, "[GodotHostDocking] Could not end the Linux editor activation.");
        }
    }

    private void FocusHostWindows()
    {
        try
        {
            IntPtr hwnd;
            string? workspace;
            int hostPid;
            HostEditorProfile profile;
            lock (_windowGate)
            {
                hwnd = _hostHwnd;
                workspace = _workspaceName;
                hostPid = _hostPid;
                profile = _hostProfile;
            }

            if (hwnd == IntPtr.Zero || !WindowsWindowFocus.IsWindowValid(hwnd))
            {
                hwnd = WindowsWindowFocus.FindHostEditorWindow(hostPid, workspace, profile);
                lock (_windowGate) _hostHwnd = hwnd;
            }

            if (hwnd != IntPtr.Zero)
            {
                if (!WindowsWindowFocus.FocusHostWindow(hwnd))
                {
                    Log.Debug("[GodotHostDocking] Failed to focus host editor window (PID {HostPid}, workspace '{Workspace}').", hostPid, workspace);
                }
            }
            else
            {
                Log.Debug("[GodotHostDocking] No host editor window found (PID {HostPid}, workspace '{Workspace}').", hostPid, workspace);
            }
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "[GodotHostDocking] Failed to focus host editor window.");
        }
    }

    public void SetHostWorkspace(string? workspaceName)
    {
        if (string.IsNullOrWhiteSpace(workspaceName)) return;

        int hostPid;
        HostEditorProfile profile;
        lock (_windowGate) (_workspaceName, hostPid, profile) = (workspaceName, _hostPid, _hostProfile);
        if (OperatingSystem.IsWindows())
        {
            IntPtr found = WindowsWindowFocus.FindHostEditorWindow(hostPid, workspaceName, profile);
            lock (_windowGate) _hostHwnd = found;
        }
    }

    public void SetHostEditor(string? hostKind, int pid, string? workspaceName)
    {
        var profile = HostEditorProfiles.For(hostKind);
        int hostPid;
        string? workspace;
        lock (_windowGate)
        {
            _hostProfile = profile;
            if (pid > 0) _hostPid = pid;
            if (!string.IsNullOrWhiteSpace(workspaceName)) _workspaceName = workspaceName;
            (hostPid, workspace) = (_hostPid, _workspaceName);
        }

        if (OperatingSystem.IsWindows())
        {
            IntPtr found = WindowsWindowFocus.FindHostEditorWindow(hostPid, workspace, profile);
            lock (_windowGate) _hostHwnd = found;
        }
        Log.Debug("[GodotHostDocking] Host editor {HostKind} (pid {Pid}, workspace '{Workspace}').", profile.HostKind, hostPid, workspace);

        if (OperatingSystem.IsLinux() && !_suppressFocusRequests &&
            !string.IsNullOrEmpty(System.Environment.GetEnvironmentVariable("WAYLAND_DISPLAY")))
        {
            int probeVersion = Interlocked.Increment(ref _activationProbeVersion);
            Volatile.Write(ref _supportsWindowActivation, false);
            _ = ProbeWindowActivationAsync(probeVersion, CancellationToken.None);
        }
    }

    private async Task ProbeWindowActivationAsync(int probeVersion, CancellationToken ct)
    {
        try
        {
            bool supported = await _peripheral.SupportsWindowActivationAsync(ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            if (probeVersion == Volatile.Read(ref _activationProbeVersion))
                Volatile.Write(ref _supportsWindowActivation, supported);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Debug(ex, "[GodotHostDocking] Linux editor activation capability could not be read.");
        }
    }
}
