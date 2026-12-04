using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using WonderBuild.Core.Attributes;
using WonderBuild.Core.History;
using WonderBuild.Presentation.Common;

namespace WonderBuild.Presentation.ViewModels.Components;

/// <summary>What a batch delete did: the sessions it deleted, and why the others were not (null when all were).</summary>
public sealed record SessionBatchDeleteResult(IReadOnlyList<Guid> Deleted, string? Problem);

/// <summary>
/// The session manager: every stored session with its workspace, last activity, task count and first tasks; filter by
/// workspace, rename sessions, check them (one by one, all shown, or the oldest N) and delete them in one go. The
/// current session is listed and can be renamed, but cannot be checked (the session menu deletes it).
/// INVARIANT: only shown rows are checked; a filter change unchecks the rows it hides, so Delete never removes a
/// session the user cannot see. The host shows the dialog and awaits <see cref="Closed"/>.
/// </summary>
[GenViewModel]
public sealed partial class SessionManagerViewModel : ViewModelBase
{
    public static readonly IReadOnlyList<string> SortOptionLabels =
    [
        "Last active (newest first)",
        "Last active (oldest first)",
        "Title",
        "Workspace",
        "Most tasks"
    ];

    public const string AllWorkspacesLabel = "All workspaces";

    private readonly Func<string, string, Task<bool>> _confirm;
    private readonly Func<IReadOnlyList<Guid>, Task<SessionBatchDeleteResult>> _delete;
    private readonly Func<Guid, string, Task<SessionRecord>> _rename;
    private readonly TaskCompletionSource _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly List<SessionManagerItemViewModel> _all = new();

    // Workspace filter options after "All workspaces": the workspace path each one shows (empty: no workspace).
    private readonly List<string> _workspaceKeys = new();

    /// <param name="taskPreviews">Each session's first tasks, for the row tooltip; a session missing from it shows none.</param>
    public SessionManagerViewModel(
        IReadOnlyList<SessionRecord> sessions,
        Guid? currentSessionId,
        Func<string, string, Task<bool>> confirm,
        Func<IReadOnlyList<Guid>, Task<SessionBatchDeleteResult>> delete,
        Func<Guid, string, Task<SessionRecord>> rename,
        IReadOnlyDictionary<Guid, IReadOnlyList<TaskHeaderRecord>>? taskPreviews = null)
    {
        ArgumentNullException.ThrowIfNull(sessions);
        _confirm = confirm ?? throw new ArgumentNullException(nameof(confirm));
        _delete = delete ?? throw new ArgumentNullException(nameof(delete));
        _rename = rename ?? throw new ArgumentNullException(nameof(rename));

        foreach (var session in sessions)
        {
            var preview = taskPreviews != null && taskPreviews.TryGetValue(session.Id, out var tasks) ? tasks : null;
            _all.Add(new SessionManagerItemViewModel(session, session.Id == currentSessionId, OnItemSelectionChanged, preview));
        }

        WorkspaceOptions = BuildWorkspaceOptions();
        ApplyView();
    }

    /// <summary>Raised when the dialog should close.</summary>
    public event Action? RequestClose;

    /// <summary>The rows shown: the workspace filter applied, in the chosen sort order.</summary>
    public ObservableCollection<SessionManagerItemViewModel> Items { get; } = new();

    /// <summary>"All workspaces", then each workspace's folder name (or full path when two share a name).</summary>
    public IReadOnlyList<string> WorkspaceOptions { get; }

    public Task Closed => _closed.Task;

    public string HeaderText => Items.Count == _all.Count
        ? Plural(_all.Count, "session")
        : $"{Items.Count} of {Plural(_all.Count, "session")}";

    public int SelectedCount => Items.Count(i => i.IsSelected);

    public string SelectionSummary
    {
        get
        {
            int count = 0, tasks = 0;
            foreach (var item in Items)
            {
                if (!item.IsSelected) continue;
                count++;
                tasks += item.TaskCount;
            }

            return count == 0 ? "None selected" : $"{count} selected · {Plural(tasks, "task")}";
        }
    }

    [GenProp]
    private int _selectedSortIndex;

    partial void OnSelectedSortIndexChanged(int value) => ApplyView();

