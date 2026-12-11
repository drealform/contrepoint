using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using WonderBuild.Brain.Wpf.Views;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.ViewModels.Settings;

namespace WonderBuild.Brain.Wpf.Common;

/// <summary>Shows Quick add as a modal window over the active window (Settings, or the main window at first start).</summary>
public sealed class WpfQuickAddModelDialogService : IQuickAddModelDialogService
{
    private readonly IUiDispatcher _dispatcher;

    public WpfQuickAddModelDialogService(IUiDispatcher dispatcher)
    {
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
    }

    public Task<QuickAddChoice?> ShowAsync(bool isFirstStart) => _dispatcher.InvokeAsync(() =>
    {
        var viewModel = new QuickAddModelViewModel(isFirstStart);
        var app = Application.Current;
        var owner = app?.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive && w.IsVisible)
            ?? (app?.MainWindow is { IsVisible: true } main ? main : null);

        var window = new QuickAddModelWindow(viewModel);
        if (owner != null) window.Owner = owner;
        else window.WindowStartupLocation = WindowStartupLocation.CenterScreen;

        window.ShowDialog();
        return viewModel.Choice;
    });
}
