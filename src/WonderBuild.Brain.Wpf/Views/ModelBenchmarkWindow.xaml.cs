using System;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using WonderBuild.Presentation.ViewModels;

namespace WonderBuild.Brain.Wpf.Views;

/// <summary>
/// The benchmark window. The cases table, stat tiles and scores-by-group table are rebuilt from the view model
/// (<see cref="BenchmarkTables"/>) whenever the run moves, the same way the Godot shell syncs its trees.
/// </summary>
public partial class ModelBenchmarkWindow : Window
{
    private readonly ModelBenchmarkViewModel _viewModel;
    private bool _syncingCases;

    public ModelBenchmarkWindow(ModelBenchmarkViewModel viewModel)
    {
        _viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        InitializeComponent();
        DataContext = _viewModel;

        _viewModel.RequestClose += OnRequestClose;
        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        _viewModel.CaseResults.CollectionChanged += OnCaseResultsChanged;
        Closed += OnWindowClosed;

        SyncCases();
        SyncSummary();
        SyncProgressCount();
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(() => OnViewModelPropertyChanged(sender, e));
            return;
        }

        switch (e.PropertyName)
        {
            case nameof(ModelBenchmarkViewModel.IsRunning):
                SyncCases();
                SyncProgressCount();
                break;
            case nameof(ModelBenchmarkViewModel.CurrentCaseTitle):
            case nameof(ModelBenchmarkViewModel.CurrentCaseGroup):
            case nameof(ModelBenchmarkViewModel.CurrentCaseStage):
                SyncCases();
                break;
            case nameof(ModelBenchmarkViewModel.SelectedCase):
                SyncCaseSelection();
                break;
            case nameof(ModelBenchmarkViewModel.CurrentRun):
            case nameof(ModelBenchmarkViewModel.HasResult):
                SyncSummary();
                break;
            case nameof(ModelBenchmarkViewModel.ProgressCompleted):
            case nameof(ModelBenchmarkViewModel.ProgressTotal):
                SyncProgressCount();
                break;
        }
    }

    private void OnCaseResultsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(SyncCases);
            return;
        }
        SyncCases();
    }

    private void SyncCases()
    {
        _syncingCases = true;
        try
        {
            CasesGrid.ItemsSource = BenchmarkTables.CaseRows(
                _viewModel.CaseResults,
                _viewModel.IsRunning,
                _viewModel.CurrentCaseTitle,
                _viewModel.CurrentCaseGroup,
                _viewModel.CurrentCaseStage);
        }
        finally
        {
            _syncingCases = false;
        }
        SyncCaseSelection();
    }

    private void SyncCaseSelection()
    {
        if (CasesGrid.ItemsSource is not System.Collections.Generic.IReadOnlyList<BenchmarkCaseTableRow> rows) return;
        var selected = _viewModel.SelectedCase;
        var row = selected == null ? null : rows.FirstOrDefault(r => ReferenceEquals(r.Case, selected));
        if (ReferenceEquals(CasesGrid.SelectedItem, row)) return;
        _syncingCases = true;
        try
        {
            CasesGrid.SelectedItem = row;
            if (row != null) CasesGrid.ScrollIntoView(row);
        }
        finally
        {
            _syncingCases = false;
        }
    }

    private void OnCaseRowSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingCases) return;
        if (CasesGrid.SelectedItem is BenchmarkCaseTableRow { Case: { } picked })
        {
            if (!ReferenceEquals(_viewModel.SelectedCase, picked)) _viewModel.SelectedCase = picked;
            return;
        }
        // The pending row (the case in progress) has no answer to inspect: keep the previous selection.
        SyncCaseSelection();
    }

    private void SyncSummary()
    {
        StatTilesList.ItemsSource = BenchmarkTables.StatTiles(_viewModel.CurrentRun);
        CategoryGrid.ItemsSource = BenchmarkTables.CategoryRows(_viewModel.CurrentRun);
    }

    private void SyncProgressCount()
    {
        int total = _viewModel.ProgressTotal;
        ProgressCountText.Text = _viewModel.IsRunning && total > 0
            ? $"{Math.Min(_viewModel.ProgressCompleted + 1, total)} / {total}"
            : string.Empty;
    }

    private void OnRequestClose()
    {
        Close();
    }

    private void OnWindowClosed(object? sender, EventArgs e)
    {
        _viewModel.RequestClose -= OnRequestClose;
        _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        _viewModel.CaseResults.CollectionChanged -= OnCaseResultsChanged;
        Closed -= OnWindowClosed;
        _viewModel.Dispose();
    }
}