    /// <summary>Index into <see cref="WorkspaceOptions"/>; 0 shows every workspace.</summary>
    [GenProp]
    private int _selectedWorkspaceIndex;

    partial void OnSelectedWorkspaceIndexChanged(int value) => ApplyView();

    [GenProp]
    [AlsoNotify(nameof(CanDeleteSelected))]
    private bool _isDeleting;

    partial void OnIsDeletingChanged(bool value) => RaiseCommandStates();

    [GenProp]
    private string _statusText = string.Empty;

    public bool CanDeleteSelected => !IsDeleting && Items.Any(i => i.IsSelected);

    public bool CanSelectAll => !IsDeleting && Items.Any(i => i.CanSelect && !i.IsSelected);

    public bool CanSelectNone => !IsDeleting && Items.Any(i => i.IsSelected);

    /// <summary>How many sessions <see cref="SelectOldestCommand"/> checks; at least 1.</summary>
    [GenProp]
    private int _selectOldestCount = 5;

    partial void OnSelectOldestCountChanged(int value)
    {
        if (value < 1) SelectOldestCount = 1;
    }

    public bool CanSelectOldest => !IsDeleting && Items.Any(i => i.CanSelect);

    [GenCommand(nameof(CanSelectAll), Name = "SelectAllCommand")]
    private void SelectAll() => SetAllSelected(true);

    [GenCommand(nameof(CanSelectNone), Name = "SelectNoneCommand")]
    private void SelectNone() => SetAllSelected(false);

    /// <summary>
    /// Checks the <see cref="SelectOldestCount"/> least recently active shown sessions and unchecks the others,
    /// whatever the sort order. The current session is never one of them.
    /// </summary>
    [GenCommand(nameof(CanSelectOldest), Name = "SelectOldestCommand")]
    private void SelectOldest()
    {
        var oldest = Items.Where(i => i.CanSelect)
            .OrderBy(i => i.LastActiveUtc)
            .Take(Math.Max(1, SelectOldestCount))
            .ToHashSet();
        foreach (var item in Items)
        {
            item.SetSelectedSilently(oldest.Contains(item));
        }

        OnSelectionChanged();
    }

    [GenCommand(nameof(CanDeleteSelected), Name = "DeleteSelectedCommand")]
    private async Task DeleteSelectedAsync()
    {
        var selected = Items.Where(i => i.IsSelected).ToList();
        if (selected.Count == 0) return;

        int tasks = selected.Sum(i => i.TaskCount);
        string message = selected.Count == 1
            ? $"Delete session \"{selected[0].Title}\" and its {Plural(tasks, "task")}?\nThis action cannot be undone."
            : $"Delete {selected.Count} sessions and their {Plural(tasks, "task")}?\nThis action cannot be undone.";
        if (!await _confirm("Confirm Delete Sessions", message)) return;

        IsDeleting = true;
        StatusText = "Deleting...";
        try
        {
            var result = await _delete(selected.Select(i => i.Id).ToList());
            var deleted = result.Deleted.ToHashSet();
            foreach (var item in selected.Where(i => deleted.Contains(i.Id)))
            {
                _all.Remove(item);
                Items.Remove(item);
            }

            string done = $"Deleted {Plural(deleted.Count, "session")}.";
            StatusText = result.Problem == null ? done : $"{done} {result.Problem}";
        }
        finally
        {
            IsDeleting = false;
            OnSelectionChanged();
        }
    }

    [GenCommand(Name = "StartRenameCommand")]
    private void StartRename(SessionManagerItemViewModel? item)
    {
        if (item == null || IsDeleting) return;
        foreach (var other in _all)
        {
            if (other != item) other.IsRenaming = false;
        }

        item.EditingTitle = item.Title;
        item.IsRenaming = true;
    }

    [GenCommand(Name = "CancelRenameCommand")]
    private void CancelRename(SessionManagerItemViewModel? item)
    {
        if (item != null) item.IsRenaming = false;
    }

