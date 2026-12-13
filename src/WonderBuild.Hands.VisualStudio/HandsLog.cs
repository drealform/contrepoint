using System;
using System.Threading;
using Microsoft.VisualStudio;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using Task = System.Threading.Tasks.Task;

namespace WonderBuild.Hands.VisualStudio;

/// <summary>The "WonderBuild for Visual Studio" pane of the Output window; writes from any thread.</summary>
internal sealed class HandsLog
{
    private static readonly Guid PaneGuid = new("6b0f5b1e-4f0c-4a8e-9a43-9d3c1f6a0b52");

    private readonly AsyncPackage _package;
    private readonly IVsOutputWindowPane? _pane;

    private HandsLog(AsyncPackage package, IVsOutputWindowPane? pane)
    {
        _package = package;
        _pane = pane;
    }

    public static async System.Threading.Tasks.Task<HandsLog> CreateAsync(AsyncPackage package, CancellationToken cancellationToken)
    {
        await package.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
        if (await package.GetServiceAsync(typeof(SVsOutputWindow)) is not IVsOutputWindow output) return new HandsLog(package, null);

        Guid paneGuid = PaneGuid;
        output.CreatePane(ref paneGuid, "Contrepoint for Visual Studio", fInitVisible: 1, fClearWithSolution: 0);
        return new HandsLog(package, ErrorHandler.Succeeded(output.GetPane(ref paneGuid, out var pane)) ? pane : null);
    }

    /// <summary>Opens the Output window on this pane, for a Details button.</summary>
    public async Task ShowAsync(CancellationToken cancellationToken)
    {
        await _package.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
        if (await _package.GetServiceAsync(typeof(SVsUIShell)) is IVsUIShell shell)
        {
            Guid outputWindow = VSConstants.StandardToolWindows.Output;
            if (ErrorHandler.Succeeded(shell.FindToolWindow((uint)__VSFINDTOOLWIN.FTW_fForceCreate, ref outputWindow, out var frame)) && frame != null) frame.Show();
        }
        _pane?.Activate();
    }

    public void Write(string message)
    {
        string line = $"[{DateTime.Now:HH:mm:ss.fff}] {message}{Environment.NewLine}";
#pragma warning disable VSTHRD010 // OutputStringThreadSafe is the pane's call for any thread.
        _pane?.OutputStringThreadSafe(line);
#pragma warning restore VSTHRD010
    }
}
