using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using WonderBuild.Core.Attributes;
using WonderBuild.Core.Logging;
using WonderBuild.Presentation.Abstractions;

namespace WonderBuild.Presentation.ViewModels;

[GenViewModel]
public sealed partial class LogIssueItemViewModel : ViewModelBase
{
    private readonly IClipboardService _clipboard;

    public DateTime Timestamp { get; }
    public string Level { get; }
    public string Subsystem { get; }
    public string Message { get; }
    public string? StackTrace { get; }
    public string RawText { get; }
    public int OccurrenceCount { get; }
    public DateTime? LastTimestamp { get; }
    public IReadOnlyList<string>? OccurrenceDetails { get; }

    public bool HasStackTrace => !string.IsNullOrWhiteSpace(StackTrace);
    public bool IsError => string.Equals(Level, "ERR", StringComparison.OrdinalIgnoreCase) ||
                           string.Equals(Level, "FTL", StringComparison.OrdinalIgnoreCase);
    public bool IsGrouped => OccurrenceCount > 1;
    public string GroupBadgeText => IsGrouped ? $"×{OccurrenceCount}" : string.Empty;
    public bool HasExpandableContent => HasStackTrace || (OccurrenceDetails != null && OccurrenceDetails.Count > 1);

    public string DetailsText
    {
        get
        {
            var sb = new StringBuilder();
            if (HasStackTrace)
            {
                sb.AppendLine(StackTrace);
            }
            if (OccurrenceDetails != null && OccurrenceDetails.Count > 1)
            {
                if (sb.Length > 0) sb.AppendLine();
                sb.AppendLine($"--- All {OccurrenceCount} Occurrences ---");
                foreach (var detail in OccurrenceDetails)
                {
                    sb.AppendLine(detail);
                }
            }
            return sb.ToString().TrimEnd();
        }
    }

    [GenProp]
    private bool _isExpanded;

    public LogIssueItemViewModel(LogIssueEntry entry, IClipboardService clipboard)
    {
        ArgumentNullException.ThrowIfNull(entry);
        _clipboard = clipboard ?? throw new ArgumentNullException(nameof(clipboard));

        Timestamp = entry.Timestamp;
        Level = entry.Level;
        Subsystem = entry.Subsystem;
        Message = entry.Message;
        StackTrace = entry.StackTrace;
        RawText = entry.RawText;
        OccurrenceCount = entry.OccurrenceCount;
        LastTimestamp = entry.LastTimestamp;
        OccurrenceDetails = entry.OccurrenceDetails;
    }

    [GenCommand(Name = "ToggleExpandCommand")]
    public void ToggleExpand()
    {
        IsExpanded = !IsExpanded;
    }

    [GenCommand(Name = "CopyIssueCommand")]
    public async Task CopyIssueAsync()
    {
        var sb = new StringBuilder();
        if (IsGrouped)
        {
            sb.AppendLine($"[{Timestamp:yyyy-MM-dd HH:mm:ss.fff} - {LastTimestamp:HH:mm:ss.fff}] [{Level}] [{Subsystem}] {Message} (Grouped ×{OccurrenceCount})");
        }
        else
        {
            sb.AppendLine(!string.IsNullOrWhiteSpace(RawText) 
                ? RawText 
                : $"[{Timestamp:yyyy-MM-dd HH:mm:ss.fff}] [{Level}] [{Subsystem}] {Message}");
        }

        if (!string.IsNullOrWhiteSpace(DetailsText))
        {
            sb.AppendLine(DetailsText);
        }

        await _clipboard.SetTextAsync(sb.ToString().TrimEnd());
    }
}

[GenViewModel]
public sealed partial class LogAnalysisViewModel : ViewModelBase
{
    private readonly IClipboardService _clipboard;
    private readonly List<LogIssueItemViewModel> _allIssues;

    public event Action? RequestClose;

    public string LogFilePath { get; }
    public int TotalLinesAnalyzed { get; }
    public int ErrorCount { get; }
    public int WarningCount { get; }
    public DateTime AnalyzedAtUtc { get; }

