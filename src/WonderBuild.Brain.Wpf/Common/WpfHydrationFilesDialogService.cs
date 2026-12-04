using System;
using System.Collections.Generic;
using System.Windows;
using WonderBuild.Brain.Wpf.Views;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.ViewModels;

namespace WonderBuild.Brain.Wpf.Common;

public sealed class WpfHydrationFilesDialogService : IHydrationFilesDialogService
{
    private readonly IClipboardService _clipboard;

    public WpfHydrationFilesDialogService(IClipboardService clipboard)
    {
        _clipboard = clipboard ?? throw new ArgumentNullException(nameof(clipboard));
    }

    public void ShowDialog(
        IReadOnlyList<string> files,
        string? title = null,
        string? headerTitle = null,
        string? subtitle = null,
        string? emptyMessage = null)
    {
        ArgumentNullException.ThrowIfNull(files);

        var viewModel = new HydrationFilesViewModel(
            files,
            _clipboard,
            title,
            headerTitle,
            subtitle,
            emptyMessage);

        var window = new HydrationFilesWindow(viewModel)
        {
            Owner = Application.Current?.MainWindow
        };

        window.ShowDialog();
    }
}
