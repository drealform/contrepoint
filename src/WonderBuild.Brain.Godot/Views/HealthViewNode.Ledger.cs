using System.Windows.Input;
using Godot;
using WonderBuild.Brain.Godot.Themes;
using WonderBuild.Presentation.ViewModels.Components;

namespace WonderBuild.Brain.Godot.Views;

/// <summary>Ledger population, sorting and input handlers.</summary>
public partial class HealthViewNode : VBoxContainer
{
    #region Ledger Population

    private void PopulateLedger(SystemHealthViewModel vm)
    {
        string mode = vm.HealthViewMode ?? ModeTasks;
        if (mode != _ledgerMode)
        {
            _ledgerMode = mode;
            _sortColumn = -1;
            _sortAscending = true;
        }

        _suppressTreeSelection = true;
        try
        {
            _tasksTree.Clear();
            var root = _tasksTree.CreateItem();

            switch (mode)
            {
                case ModeRetries:
                    ApplyLedgerColumns(RetryColumns);
                    PopulateRetries(vm, root);
                    break;
                case ModeMissing:
                    ApplyLedgerColumns(MissingFileColumns);
                    PopulateMissingFiles(vm, root);
                    break;
                case ModeLatency:
                    ApplyLedgerColumns(LatencyColumns);
                    PopulateLatencyAnomalies(vm, root);
                    break;
                default:
                    ApplyLedgerColumns(TaskColumns);
                    PopulateTasks(vm, root);
                    break;
            }
        }
        finally
        {
            _suppressTreeSelection = false;
        }
    }

    private void ApplyLedgerColumns(LedgerColumn[] columns)
    {
        _tasksTree.Columns = columns.Length;
        for (int i = 0; i < columns.Length; i++)
        {
            var column = columns[i];
            string title = i == _sortColumn ? $"{column.Title} {(_sortAscending ? "▲" : "▼")}" : column.Title;
            _tasksTree.SetColumnTitle(i, title);
            _tasksTree.SetColumnTitleAlignment(i, column.Align);
            _tasksTree.SetColumnExpand(i, column.Expand);
            _tasksTree.SetColumnCustomMinimumWidth(i, column.Width);
        }
    }

    private void PopulateTasks(SystemHealthViewModel vm, TreeItem root)
    {
        FillSorted(vm.RecentTasks, _sortedTasks, _taskComparison);
        var selected = vm.SelectedRecentTask;

        for (int i = 0; i < _sortedTasks.Count; i++)
        {
            var task = _sortedTasks[i];
            var item = CreateLedgerRow(root, i, TaskColumns);
            item.SetMetadata(0, i);
            Color statusColor = WpfColors.IsLightTheme
                ? (task.HasError ? _danger : WpfColors.AccentSuccess)
                : GodotStyleFactory.ParseHex(task.StatusColorHex);
            SetCell(item, 0, task.StartedText, _textMuted);
            SetCell(item, 1, task.Title, _textPrimary, null, task.Title);
            SetCell(item, 2, task.StatusText, statusColor, GodotFonts.MonoBold);
            item.SetCustomBgColor(2, statusColor, true);
            SetCell(item, 3, task.DurationText, WpfColors.AccentLight);
            SetCell(item, 4, task.IssueText, _danger, null, task.IssueText);

            if (ReferenceEquals(task, selected))
            {
                item.Select(0);
            }
        }
    }

    private void PopulateRetries(SystemHealthViewModel vm, TreeItem root)
    {
        FillSorted(vm.RecentRetries, _sortedRetries, _retryComparison);
        for (int i = 0; i < _sortedRetries.Count; i++)
        {
            var retry = _sortedRetries[i];
            string error = retry.ErrorMessage ?? "Unknown transport error";
            var item = CreateLedgerRow(root, i, RetryColumns);
            SetCell(item, 0, retry.TimestampText, _textPrimary);
            SetCell(item, 1, retry.PhaseName, WpfColors.AccentWarning, GodotFonts.MonoBold);
            SetCell(item, 2, retry.ProfileName, WpfColors.AccentLight);
            SetCell(item, 3, retry.ModelName, WpfColors.PlanAccent);
            SetCell(item, 4, retry.AttemptDisplay, WpfColors.AccentWarning);
            SetCell(item, 5, error, _danger, null, error);
        }
    }

