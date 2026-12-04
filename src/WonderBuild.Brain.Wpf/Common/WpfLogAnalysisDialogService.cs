using System;
using System.Windows;
using WonderBuild.Brain.Wpf.Views;
using WonderBuild.Core.Logging;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.Common.Abstractions;
using WonderBuild.Presentation.ViewModels;

namespace WonderBuild.Brain.Wpf.Common;

public sealed class WpfLogAnalysisDialogService : ILogAnalysisDialogService
{
    private readonly IClipboardService _clipboard;
    private readonly IUiDispatcher _dispatcher;

    public WpfLogAnalysisDialogService(IClipboardService clipboard, IUiDispatcher dispatcher)
    {
        _clipboard = clipboard ?? throw new ArgumentNullException(nameof(clipboard));
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
    }

    public void ShowDialog(LogAnalysisResult result)
    {
        ArgumentNullException.ThrowIfNull(result);

        _dispatcher.Invoke(() =>
        {
            var viewModel = new LogAnalysisViewModel(result, _clipboard);
            var window = new LogAnalysisWindow(viewModel)
            {
                Owner = Application.Current?.MainWindow
            };

            window.ShowDialog();
        });
    }
}
