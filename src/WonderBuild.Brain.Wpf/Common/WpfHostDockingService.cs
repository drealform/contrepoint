using System;
using System.Threading.Tasks;
using System.Windows;
using WonderBuild.Brain.Wpf.Interop;
using WonderBuild.Core.Ipc;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.Common.Interop;

namespace WonderBuild.Brain.Wpf.Common;

public sealed class WpfHostDockingService : IHostDockingService
{
    private readonly Func<Window?> _windowAccessor;
    private readonly bool _suppressFocusRequests;
    private readonly Func<IEditorPeripheral?> _peripheral;
    private int _hostPid;
    private HostEditorProfile _hostProfile = HostEditorProfiles.VsCodeFamily;
    private string? _workspaceName;
    private IntPtr _hostHwnd = IntPtr.Zero;

    /// <param name="suppressFocusRequests">
    /// True for unattended automation runs: editor-initiated focus requests must not pull the Brain in front of the user.
    /// </param>
    /// <param name="peripheral">The editor link, read lazily, to ask a terminal editor to reveal its own tab.</param>
    public WpfHostDockingService(Func<Window?> windowAccessor, bool suppressFocusRequests = false, Func<IEditorPeripheral?>? peripheral = null)
    {
        _windowAccessor = windowAccessor ?? throw new ArgumentNullException(nameof(windowAccessor));
        _suppressFocusRequests = suppressFocusRequests;
        _peripheral = peripheral ?? (() => null);
        _workspaceName = Environment.GetEnvironmentVariable("WB_WORKSPACE_NAME");
        if (int.TryParse(Environment.GetEnvironmentVariable("WB_HOST_PID"), out var envPid))
        {
            _hostPid = envPid;
        }
    }

    public WpfHostDockingService(Window window)
        : this(() => window)
    {
        ArgumentNullException.ThrowIfNull(window);
    }

    private Window? Window => _windowAccessor() ?? Application.Current?.MainWindow;

    public void RequestFocus()
    {
        if (_suppressFocusRequests)
        {
            Serilog.Log.Debug("[Docking] Focus request ignored: automation run.");
            return;
        }

        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher != null && !dispatcher.CheckAccess())
        {
            dispatcher.BeginInvoke(() => Window?.BringToFrontAndFocus());
            return;
        }

        Window?.BringToFrontAndFocus();
    }

    /// <inheritdoc/>
    public Task<bool> ConfirmCloseAsync()
    {
        var targetWindow = Window;
        if (targetWindow is not MainWindow main) return Task.FromResult(true);
        if (main.Dispatcher.HasShutdownStarted || main.Dispatcher.HasShutdownFinished) return Task.FromResult(true);
        return main.Dispatcher.CheckAccess()
            ? main.ConfirmExitAsync()
            : main.Dispatcher.InvokeAsync(main.ConfirmExitAsync).Task.Unwrap();
    }

    public void RequestClose()
    {
        var targetWindow = Window;
        if (targetWindow == null) return;
        if (targetWindow.Dispatcher.HasShutdownStarted || targetWindow.Dispatcher.HasShutdownFinished) return;

        void DoClose()
        {
            if (targetWindow is MainWindow main)
            {
                main.CloseFromPeripheral();
            }
            else
            {
                targetWindow.Close();
            }
        }

        if (targetWindow.Dispatcher.CheckAccess())
        {
            DoClose();
        }
        else
        {
            targetWindow.Dispatcher.Invoke(DoClose);
        }
    }

    public void SetHostWorkspace(string? workspaceName)
    {
        if (!string.IsNullOrWhiteSpace(workspaceName))
        {
            _workspaceName = workspaceName;
            _hostHwnd = WindowManipulationExtensions.FindTopLevelWindow(_hostPid, _workspaceName, _hostProfile);
        }
    }

    public void SetHostEditor(string? hostKind, int pid, string? workspaceName)
    {
        _hostProfile = HostEditorProfiles.For(hostKind);
        if (pid > 0) _hostPid = pid;
        if (!string.IsNullOrWhiteSpace(workspaceName)) _workspaceName = workspaceName;
        _hostHwnd = WindowManipulationExtensions.FindTopLevelWindow(_hostPid, _workspaceName, _hostProfile);
        Serilog.Log.Debug("[Docking] Host editor {HostKind} (pid {Pid}, workspace '{Workspace}'): window {Found}.",
            _hostProfile.HostKind, _hostPid, _workspaceName, _hostHwnd == IntPtr.Zero ? "not found yet" : "found");
    }

    public void FocusHost()
    {
        if (_hostHwnd == IntPtr.Zero || !WindowManipulationExtensions.IsWindowValid(_hostHwnd))
        {
            _hostHwnd = WindowManipulationExtensions.FindTopLevelWindow(_hostPid, _workspaceName, _hostProfile);
        }

        if (_hostHwnd != IntPtr.Zero)
        {
            WindowManipulationExtensions.FocusHostWindow(_hostHwnd);
        }
        EditorTabReveal.AfterFocus(_peripheral(), _hostProfile);
    }
}