    private void PopulateMissingFiles(SystemHealthViewModel vm, TreeItem root)
    {
        FillSorted(vm.RecentMissingFiles, _sortedMissingFiles, _missingFileComparison);
        for (int i = 0; i < _sortedMissingFiles.Count; i++)
        {
            var missing = _sortedMissingFiles[i];
            var item = CreateLedgerRow(root, i, MissingFileColumns);
            SetCell(item, 0, missing.TimestampText, _textPrimary);
            SetCell(item, 1, missing.StatusText, _textPrimary);
            SetCell(item, 2, missing.FilePath, WpfColors.AccentLight, GodotFonts.MonoBold, missing.FilePath);
            SetCell(item, 3, missing.WorkspacePath ?? string.Empty, _textPrimary, null, missing.WorkspacePath);
        }
    }

    private void PopulateLatencyAnomalies(SystemHealthViewModel vm, TreeItem root)
    {
        FillSorted(vm.LatencyAnomalies, _sortedAnomalies, _anomalyComparison);
        for (int i = 0; i < _sortedAnomalies.Count; i++)
        {
            var anomaly = _sortedAnomalies[i];
            var item = CreateLedgerRow(root, i, LatencyColumns);
            SetCell(item, 0, $"{anomaly.Timestamp:HH:mm:ss}", _textPrimary);
            SetCell(item, 1, anomaly.PhaseName, WpfColors.AccentWarning);
            SetCell(item, 2, anomaly.Model, WpfColors.PlanAccent);
            SetCell(item, 3, $"{anomaly.DurationMs:N0} ms", WpfColors.AccentWarning);
            SetCell(item, 4, anomaly.LatencyStatusText, anomaly.LatencyBadgeColorHex, GodotFonts.MonoBold, anomaly.LatencyThresholdDetail);
        }
    }

    private TreeItem CreateLedgerRow(TreeItem root, int rowIndex, LedgerColumn[] columns)
    {
        var item = _tasksTree.CreateItem(root);
        bool isAlternate = (rowIndex & 1) == 1;
        for (int c = 0; c < columns.Length; c++)
        {
            item.SetTextAlignment(c, columns[c].Align);
            if (isAlternate)
            {
                item.SetCustomBgColor(c, _altRowOverlay);
            }
        }
        return item;
    }

    private static void SetCell(TreeItem item, int column, string text, string colorHex, Font? font = null, string? tooltip = null) =>
        SetCell(item, column, text, GodotStyleFactory.ParseHex(colorHex), font, tooltip);

    private static void SetCell(TreeItem item, int column, string text, Color color, Font? font = null, string? tooltip = null)
    {
        item.SetText(column, text);
        item.SetCustomColor(column, color);
        if (font != null)
        {
            item.SetCustomFont(column, font);
        }
        if (!string.IsNullOrEmpty(tooltip))
        {
            item.SetTooltipText(column, tooltip);
        }
    }

    private void FillSorted<T>(IList<T> source, List<T> target, Comparison<T> comparison)
    {
        target.Clear();
        for (int i = 0; i < source.Count; i++)
        {
            target.Add(source[i]);
        }

        if (_sortColumn >= 0)
        {
            target.Sort(comparison);
        }
    }

    private int ApplySortDirection(int result) => _sortAscending ? result : -result;

    private int CompareTasks(HealthTaskItemViewModel a, HealthTaskItemViewModel b) => ApplySortDirection(_sortColumn switch
    {
        0 => a.StartedAt.CompareTo(b.StartedAt),
        1 => string.Compare(a.Title, b.Title, StringComparison.OrdinalIgnoreCase),
        2 => a.Status.CompareTo(b.Status),
        3 => a.DurationMs.CompareTo(b.DurationMs),
        4 => string.Compare(a.IssueText, b.IssueText, StringComparison.OrdinalIgnoreCase),
        _ => 0
    });

    private int CompareRetries(PromptRetryItemViewModel a, PromptRetryItemViewModel b) => ApplySortDirection(_sortColumn switch
    {
        0 => a.Timestamp.CompareTo(b.Timestamp),
        1 => string.Compare(a.PhaseName, b.PhaseName, StringComparison.OrdinalIgnoreCase),
        2 => string.Compare(a.ProfileName, b.ProfileName, StringComparison.OrdinalIgnoreCase),
        3 => string.Compare(a.ModelName, b.ModelName, StringComparison.OrdinalIgnoreCase),
        4 => string.Compare(a.AttemptDisplay, b.AttemptDisplay, StringComparison.OrdinalIgnoreCase),
        5 => string.Compare(a.ErrorMessage, b.ErrorMessage, StringComparison.OrdinalIgnoreCase),
        _ => 0
    });

