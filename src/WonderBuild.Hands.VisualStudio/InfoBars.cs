using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.Imaging;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;

namespace WonderBuild.Hands.VisualStudio;

/// <summary>
/// Messages and questions in an info bar at the top of Visual Studio's main window: the user sees them without being
/// interrupted, and a question waits for a click without blocking the editor. A new message replaces the message bar
/// shown before it; a question replaces that message bar too, but never another question: it waits until the question
/// shown is answered or closed (at connect the repository question and the harness notice can come together). A
/// message that comes while a question waits for its click shows beside it.
/// </summary>
internal sealed class InfoBars
{
    private readonly AsyncPackage _package;
    private readonly HandsLog _log;

    /// <summary>One question bar at a time: the next question waits here.</summary>
    private readonly SemaphoreSlim _questions = new(1, 1);

    /// <summary>The message bar shown (a plain message or one with an action button); used on the UI thread only.</summary>
    private Bar? _message;

    public InfoBars(AsyncPackage package, HandsLog log)
    {
        _package = package;
        _log = log;
    }

    public async Task ShowAsync(string message, bool isWarning, CancellationToken cancellationToken)
    {
        _log.Write(message);
        await ShowBarAsync(message, isWarning, Array.Empty<string>(), isQuestion: false, cancellationToken);
    }

    /// <summary>
    /// A message with one button, such as Details, that runs <paramref name="onAction"/> when clicked. Returns once the
    /// bar shows: nothing waits for the click. Not logged here (the caller logs the details the button shows).
    /// </summary>
    public async Task ShowWithActionAsync(string message, string actionLabel, Func<Task> onAction, CancellationToken cancellationToken)
    {
        var bar = await ShowBarAsync(message, isWarning: false, new[] { actionLabel }, isQuestion: false, cancellationToken);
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
        string? choice = await AskBarAsync(question, new[] { confirmLabel, declineLabel }, cancellationToken);
        return choice == confirmLabel;
    }

    /// <summary>
    /// The index of the option whose button was clicked; null when the bar was closed or cannot be shown. Cancelling
    /// <paramref name="cancellationToken"/> closes the bar and throws <see cref="OperationCanceledException"/>.
    /// </summary>
    public async Task<int?> ChooseAsync(string question, IReadOnlyList<string> options, CancellationToken cancellationToken)
    {
        _log.Write(question);
        string? choice = await AskBarAsync(question, options.ToArray(), cancellationToken);
        int index = choice == null ? -1 : options.ToList().IndexOf(choice);
        return index >= 0 ? index : null;
    }

    /// <summary>
    /// Shows a question once no other question bar is up and waits for its click: the label clicked, or null when the
    /// bar was closed or cannot be shown. Cancelled, the bar closes and <see cref="OperationCanceledException"/> is thrown.
    /// </summary>
    private async Task<string?> AskBarAsync(string question, string[] actions, CancellationToken cancellationToken)
    {
        await _questions.WaitAsync(cancellationToken);
        try
        {
            await _package.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
            var bar = await ShowBarAsync(question, isWarning: true, actions, isQuestion: true, cancellationToken);
            if (bar == null) return null;
            // Cancelled: the wait for the click ends at once (any thread), and the bar closes on the UI thread.
            using (cancellationToken.Register(() =>
            {
                // Answered or closed just now: nothing left to close.
                if (bar.Choice.TrySetCanceled()) _package.JoinableTaskFactory.RunAsync(() => CloseAsync(bar)).FileAndForget("Contrepoint/InfoBarCancelled");
            }))
            {
#pragma warning disable VSTHRD003 // Completed by the bar's own events on the UI thread; nothing here blocks that thread.
                return await bar.Choice.Task;
#pragma warning restore VSTHRD003
            }
        }
        finally
        {
            _questions.Release();
        }
    }

    private async Task CloseAsync(Bar bar)
    {
        await _package.JoinableTaskFactory.SwitchToMainThreadAsync();
        bar.Close();
    }

    /// <param name="isQuestion">
    /// A question (one at a time, see <see cref="AskBarAsync"/>) leaves an earlier question bar alone; a message replaces
    /// only the message bar shown before it.
    /// </param>
    private async Task<Bar?> ShowBarAsync(string text, bool isWarning, string[] actions, bool isQuestion, CancellationToken cancellationToken)
    {
        await _package.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
        _message?.Close();
        _message = null;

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
        if (!isQuestion) _message = bar;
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
