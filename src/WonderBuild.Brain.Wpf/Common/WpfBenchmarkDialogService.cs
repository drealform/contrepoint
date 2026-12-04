using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using WonderBuild.Brain.Wpf.Views;
using WonderBuild.Core.Llm;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.Common.Abstractions;
using WonderBuild.Presentation.ViewModels;

namespace WonderBuild.Brain.Wpf.Common;

public sealed class WpfBenchmarkDialogService : IBenchmarkDialogService
{
    private readonly Func<ModelBenchmarkViewModel> _viewModelFactory;
    private readonly IUiDispatcher _dispatcher;

    public WpfBenchmarkDialogService(Func<ModelBenchmarkViewModel> viewModelFactory, IUiDispatcher dispatcher)
    {
        _viewModelFactory = viewModelFactory ?? throw new ArgumentNullException(nameof(viewModelFactory));
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
    }

    public void ShowDialog(string? initialProfileName = null, IReadOnlyList<ModelProviderConfig>? draftProfiles = null)
    {
        _dispatcher.Invoke(() =>
        {
            var viewModel = _viewModelFactory();
            viewModel.Initialize(initialProfileName, draftProfiles);

            var activeWindow = Application.Current?.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive)
                ?? Application.Current?.MainWindow;

            var window = new ModelBenchmarkWindow(viewModel)
            {
                Owner = activeWindow
            };
            window.ShowDialog();
        });
    }
}