    private int CompareMissingFiles(Phase1MissingFileItemViewModel a, Phase1MissingFileItemViewModel b) => ApplySortDirection(_sortColumn switch
    {
        0 => a.Timestamp.CompareTo(b.Timestamp),
        1 => a.Status.CompareTo(b.Status),
        2 => string.Compare(a.FilePath, b.FilePath, StringComparison.OrdinalIgnoreCase),
        3 => string.Compare(a.WorkspacePath, b.WorkspacePath, StringComparison.OrdinalIgnoreCase),
        _ => 0
    });

    private int CompareAnomalies(LlmDispatchTelemetryViewModel a, LlmDispatchTelemetryViewModel b) => ApplySortDirection(_sortColumn switch
    {
        0 => a.Timestamp.CompareTo(b.Timestamp),
        1 => string.Compare(a.PhaseName, b.PhaseName, StringComparison.OrdinalIgnoreCase),
        2 => string.Compare(a.Model, b.Model, StringComparison.OrdinalIgnoreCase),
        3 => a.DurationMs.CompareTo(b.DurationMs),
        4 => string.Compare(a.LatencySeverity, b.LatencySeverity, StringComparison.OrdinalIgnoreCase),
        _ => 0
    });

    #endregion

    #region Input Handlers

    private void ExecuteCommand(Func<SystemHealthViewModel, ICommand> commandSelector, object? parameter)
    {
        if (_viewModel == null) return;

        ICommand command = commandSelector(_viewModel) ?? throw new InvalidOperationException("Health command is not available on the bound view model.");
        if (command.CanExecute(parameter))
        {
            command.Execute(parameter);
        }
        QueueRefresh();
    }

    private void OnLedgerColumnTitleClicked(long column, long mouseButtonIndex)
    {
        if (_viewModel == null || mouseButtonIndex != (long)MouseButton.Left) return;

        int clicked = (int)column;
        if (clicked == _sortColumn)
        {
            _sortAscending = !_sortAscending;
        }
        else
        {
            _sortColumn = clicked;
            _sortAscending = true;
        }

        PopulateLedger(_viewModel);
    }

    private void OnTaskTreeItemSelected()
    {
        if (_suppressTreeSelection || _viewModel == null || _ledgerMode is ModeRetries or ModeMissing or ModeLatency) return;

        var item = _tasksTree.GetSelected();
        if (item == null) return;

        int index = item.GetMetadata(0).AsInt32();
        if (index < 0 || index >= _sortedTasks.Count) return;

        _viewModel.SelectedRecentTask = _sortedTasks[index];
    }

    private void OnTaskTreeItemMouseSelected(Vector2 mousePosition, long mouseButtonIndex)
    {
        if (_viewModel == null || mouseButtonIndex != (long)MouseButton.Right) return;
        if (_ledgerMode is ModeRetries or ModeMissing or ModeLatency) return;

        OnTaskTreeItemSelected();
        var task = _viewModel.SelectedRecentTask;
        _taskContextMenu.SetItemDisabled(_taskContextMenu.GetItemIndex(MenuCopyTitleId), task == null);
        _taskContextMenu.SetItemDisabled(_taskContextMenu.GetItemIndex(MenuCopyErrorId), task?.HasError != true);
        _taskContextMenu.Position = (Vector2I)GetViewport().GetMousePosition();
        _taskContextMenu.Popup();
    }

    private void OnTaskContextMenuIdPressed(long id)
    {
        switch (id)
        {
            case MenuCopyTitleId:
                ExecuteCommand(vm => vm.CopySelectedTaskTitleCommand, null);
                break;
            case MenuCopyErrorId:
                ExecuteCommand(vm => vm.CopySelectedTaskErrorCommand, null);
                break;
        }
    }

    private void OnTaskSearchTextChanged(string newText)
    {
        if (_viewModel == null) return;
        _viewModel.TaskSearchQuery = newText;
    }

    private void OnDispatchSelected(long index)
    {
        if (_viewModel == null || index < 0 || index >= _viewModel.RecentDispatches.Count) return;
        _viewModel.SelectedDispatch = _viewModel.RecentDispatches[(int)index];
    }

    #endregion

    private readonly record struct LedgerColumn(string Title, int Width, bool Expand, HorizontalAlignment Align);

    private readonly record struct CommandButtonSpec(Button Button, Func<SystemHealthViewModel, ICommand> Selector, object? Parameter);
}