    public ObservableCollection<LogIssueItemViewModel> DisplayedIssues { get; } = new();

    [GenProp]
    [AlsoNotify(nameof(IsAllFilterSelected))]
    [AlsoNotify(nameof(IsErrorsFilterSelected))]
    [AlsoNotify(nameof(IsWarningsFilterSelected))]
    private string _currentFilter = "All";

    public bool IsAllFilterSelected => string.Equals(_currentFilter, "All", StringComparison.OrdinalIgnoreCase);
    public bool IsErrorsFilterSelected => string.Equals(_currentFilter, "Errors", StringComparison.OrdinalIgnoreCase);
    public bool IsWarningsFilterSelected => string.Equals(_currentFilter, "Warnings", StringComparison.OrdinalIgnoreCase);

    public bool HasIssues => DisplayedIssues.Count > 0;
    public string WindowTitle => $"Log Tail Analysis — Last {TotalLinesAnalyzed} Lines";

    public LogAnalysisViewModel(LogAnalysisResult result, IClipboardService clipboard)
    {
        ArgumentNullException.ThrowIfNull(result);
        _clipboard = clipboard ?? throw new ArgumentNullException(nameof(clipboard));

        LogFilePath = result.LogFilePath;
        TotalLinesAnalyzed = result.TotalLinesAnalyzed;
        ErrorCount = result.ErrorCount;
        WarningCount = result.WarningCount;
        AnalyzedAtUtc = result.AnalyzedAtUtc;

        _allIssues = result.Issues
            .Select(i => new LogIssueItemViewModel(i, clipboard))
            .ToList();

        ApplyFilter("All");
    }

    [GenCommand(Name = "FilterAllCommand")]
    public void FilterAll() => ApplyFilter("All");

    [GenCommand(Name = "FilterErrorsCommand")]
    public void FilterErrors() => ApplyFilter("Errors");

    [GenCommand(Name = "FilterWarningsCommand")]
    public void FilterWarnings() => ApplyFilter("Warnings");

    private void ApplyFilter(string filter)
    {
        CurrentFilter = filter;
        DisplayedIssues.Clear();

        IEnumerable<LogIssueItemViewModel> filtered = filter switch
        {
            "Errors" => _allIssues.Where(i => i.IsError),
            "Warnings" => _allIssues.Where(i => !i.IsError),
            _ => _allIssues
        };

        foreach (var issue in filtered)
        {
            DisplayedIssues.Add(issue);
        }

        OnPropertyChanged(nameof(HasIssues));
    }

    [GenCommand(Name = "CopyAllIssuesCommand")]
    public async Task CopyAllIssuesAsync()
    {
        if (DisplayedIssues.Count == 0) return;

        var sb = new StringBuilder();
        sb.AppendLine($"# Log Analysis Report — {AnalyzedAtUtc:yyyy-MM-dd HH:mm:ss} UTC");
        sb.AppendLine($"# File: {LogFilePath}");
        sb.AppendLine($"# Scanned: {TotalLinesAnalyzed} lines | Errors: {ErrorCount} | Warnings: {WarningCount}");
        sb.AppendLine();

        foreach (var issue in DisplayedIssues)
        {
            if (issue.IsGrouped)
            {
                sb.AppendLine($"[{issue.Timestamp:HH:mm:ss.fff} - {issue.LastTimestamp:HH:mm:ss.fff}] [{issue.Level}] [{issue.Subsystem}] {issue.Message} (Grouped ×{issue.OccurrenceCount})");
            }
            else
            {
                sb.AppendLine($"[{issue.Timestamp:HH:mm:ss.fff}] [{issue.Level}] [{issue.Subsystem}] {issue.Message}");
            }

            if (!string.IsNullOrWhiteSpace(issue.DetailsText))
            {
                sb.AppendLine(issue.DetailsText);
            }
            sb.AppendLine();
        }

        await _clipboard.SetTextAsync(sb.ToString().TrimEnd());
    }

    [GenCommand(Name = "CloseCommand")]
    public void Close()
    {
        RequestClose?.Invoke();
    }
}
