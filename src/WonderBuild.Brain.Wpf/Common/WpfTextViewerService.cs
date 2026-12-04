using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.Common.Abstractions;

namespace WonderBuild.Brain.Wpf.Common;

/// <summary>Shows read-only text in a plain, non-modal window (selectable and copyable, nothing else).</summary>
public sealed class WpfTextViewerService : ITextViewerService
{
    private readonly IUiDispatcher _dispatcher;

    public WpfTextViewerService(IUiDispatcher dispatcher)
    {
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
    }

    public void Show(string title, string text)
    {
        _dispatcher.Invoke(() =>
        {
            var box = new TextBox
            {
                Text = text ?? string.Empty,
                IsReadOnly = true,
                FontFamily = new FontFamily("Consolas"),
                TextWrapping = TextWrapping.Wrap,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                BorderThickness = new Thickness(0),
                Padding = new Thickness(8)
            };
            AppFontSizes.Set(box, 12);
            box.SetResourceReference(Control.BackgroundProperty, "SurfaceBackgroundBrush");
            box.SetResourceReference(Control.ForegroundProperty, "TextPrimaryBrush");

            var window = new Window
            {
                Title = title,
                Content = box,
                Width = 900,
                Height = 700,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Owner = Application.Current?.MainWindow,
                ShowInTaskbar = false
            };
            window.Show();
        });
    }
}