    /// <summary>Saves the edited title; an empty or unchanged title just ends the edit. The row keeps its place.</summary>
    [GenCommand(Name = "CommitRenameCommand")]
    private async Task CommitRenameAsync(SessionManagerItemViewModel? item)
    {
        if (item is not { IsRenaming: true }) return;

        string title = item.EditingTitle.Trim();
        item.IsRenaming = false;
        if (title.Length == 0 || string.Equals(title, item.Title, StringComparison.Ordinal)) return;

        try
        {
            item.Apply(await _rename(item.Id, title));
            StatusText = $"Renamed to \"{item.Title}\".";
        }
        catch (Exception ex)
        {
            StatusText = $"Rename failed: {ex.Message}";
        }
    }

    [GenCommand(Name = "CloseCommand")]
    private void Close() => NotifyClosed();

    /// <summary>The host calls this when the dialog is closed without the Close button.</summary>
    public void NotifyClosed()
    {
        if (_closed.TrySetResult()) RequestClose?.Invoke();
    }

    private void SetAllSelected(bool selected)
    {
        foreach (var item in Items)
        {
            if (item.CanSelect) item.SetSelectedSilently(selected);
        }

        OnSelectionChanged();
    }

    private void OnItemSelectionChanged() => OnSelectionChanged();

    private void OnSelectionChanged()
    {
        OnPropertyChanged(nameof(HeaderText));
        OnPropertyChanged(nameof(SelectedCount));
        OnPropertyChanged(nameof(SelectionSummary));
        OnPropertyChanged(nameof(CanDeleteSelected));
        RaiseCommandStates();
    }

    private List<string> BuildWorkspaceOptions()
    {
        var paths = _all.Select(i => i.WorkspacePath)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(p => p.Length == 0)
            .ThenBy(p => SessionManagerItemViewModel.WorkspaceLabelOf(p), StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        var labels = paths.Select(SessionManagerItemViewModel.WorkspaceLabelOf).ToList();

        var options = new List<string> { AllWorkspacesLabel };
        for (int i = 0; i < paths.Count; i++)
        {
            bool shared = labels.Count(l => string.Equals(l, labels[i], StringComparison.CurrentCultureIgnoreCase)) > 1;
            options.Add(shared ? paths[i] : labels[i]);
            _workspaceKeys.Add(paths[i]);
        }

        return options;
    }

    private bool IsShown(SessionManagerItemViewModel item)
    {
        int index = SelectedWorkspaceIndex - 1;
        return index < 0 || index >= _workspaceKeys.Count
            || string.Equals(item.WorkspacePath, _workspaceKeys[index], StringComparison.OrdinalIgnoreCase);
    }

    private void ApplyView()
    {
        var shown = _all.Where(IsShown);
        IEnumerable<SessionManagerItemViewModel> sorted = SelectedSortIndex switch
        {
            1 => shown.OrderBy(i => i.LastActiveUtc),
            2 => shown.OrderBy(i => i.Title, StringComparer.CurrentCultureIgnoreCase),
            3 => shown.OrderBy(i => i.WorkspaceLabel, StringComparer.CurrentCultureIgnoreCase).ThenByDescending(i => i.LastActiveUtc),
            4 => shown.OrderByDescending(i => i.TaskCount).ThenByDescending(i => i.LastActiveUtc),
            _ => shown.OrderByDescending(i => i.LastActiveUtc)
        };

        var order = sorted.ToList();
        foreach (var hidden in _all.Except(order))
        {
            hidden.SetSelectedSilently(false);
            hidden.IsRenaming = false;
        }

        Items.Clear();
        foreach (var item in order) Items.Add(item);
        OnSelectionChanged();
    }

    private static string Plural(int count, string noun) => count == 1 ? $"1 {noun}" : $"{count} {noun}s";
}

/// <summary>One session in the session manager.</summary>
[GenViewModel]
public sealed partial class SessionManagerItemViewModel : ViewModelBase
{
    public const int PreviewTaskCount = 5;
    private const int PreviewTitleLength = 70;

    private readonly Action _selectionChanged;
    private readonly string _taskPreview;

    public SessionManagerItemViewModel(SessionRecord session, bool isCurrent, Action selectionChanged, IReadOnlyList<TaskHeaderRecord>? tasks = null)
    {
        ArgumentNullException.ThrowIfNull(session);
        _selectionChanged = selectionChanged ?? throw new ArgumentNullException(nameof(selectionChanged));

        Id = session.Id;
        IsCurrent = isCurrent;
        TaskCount = session.TaskCount;
        WorkspacePath = session.WorkspaceRootPath ?? string.Empty;
        WorkspaceLabel = WorkspaceLabelOf(session.WorkspaceRootPath);
        _taskPreview = BuildTaskPreview(tasks, session.TaskCount);
        _title = string.Empty;
        _lastActiveText = string.Empty;
        Apply(session);
    }

