using System;
using System.Windows;
using WonderBuild.Brain.Wpf.Views;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.Services;
using WonderBuild.Presentation.ViewModels.Components;

namespace WonderBuild.Brain.Wpf.Common;

/// <summary>
/// One non-modal Quick Ask window, owned by the main window: opening it again brings it to the front; closing it
/// forgets the thread (nothing of a Quick Ask is kept).
/// </summary>
public sealed class WpfQuickAskWindowService : IQuickAskWindowService
{
    private readonly IUiDispatcher _dispatcher;
    private QuickAskWindow? _window;

    public WpfQuickAskWindowService(IUiDispatcher dispatcher)
    {
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
    }

    public void Show(QuickAskViewModel quickAsk)
    {
        ArgumentNullException.ThrowIfNull(quickAsk);
        _dispatcher.Invoke(() =>
        {
            if (_window != null)
            {
                if (_window.WindowState == WindowState.Minimized) _window.WindowState = WindowState.Normal;
                _window.Activate();
                _window.FocusQuestion();
                return;
            }

            var window = new QuickAskWindow(quickAsk) { Owner = Application.Current?.MainWindow };
            window.Closed += (_, _) =>
            {
                quickAsk.Forget();
                _window = null;
            };
            _window = window;
            window.Show();
        });
    }
}
