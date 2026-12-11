using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Linq;
using WonderBuild.Core.Llm.PromptCache;
using WonderBuild.Presentation.Common;

namespace WonderBuild.Presentation.ViewModels.Components;

/// <summary>One part of the viewed prompt on the Context window card: its tokens and its share of the prompt.</summary>
public sealed record ContextWindowRow(string Name, string ValueDisplay, string ColorHex);

/// <summary>
/// The Context window card of the prompt bar. Everything on it describes one prompt: the newest of the shown run, or an
/// earlier one the user stepped back to (this run's, then those of the runs shown before it since the app started).
/// Its texts follow the current culture.
/// </summary>
public sealed class ContextWindowViewModel : ViewModelBase, IDisposable
{
    public const int MaxPreviousRuns = 10;

    /// <summary>The width of the usage bar's track on the card, in both apps.</summary>
    public const double BarTrackWidth = 232.0;

    private const double MinBarFillWidth = 6.0;

    private readonly PromptCompositionViewModel _composition;
    private readonly TokenBudgetViewModel _tokenBudget;

    // Oldest first; their segments carry no prompt text, only sizes.
    private readonly List<IReadOnlyList<PromptCompositionRecord>> _previousRuns = new();

    // INVARIANT: while following, the card shows the shown run's newest prompt (none before its first); otherwise
    // _index points into the previous runs' prompts followed by the shown run's.
    private bool _following = true;
    private int _index;
    private bool _disposed;

    public ContextWindowViewModel(PromptCompositionViewModel composition, TokenBudgetViewModel tokenBudget)
    {
        _composition = composition ?? throw new ArgumentNullException(nameof(composition));
        _tokenBudget = tokenBudget ?? throw new ArgumentNullException(nameof(tokenBudget));

        ShowPreviousCommand = new RelayCommand(ShowPrevious, () => CanShowPrevious);
        ShowNextCommand = new RelayCommand(ShowNext, () => CanShowNext);
        ShowLatestCommand = new RelayCommand(ShowLatest, () => CanShowNext);

        _composition.RunReplaced += OnRunReplaced;
        _composition.PhaseCompositions.CollectionChanged += OnPromptsChanged;
        _tokenBudget.PropertyChanged += OnTokenBudgetPropertyChanged;
        Refresh();
    }

    /// <summary>The viewed prompt's tokens against its context window, e.g. "48.2K/1M (4.8%)"; "~" marks an estimate.</summary>
    public string UsageDisplay { get; private set; } = string.Empty;

    public double BarFillWidth { get; private set; }

    /// <summary>False before the shown run's first prompt (and nothing earlier is viewed).</summary>
    public bool HasPrompt { get; private set; }

    /// <summary>There is a prompt to name or an earlier one to step back to, so the card shows its prompt line.</summary>
    public bool HasPromptLine => HasPrompt || CanShowPrevious;

    /// <summary>The viewed prompt's phase, e.g. "Design".</summary>
    public string PromptName { get; private set; } = string.Empty;

    /// <summary>Whose prompt it is and which of them, e.g. "This run · 2 of 3" or "Previous run · 3 of 3".</summary>
    public string PromptPosition { get; private set; } = string.Empty;

    /// <summary>The viewed prompt's parts that hold anything, top of the prompt's tail first.</summary>
    public IReadOnlyList<ContextWindowRow> Rows { get; private set; } = Array.Empty<ContextWindowRow>();

    /// <summary>The share of the viewed call's input read from the provider's cache; "~" marks the expected share before it answered.</summary>
    public string CacheRatioDisplay { get; private set; } = string.Empty;

    /// <summary>The viewed run has more than one prompt, so its largest is worth naming.</summary>
    public bool HasRunPeak { get; private set; }

    /// <summary>The largest prompt of the viewed run, e.g. "48.2K · Design".</summary>
    public string RunPeakDisplay { get; private set; } = string.Empty;

    public bool CanShowPrevious { get; private set; }

    /// <summary>An earlier prompt is viewed, so there is a later one to step to.</summary>
    public bool CanShowNext => !_following;

