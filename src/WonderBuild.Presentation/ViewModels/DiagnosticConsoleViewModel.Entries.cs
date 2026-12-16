using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows.Input;
using WonderBuild.Presentation.Common;

namespace WonderBuild.Presentation.ViewModels.Components;

/// <summary>Which entries of the diagnostics log are shown.</summary>
public enum DiagnosticLogFilter
{
    All,
    Calls,
    Cache,
    Pipeline,
    Problems
}

/// <summary>One shown entry of the diagnostics log, with whether its details are open.</summary>
public sealed class DiagnosticLogRow : ViewModelBase
{
    private readonly HashSet<string> _expandedKeys;
    private bool _isExpanded;

    public DiagnosticLogRow(DiagnosticLogEntry entry, HashSet<string> expandedKeys)
    {
        Entry = entry ?? throw new ArgumentNullException(nameof(entry));
        _expandedKeys = expandedKeys ?? throw new ArgumentNullException(nameof(expandedKeys));
        _isExpanded = entry.HasDetails && expandedKeys.Contains(entry.Key);
        ToggleCommand = new RelayCommand(() => IsExpanded = !IsExpanded, () => HasDetails);
    }

    public DiagnosticLogEntry Entry { get; }
    public string Time => Entry.Time;
    public string Tag => Entry.Tag;
    public DiagnosticEntryKind Kind => Entry.Kind;
    public string Summary => Entry.Summary;
    public string Metrics => Entry.Metrics;
    public bool HasMetrics => Metrics.Length > 0;
    public string Details => Entry.Details;
    public bool HasDetails => Entry.HasDetails;
    public string CallId => Entry.CallId ?? string.Empty;
    public ICommand ToggleCommand { get; }

    /// <summary>Kept across the log's refreshes (by the entry's key) while the console is not cleared.</summary>
    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            bool open = value && HasDetails;
            if (!SetProperty(ref _isExpanded, open)) return;
            if (open) _expandedKeys.Add(Entry.Key);
            else _expandedKeys.Remove(Entry.Key);
        }
    }
}

/// <summary>A filter of the diagnostics log with how many entries it holds.</summary>
public sealed class DiagnosticFilterChip : ViewModelBase
{
    private readonly Action<DiagnosticLogFilter> _select;
    private string _label;
    private bool _isSelected;

    public DiagnosticFilterChip(DiagnosticLogFilter filter, string name, Action<DiagnosticLogFilter> select, bool isSelected = false)
    {
        _select = select ?? throw new ArgumentNullException(nameof(select));
        Filter = filter;
        Name = name;
        _label = name;
        _isSelected = isSelected;
        SelectCommand = new RelayCommand(() => IsSelected = true);
    }

    public DiagnosticLogFilter Filter { get; }
    public string Name { get; }
    public ICommand SelectCommand { get; }

    public string Label
    {
        get => _label;
        set => SetProperty(ref _label, value);
    }

    /// <summary>Selecting a chip (a click, bound two-way) makes its filter the log's.</summary>
    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (SetProperty(ref _isSelected, value) && value) _select(Filter);
        }
    }
}

public sealed partial class DiagnosticConsoleViewModel
{
    private readonly HashSet<string> _expandedKeys = new(StringComparer.Ordinal);
    private IReadOnlyList<DiagnosticLogEntry> _entries = Array.Empty<DiagnosticLogEntry>();
    private IReadOnlyList<DiagnosticLogRow> _visibleEntries = Array.Empty<DiagnosticLogRow>();
    private DiagnosticLogFilter _filter = DiagnosticLogFilter.All;
    private string _searchText = string.Empty;
    private string _runSummary = string.Empty;
    private bool _isRawLogViewSelected;
    private string _parsedText = string.Empty;
    private DiagnosticFilterChip[]? _filterChips;

    /// <summary>The log as plain text (the structured view is <see cref="IsLogViewSelected"/>).</summary>
    public bool IsRawLogViewSelected
    {
        get => _isRawLogViewSelected;
        set
        {
            if (!SetProperty(ref _isRawLogViewSelected, value) || !value) return;
            IsLogViewSelected = false;
            IsRawPlanViewSelected = false;
            IsCompositionViewSelected = false;
            UpdateDisplayedText();
        }
    }

    /// <summary>The structured entries are shown (the log view); the other modes show text.</summary>
    public bool IsEntriesViewSelected => IsLogViewSelected;
    public bool IsTextViewSelected => !IsLogViewSelected;

    public IReadOnlyList<DiagnosticFilterChip> FilterChips => _filterChips ??= new[]
    {
        new DiagnosticFilterChip(DiagnosticLogFilter.All, "All", SelectFilter, isSelected: true),
        new DiagnosticFilterChip(DiagnosticLogFilter.Calls, "Calls", SelectFilter),
        new DiagnosticFilterChip(DiagnosticLogFilter.Cache, "Cache", SelectFilter),
        new DiagnosticFilterChip(DiagnosticLogFilter.Pipeline, "Pipeline", SelectFilter),
        new DiagnosticFilterChip(DiagnosticLogFilter.Problems, "Problems", SelectFilter),
    };

    public DiagnosticLogFilter Filter
    {
        get => _filter;
        set
        {
            if (!SetProperty(ref _filter, value)) return;
            foreach (var chip in FilterChips) chip.IsSelected = chip.Filter == value;
            RefreshVisibleEntries();
        }
    }

    public string SearchText
    {
        get => _searchText;
        set
        {
            if (!SetProperty(ref _searchText, value ?? string.Empty)) return;
            RefreshVisibleEntries();
        }
    }