    public Guid Id { get; }

    [GenProp(isPrivateSet: true)]
    [AlsoNotify(nameof(ToolTip))]
    private string _title;

    public bool IsCurrent { get; }

    /// <summary>The current session cannot be checked: the session menu's Delete session removes it.</summary>
    public bool CanSelect => !IsCurrent;

    public int TaskCount { get; }

    public string TaskCountText => TaskCount == 1 ? "1 task" : $"{TaskCount} tasks";

    public DateTime LastActiveUtc { get; private set; }

    [GenProp(isPrivateSet: true)]
    private string _lastActiveText;

    /// <summary>The workspace folder name; the full path is <see cref="WorkspacePath"/>.</summary>
    public string WorkspaceLabel { get; }

    public string WorkspacePath { get; }

    /// <summary>The title, the workspace path, the first tasks and, for the current session, why it cannot be checked.</summary>
    public string ToolTip
    {
        get
        {
            var text = new StringBuilder(Title);
            if (WorkspacePath.Length > 0) text.Append('\n').Append(WorkspacePath);
            text.Append("\n\n").Append(_taskPreview);
            if (IsCurrent) text.Append("\n\nThe current session: delete it from the session menu.");
            return text.ToString();
        }
    }

    /// <summary>The row is being renamed: the view shows an editor bound to <see cref="EditingTitle"/>.</summary>
    [GenProp]
    private bool _isRenaming;

    [GenProp]
    private string _editingTitle = string.Empty;

    [GenProp]
    private bool _isSelected;

    partial void OnIsSelectedChanged(bool value)
    {
        if (value && IsCurrent)
        {
            IsSelected = false;
            return;
        }

        _selectionChanged();
    }

    /// <summary>Sets the check without the per-item callback; the caller raises one change for the whole batch.</summary>
    internal void SetSelectedSilently(bool selected)
    {
        if (_isSelected == selected) return;
        _isSelected = selected;
        OnPropertyChanged(nameof(IsSelected));
    }

    /// <summary>Takes the title and last activity from the stored session (after a rename).</summary>
    internal void Apply(SessionRecord session)
    {
        ArgumentNullException.ThrowIfNull(session);
        Title = string.IsNullOrWhiteSpace(session.Title) ? "(untitled)" : session.Title;
        LastActiveUtc = session.UpdatedAtUtc;
        LastActiveText = session.UpdatedAtUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
    }

    internal static string WorkspaceLabelOf(string? rootPath)
    {
        if (string.IsNullOrWhiteSpace(rootPath)) return "No workspace";
        string name = Path.GetFileName(rootPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        return string.IsNullOrEmpty(name) ? rootPath : name;
    }

    // One line per task: "#3 Title · Completed · 2026-11-03", then "+N more" past the first five.
    private static string BuildTaskPreview(IReadOnlyList<TaskHeaderRecord>? tasks, int taskCount)
    {
        if (taskCount == 0) return "No tasks";
        if (tasks == null || tasks.Count == 0) return $"{taskCount} task(s)";

        var lines = new StringBuilder();
        foreach (var task in tasks.OrderBy(t => t.Sequence).Take(PreviewTaskCount))
        {
            string title = string.IsNullOrWhiteSpace(task.Title) ? "(untitled task)" : task.Title.ReplaceLineEndings(" ").Trim();
            if (title.Length > PreviewTitleLength) title = title[..(PreviewTitleLength - 1)] + "…";
            if (lines.Length > 0) lines.Append('\n');
            lines.Append('#').Append(task.Sequence).Append(' ').Append(title)
                .Append(" · ").Append(task.Status)
                .Append(" · ").Append(task.StartedAtUtc.ToLocalTime().ToString("yyyy-MM-dd"));
        }

        int more = taskCount - Math.Min(PreviewTaskCount, tasks.Count);
        if (more > 0) lines.Append("\n+").Append(more).Append(" more");
        return lines.ToString();
    }
}