    public RelayCommand ShowPreviousCommand { get; }
    public RelayCommand ShowNextCommand { get; }
    public RelayCommand ShowLatestCommand { get; }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _composition.RunReplaced -= OnRunReplaced;
        _composition.PhaseCompositions.CollectionChanged -= OnPromptsChanged;
        _tokenBudget.PropertyChanged -= OnTokenBudgetPropertyChanged;
    }

    private int CurrentCount => _composition.PhaseCompositions.Count;

    private int EntryCount
    {
        get
        {
            int count = CurrentCount;
            for (int i = 0; i < _previousRuns.Count; i++) count += _previousRuns[i].Count;
            return count;
        }
    }

    private void ShowPrevious()
    {
        if (_following)
        {
            // The newest prompt is the last entry; before the run's first prompt the last entry is already an earlier one.
            int target = EntryCount - (CurrentCount > 0 ? 2 : 1);
            if (target < 0) return;
            _index = target;
            _following = false;
        }
        else if (_index > 0)
        {
            _index--;
        }
        else
        {
            return;
        }

        Refresh();
    }

    private void ShowNext()
    {
        if (_following) return;
        _index++;
        if (_index >= EntryCount - (CurrentCount > 0 ? 1 : 0)) _following = true;
        Refresh();
    }

    private void ShowLatest()
    {
        if (_following) return;
        _following = true;
        Refresh();
    }

    private void OnRunReplaced(IReadOnlyList<PromptCompositionRecord> prompts)
    {
        if (prompts.Count == 0) return;
        _previousRuns.Add(prompts.Select(WithoutPromptText).ToList());
        if (_previousRuns.Count > MaxPreviousRuns) _previousRuns.RemoveAt(0);
    }

    private static PromptCompositionRecord WithoutPromptText(PromptCompositionRecord record) =>
        record with { Segments = record.Segments.Select(s => s with { Content = string.Empty }).ToList() };

    private void OnPromptsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        // Cleared: a new run started, or another run is shown. Either way the card returns to the newest prompt.
        if (e.Action == NotifyCollectionChangedAction.Reset) _following = true;
        Refresh();
    }

    private void OnTokenBudgetPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(TokenBudgetViewModel.ContextLimit)) Refresh();
    }

    private void Refresh()
    {
        var viewed = Viewed();
        HasPrompt = viewed != null;
        CanShowPrevious = _following ? EntryCount > (CurrentCount > 0 ? 1 : 0) : _index > 0;

        if (viewed is { } entry)
        {
            ShowPrompt(entry);
        }
        else
        {
            ShowNoPrompt();
        }

        OnPropertyChanged(string.Empty);
        ShowPreviousCommand.RaiseCanExecuteChanged();
        ShowNextCommand.RaiseCanExecuteChanged();
        ShowLatestCommand.RaiseCanExecuteChanged();
    }

    /// <summary>The viewed prompt with its run and how many runs back that is (0: the shown run); null when there is none.</summary>
    private (PromptCompositionRecord Record, IReadOnlyList<PromptCompositionRecord> Run, int IndexInRun, int RunsBack)? Viewed()
    {
        var current = _composition.PhaseCompositions;
        if (_following)
        {
            return current.Count > 0 ? (current[^1], current, current.Count - 1, 0) : null;
        }

        int index = _index;
        for (int i = 0; i < _previousRuns.Count; i++)
        {
            var run = _previousRuns[i];
            if (index < run.Count) return (run[index], run, index, _previousRuns.Count - i);
            index -= run.Count;
        }

        if (index < current.Count) return (current[index], current, index, 0);

        // The entry is gone (the oldest run was dropped): back to the newest prompt.
        _following = true;
        return Viewed();
    }

    private void ShowPrompt((PromptCompositionRecord Record, IReadOnlyList<PromptCompositionRecord> Run, int IndexInRun, int RunsBack) entry)
    {
        var record = entry.Record;
        var (used, estimated) = UsedTokens(record);
        int limit = record.ContextWindow > 0 ? record.ContextWindow : _tokenBudget.ContextLimit;
        double percent = Math.Clamp(used * 100.0 / limit, 0.0, 100.0);

        UsageDisplay = $"{(estimated ? "~" : string.Empty)}{TokenBudgetViewModel.FormatCompactTokens(used)}/{TokenBudgetViewModel.FormatCompactTokens(limit)} ({percent:0.0}%)";
        BarFillWidth = used > 0 ? Math.Max(MinBarFillWidth, Math.Round(percent / 100.0 * BarTrackWidth, 1)) : 0.0;
        PromptName = string.IsNullOrWhiteSpace(record.PhaseName) ? record.PhaseId : record.PhaseName;
        PromptPosition = $"{RunLabel(entry.RunsBack)} · {entry.IndexInRun + 1} of {entry.Run.Count}";
        Rows = BuildRows(record);
        CacheRatioDisplay = CacheRatio(record);
        HasRunPeak = entry.Run.Count > 1;
        RunPeakDisplay = HasRunPeak ? RunPeak(entry.Run) : string.Empty;
    }

    private void ShowNoPrompt()
    {
        UsageDisplay = $"0/{TokenBudgetViewModel.FormatCompactTokens(_tokenBudget.ContextLimit)} ({0.0:0.0}%)";
        BarFillWidth = 0.0;
        // Only reached while following: an earlier prompt, when there is one, is a step back from here.
        PromptName = CanShowPrevious ? "No prompt yet" : string.Empty;
        PromptPosition = CanShowPrevious ? RunLabel(0) : string.Empty;
        Rows = Array.Empty<ContextWindowRow>();
        CacheRatioDisplay = $"{0.0:0.0}%";
        HasRunPeak = false;
        RunPeakDisplay = string.Empty;
    }

    private static string RunLabel(int runsBack) => runsBack switch
    {
        0 => "This run",
        1 => "Previous run",
        _ => $"{runsBack} runs back"
    };

    /// <summary>The call's own input and output once it answered; until then (and for a failed call) the composed prompt's estimate.</summary>
    private static (int Tokens, bool Estimated) UsedTokens(PromptCompositionRecord record)
    {
        if (record.InputTokens > 0) return (record.InputTokens + Math.Max(0, record.OutputTokens), false);
        int composed = record.Proof.EstimatedTotalTokens;
        return (composed > 0 ? composed : SegmentTokens(record), true);
    }

    private static int SegmentTokens(PromptCompositionRecord record)
    {
        int total = 0;
        for (int i = 0; i < record.Segments.Count; i++) total += Math.Max(0, record.Segments[i].EstimatedTokens);
        return total;
    }

    private static IReadOnlyList<ContextWindowRow> BuildRows(PromptCompositionRecord record)
    {
        int total = SegmentTokens(record);
        if (total <= 0) return Array.Empty<ContextWindowRow>();

        var rows = new List<ContextWindowRow>(record.Segments.Count);
        foreach (var segment in record.Segments.OrderBy(s => s.LogicalOrder))
        {
            if (segment.EstimatedTokens <= 0) continue;
            double share = segment.EstimatedTokens * 100.0 / total;
            rows.Add(new ContextWindowRow(
                ShortName(segment),
                $"{TokenBudgetViewModel.FormatCompactTokens(segment.EstimatedTokens)} · {share:0.#}%",
                segment.TierColorHex));
        }

        return rows;
    }

    // The card is narrow: the composer's full names ("Run Context: AST & Structure") are cut off there.
    private static string ShortName(PromptSegmentItem segment) => segment.Id?.ToUpperInvariant() switch
    {
        "T1" => "Prompt & directives",
        "RC" => "Source code",
        "RA" => "AST & structure",
        "R" => "Run context",
        "H0" => "Conversation journal",
        "L1" => "Workspace knowledge",
        "L0" => "System instruction",
        "T0" => "Tools header",
        _ => segment.Name
    };

    private static string CacheRatio(PromptCompositionRecord record)
    {
        if (record.InputTokens > 0)
        {
            return $"{Math.Clamp(record.ActualCachedTokens * 100.0 / record.InputTokens, 0.0, 100.0):0.0}%";
        }

        // No call figures: a running or failed call, or a record saved before they were kept.
        int composed = SegmentTokens(record);
        if (composed <= 0) return $"{0.0:0.0}%";
        if (record.ActualCachedTokens > 0) return $"{Math.Clamp(record.ActualCachedTokens * 100.0 / composed, 0.0, 100.0):0.0}%";
        if (record.ExpectedCacheableTokens > 0) return $"~{Math.Clamp(record.ExpectedCacheableTokens * 100.0 / composed, 0.0, 100.0):0.0}%";
        return $"{0.0:0.0}%";
    }

    private static string RunPeak(IReadOnlyList<PromptCompositionRecord> run)
    {
        var peak = run[0];
        var (peakTokens, peakEstimated) = UsedTokens(peak);
        for (int i = 1; i < run.Count; i++)
        {
            var (tokens, estimated) = UsedTokens(run[i]);
            if (tokens <= peakTokens) continue;
            peak = run[i];
            peakTokens = tokens;
            peakEstimated = estimated;
        }

        string name = string.IsNullOrWhiteSpace(peak.PhaseName) ? peak.PhaseId : peak.PhaseName;
        return $"{(peakEstimated ? "~" : string.Empty)}{TokenBudgetViewModel.FormatCompactTokens(peakTokens)} · {name}";
    }
}