    /// <summary>The entries the filter and search let through, oldest first.</summary>
    public IReadOnlyList<DiagnosticLogRow> VisibleEntries
    {
        get => _visibleEntries;
        private set
        {
            _visibleEntries = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasNoVisibleEntries));
            OnPropertyChanged(nameof(EmptyEntriesText));
        }
    }

    public bool HasNoVisibleEntries => _visibleEntries.Count == 0;

    public string EmptyEntriesText => _entries.Count == 0
        ? "Nothing logged yet. Run a prompt to see its calls and pipeline steps here."
        : "No entries match the filter or search.";

    /// <summary>The latest run in one line: its calls, time and tokens; empty before any call.</summary>
    public string RunSummary
    {
        get => _runSummary;
        private set
        {
            if (!SetProperty(ref _runSummary, value)) return;
            OnPropertyChanged(nameof(HasRunSummary));
        }
    }

    public bool HasRunSummary => _runSummary.Length > 0;

    private void SelectFilter(DiagnosticLogFilter filter) => Filter = filter;

    /// <summary>Reads the shown log into entries again; nothing to do while its text is unchanged.</summary>
    private void RefreshEntries(string logText)
    {
        if (string.Equals(logText, _parsedText, StringComparison.Ordinal)) return;
        _parsedText = logText;
        _entries = DiagnosticLogParser.Parse(logText);
        if (_entries.Count == 0) _expandedKeys.Clear();
        UpdateChipCounts();
        RunSummary = SummarizeLastRun(_entries);
        RefreshVisibleEntries();
    }

    private void RefreshVisibleEntries()
    {
        string search = _searchText.Trim();
        var rows = new List<DiagnosticLogRow>(_entries.Count);
        foreach (var entry in _entries)
        {
            if (!Matches(entry, _filter)) continue;
            if (search.Length > 0
                && entry.Summary.IndexOf(search, StringComparison.OrdinalIgnoreCase) < 0
                && entry.Tag.IndexOf(search, StringComparison.OrdinalIgnoreCase) < 0
                && entry.Details.IndexOf(search, StringComparison.OrdinalIgnoreCase) < 0
                && (entry.CallId?.IndexOf(search, StringComparison.OrdinalIgnoreCase) ?? -1) < 0)
            {
                continue;
            }
            rows.Add(new DiagnosticLogRow(entry, _expandedKeys));
        }
        VisibleEntries = rows;
    }

    private void UpdateChipCounts()
    {
        foreach (var chip in FilterChips)
        {
            int count = chip.Filter == DiagnosticLogFilter.All ? _entries.Count : _entries.Count(e => Matches(e, chip.Filter));
            chip.Label = count > 0 ? $"{chip.Name} {count:N0}" : chip.Name;
        }
    }

    private static bool Matches(DiagnosticLogEntry entry, DiagnosticLogFilter filter) => filter switch
    {
        DiagnosticLogFilter.Calls => entry.Kind == DiagnosticEntryKind.Call,
        DiagnosticLogFilter.Cache => entry.Kind == DiagnosticEntryKind.Cache,
        DiagnosticLogFilter.Pipeline => entry.Kind is DiagnosticEntryKind.Pipeline or DiagnosticEntryKind.Run,
        DiagnosticLogFilter.Problems => entry.Kind is DiagnosticEntryKind.Warning or DiagnosticEntryKind.Error,
        _ => true
    };

    /// <summary>The calls since the last run started (or of the whole shown log): count, time, tokens and cached share.</summary>
    internal static string SummarizeLastRun(IReadOnlyList<DiagnosticLogEntry> entries)
    {
        int start = 0;
        for (int i = entries.Count - 1; i >= 0; i--)
        {
            if (entries[i].Kind == DiagnosticEntryKind.Run && entries[i].Summary.StartsWith("Run started", StringComparison.Ordinal))
            {
                start = i;
                break;
            }
        }

        var calls = entries.Skip(start).Where(e => e.Kind == DiagnosticEntryKind.Call && e.IsCompleted).ToList();
        if (calls.Count == 0) return string.Empty;

        long input = calls.Sum(c => (long)(c.InputTokens ?? 0));
        long output = calls.Sum(c => (long)(c.OutputTokens ?? 0));
        long cached = calls.Sum(c => (long)(c.CachedTokens ?? 0));
        bool held = calls.Any(c => c.CachedHeldByChat && c.CachedTokens > 0);
        int problems = entries.Skip(start).Count(e => e.Kind is DiagnosticEntryKind.Warning or DiagnosticEntryKind.Error);
        string? runTime = entries.Skip(start).LastOrDefault(e => e.Kind == DiagnosticEntryKind.Run && e.Summary.StartsWith("Run completed", StringComparison.Ordinal))
            ?.Summary["Run completed in ".Length..];
        double callTime = calls.Sum(c => c.ElapsedSeconds ?? 0);

        var parts = new List<string>
        {
            start > 0 || entries[0].Kind == DiagnosticEntryKind.Run ? "Last run" : "Shown log",
            $"{calls.Count} call{(calls.Count == 1 ? string.Empty : "s")}",
            runTime ?? $"{callTime.ToString("0.0", CultureInfo.CurrentCulture)} s in calls",
            $"in {Compact(input)}",
            $"out {Compact(output)}",
            $"{(held ? "~" : string.Empty)}cached {Compact(cached)}{(input > 0 ? $" ({cached * 100.0 / input:0}%)" : string.Empty)}"
        };
        if (problems > 0) parts.Add($"{problems} problem{(problems == 1 ? string.Empty : "s")}");
        return string.Join("  ·  ", parts);
    }

    private static string Compact(long tokens) => tokens >= 10_000
        ? $"{(tokens / 1000.0).ToString("0.#", CultureInfo.CurrentCulture)}k"
        : tokens.ToString("N0", CultureInfo.CurrentCulture);
}
