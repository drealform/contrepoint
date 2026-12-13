using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.Imaging;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;

namespace WonderBuild.Hands.VisualStudio;

/// <summary>
/// Messages and questions in an info bar at the top of Visual Studio's main window: the user sees them without being
/// interrupted, and a question waits for a click without blocking the editor. One Hands bar at a time; a new one
/// replaces the old (an unanswered question then counts as declined).
/// </summary>
internal sealed class InfoBars
{
    private readonly AsyncPackage _package;
    private readonly HandsLog _log;
    private Bar? _current;

    public InfoBars(AsyncPackage package, HandsLog log)
    {
        _package = package;
        _log = log;
    }

    public async Task ShowAsync(string message, bool isWarning, CancellationToken cancellationToken)
    {
        _log.Write(message);
        await ShowBarAsync(message, isWarning, Array.Empty<string>(), cancellationToken);
    }

    /// <summary>
    /// A message with one button, such as Details, that runs <paramref name="onAction"/> when clicked. Returns once the
    /// bar shows: nothing waits for the click. Not logged here (the caller logs the details the button shows).
    /// </summary>
    public async Task ShowWithActionAsync(string message, string actionLabel, Func<Task> onAction, CancellationToken cancellationToken)
    {
        var bar = await ShowBarAsync(message, isWarning: false, new[] { actionLabel }, cancellationToken);
        if (bar == null) return;
        _package.JoinableTaskFactory.RunAsync(async () =>
        {
#pragma warning disable VSTHRD003 // Completed by the bar's own events on the UI thread; nothing here blocks that thread.
            string? choice = await bar.Choice.Task;
#pragma warning restore VSTHRD003
            if (choice == actionLabel) await onAction();
        }).FileAndForget("Contrepoint/InfoBarAction");
    }

    /// <summary>True when the user clicked <paramref name="confirmLabel"/>; false for the other button or closing the bar.</summary>
    public async Task<bool> AskAsync(string question, string confirmLabel, string declineLabel, CancellationToken cancellationToken)
    {
        _log.Write(question);
        var bar = await ShowBarAsync(question, isWarning: true, new[] { confirmLabel, declineLabel }, cancellationToken);
        if (bar == null) return false;
#pragma warning disable VSTHRD003 // Completed by the bar's own events on the UI thread; nothing here blocks that thread.
        string? choice = await bar.Choice.Task;
#pragma warning restore VSTHRD003
        return choice == confirmLabel;
    }

    private async Task<Bar?> ShowBarAsync(string text, bool isWarning, string[] actions, CancellationToken cancellationToken)
    {
        await _package.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
        _current?.Close();
        _current = null;

        if (await _package.GetServiceAsync(typeof(SVsInfoBarUIFactory)) is not IVsInfoBarUIFactory factory) return null;
        if (await _package.GetServiceAsync(typeof(SVsShell)) is not IVsShell shell) return null;
        if (shell.GetProperty((int)__VSSPROPID7.VSSPROPID_MainWindowInfoBarHost, out object hostObject) != 0 || hostObject is not IVsInfoBarHost host) return null;

        var buttons = new IVsInfoBarActionItem[actions.Length];
        for (int i = 0; i < actions.Length; i++) buttons[i] = new InfoBarButton(actions[i]);
        var model = new InfoBarModel(new[] { new InfoBarTextSpan(text) }, buttons,
            isWarning ? KnownMonikers.StatusWarning : KnownMonikers.StatusInformation, isCloseButtonVisible: true);
        var element = factory.CreateInfoBar(model);
        var bar = new Bar(element);
        element.Advise(bar, out bar.Cookie);
        host.AddInfoBar(element);
        _current = bar;
        return bar;
    }

    private sealed class Bar : IVsInfoBarUIEvents
    {
        private readonly IVsInfoBarUIElement _element;
        public uint Cookie;

        public Bar(IVsInfoBarUIElement element)
        {
            _element = element;
        }

        public TaskCompletionSource<string?> Choice { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Close()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            Choice.TrySetResult(null);
            _element.Close();
        }

        public void OnClosed(IVsInfoBarUIElement infoBarUIElement)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            Choice.TrySetResult(null);
            _element.Unadvise(Cookie);
        }

        public void OnActionItemClicked(IVsInfoBarUIElement infoBarUIElement, IVsInfoBarActionItem actionItem)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            Choice.TrySetResult(actionItem.Text);
            _element.Close();
        }
    }
}
