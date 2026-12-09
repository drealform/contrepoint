using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Input;
using WonderBuild.Core.Attributes;
using WonderBuild.Core.Llm.PromptCache;
using WonderBuild.Core.Orchestration.Pipelines;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.Common;

namespace WonderBuild.Presentation.ViewModels.Components;

[GenViewModel]
public sealed partial class PromptCompositionViewModel : ViewModelBase
{
    private readonly IClipboardService _clipboard;
    private readonly IPrefixHashTracker? _hashTracker;

    [GenProp(nameof(SelectedPhaseComposition))]
    private PromptCompositionRecord? _currentRecord;

    partial void OnSelectedPhaseCompositionChanged(PromptCompositionRecord? value)
    {
        if (value == null && PhaseCompositions.Count > 0)
        {
            SelectPhaseRecord(PhaseCompositions[^1], forceRefresh: true);
            return;
        }

        RefreshDisplayedSegments();
        NotifyMetricsChanged();
    }

    [GenProp]
    [AlsoNotify(nameof(SelectedSegmentContent))]
    [AlsoNotify(nameof(SelectedSegmentHeader))]
    private PromptSegmentItem? _selectedSegment;

    [GenProp]
    private double _vialTargetHeight = VialFluidLayoutCalculator.DefaultTotalTargetHeight;

    partial void OnVialTargetHeightChanged(double value)
    {
        RefreshDisplayedSegments();
    }

    public ObservableCollection<PromptCompositionRecord> PhaseCompositions { get; } = new();
    public ObservableCollection<PromptSegmentItem> Segments { get; } = new();
    public ObservableCollection<PromptSegmentItem> VialSegments { get; } = new();

    public string SelectedSegmentContent => SelectedSegment switch
    {
        null => "Select a segment from the table above to inspect its raw prompt content.",
        { Content.Length: > 0 } segment => segment.Content,
        _ => "[EMPTY] — this tier has no content in the current run."
    };
    public string SelectedSegmentHeader => SelectedSegment != null 
        ? $"[{SelectedSegment.Id}] {SelectedSegment.Name} ({SelectedSegment.Bytes:N0} Bytes, ~{SelectedSegment.EstimatedTokens:N0} Tokens)" 
        : "Segment Content Drill-Down";

    // Proof Card Metrics (Single Unified Cached Prefix Hash)
    public string SessionPrefixLength => _currentRecord != null ? $"{_currentRecord.Proof.SessionPrefixBytes:N0} B (~{_currentRecord.Proof.EstimatedSessionTokens:N0}t)" : "--";
    public string SessionPrefixHash => _currentRecord?.Proof.SessionPrefixHash ?? "--";
    public string ExpectedCacheableTokens => _currentRecord != null ? $"~{_currentRecord.ExpectedCacheableTokens:N0}" : "--";
    public string ActualCachedTokens => _currentRecord != null ? $"{_currentRecord.ActualCachedTokens:N0}" : "--";
    public string CallSummary => _currentRecord?.CallSummary ?? string.Empty;
    public bool HasCallSummary => !string.IsNullOrEmpty(CallSummary);
    public string CacheVerdict => _currentRecord?.CacheVerdict ?? "Awaiting Prompt Execution";
    public string CacheVerdictDetail => _currentRecord?.CacheVerdictDetail ?? "Execute a prompt to verify implicit prefix parity.";
    public bool IsCacheHit => _currentRecord?.IsCacheHit ?? false;
    public int TotalEstimatedTokens => Segments.Sum(s => s.EstimatedTokens);
        public long TotalContextBytes => Segments.Sum(s => Math.Max(0, s.Bytes));

        public string TotalContextSizeDisplay
        {
            get
            {
                long bytes = TotalContextBytes;
                int tokens = TotalEstimatedTokens;
                string sizeText;
                if (bytes >= 1024 * 1024)
                    sizeText = $"{bytes / (1024.0 * 1024.0):0.00} MB";
                else if (bytes >= 1024)
                    sizeText = $"{bytes / 1024.0:0.0} KB";
                else
                    sizeText = $"{bytes:N0} B";

                return $"{tokens:N0} tokens ({sizeText})";
            }
        }

    public string CacheHitRatioDisplay
    {
        get
        {
            if (_currentRecord == null) return "0.0%";
            int totalEst = TotalEstimatedTokens;
            if (totalEst <= 0) return "0.0%";
            if (_currentRecord.ActualCachedTokens > 0)
            {
                double actualPct = Math.Clamp((double)_currentRecord.ActualCachedTokens / totalEst * 100.0, 0.0, 100.0);
                return $"{actualPct:0.0}%";
            }
            if (_currentRecord.ExpectedCacheableTokens > 0)
            {
                double expPct = Math.Clamp((double)_currentRecord.ExpectedCacheableTokens / totalEst * 100.0, 0.0, 100.0);
                return $"~{expPct:0.0}%";
            }
            return "0.0%";
        }
    }

    public string HydrationSegmentSummary
    {
        get
        {
            var runContext = string.Join("\n\n", Segments
                .Where(s => s.IsRunContext && !string.IsNullOrWhiteSpace(s.Content))
                .OrderByDescending(s => s.LogicalOrder)
                .Select(s => s.Content));
            return string.IsNullOrWhiteSpace(runContext)
                ? "No workspace hydration context present in this prompt run."
                : runContext;
        }
    }

    [GenProp]
    private string _astPercentDisplay = "0.0%";

    [GenProp]
    private string _filesPercentDisplay = "0.0%";
    
    public PromptCompositionViewModel(
        IClipboardService clipboard, IPrefixHashTracker? hashTracker = null, JournalCompactionViewModel? journal = null)
    {
        _clipboard = clipboard ?? throw new ArgumentNullException(nameof(clipboard));
        _hashTracker = hashTracker;
        Journal = journal;
    }

    /// <summary>Compact Journal; null where the app has no model to call (the button is then hidden).</summary>
    public JournalCompactionViewModel? Journal { get; }

    [GenCommand(Name = "CopySegmentContentCommand")]
    private async Task CopySegmentContentAsync()
    {
        if (!string.IsNullOrEmpty(SelectedSegment?.Content))
        {
            await _clipboard.SetTextAsync(SelectedSegment.Content);
        }
    }

    private static PromptCompositionRecord WithDisplayName(PromptCompositionRecord record)
    {
        string name = PipelinePhases.DisplayName(record.PhaseName);
        return ReferenceEquals(name, record.PhaseName) ? record : record with { PhaseName = name };
    }

    public void ResetForNewRun()
    {
        PhaseCompositions.Clear();
        _currentRecord = null;
        RefreshDisplayedSegments();
        OnPropertyChanged(nameof(SelectedPhaseComposition));
        NotifyMetricsChanged();
    }

    public void UpdateComposition(PromptCompositionRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        record = WithDisplayName(record);

        int existingIndex = -1;
        for (int i = 0; i < PhaseCompositions.Count; i++)
        {
            if (string.Equals(PhaseCompositions[i].PhaseId, record.PhaseId, StringComparison.OrdinalIgnoreCase))
            {
                existingIndex = i;
                break;
            }
        }

        if (existingIndex >= 0)
        {
            PhaseCompositions[existingIndex] = record;
        }
        else
        {
            PhaseCompositions.Add(record);
        }

        SelectPhaseRecord(record, forceRefresh: true);
    }

    public void SetCompositions(IReadOnlyList<PromptCompositionRecord>? records)
    {
        if (records == null || records.Count == 0)
        {
            Clear();
            return;
        }

        PhaseCompositions.Clear();
        for (int i = 0; i < records.Count; i++)
        {
            var record = WithDisplayName(records[i]);
            int existingIndex = -1;
            for (int j = 0; j < PhaseCompositions.Count; j++)
            {
                if (string.Equals(PhaseCompositions[j].PhaseId, record.PhaseId, StringComparison.OrdinalIgnoreCase))
                {
                    existingIndex = j;
                    break;
                }
            }

            if (existingIndex >= 0)
            {
                PhaseCompositions[existingIndex] = record;
            }
            else
            {
                PhaseCompositions.Add(record);
            }
        }

        var target = PhaseCompositions.Count > 0 ? PhaseCompositions[^1] : null;
        SelectPhaseRecord(target, forceRefresh: true);
    }

    public void UpdateActualCachedTokens(string phaseId, int actualCachedTokens) =>
        ReplacePhaseRecord(phaseId, record => WithActualCachedTokens(record, actualCachedTokens));

    /// <summary><paramref name="record"/> with the provider's cached token count and the cache verdict it gives.</summary>
    public static PromptCompositionRecord WithActualCachedTokens(PromptCompositionRecord record, int actualCachedTokens)
    {
        ArgumentNullException.ThrowIfNull(record);
        var (verdict, detail, isHit) = PromptLayoutComposer.EvaluateCacheVerdict(
            record.Proof.SessionPrefixHash,
            record.ExpectedCacheableTokens,
            actualCachedTokens,
            isResponseReceived: true);

        return record with
        {
            ActualCachedTokens = actualCachedTokens,
            CacheVerdict = verdict,
            CacheVerdictDetail = detail,
            IsCacheHit = isHit
        };
    }

    public void UpdateCallSummary(string phaseId, string callSummary)
    {
        ArgumentNullException.ThrowIfNull(callSummary);
        ReplacePhaseRecord(phaseId, record => record with { CallSummary = callSummary });
    }

    /// <summary>
    /// Replaces the record of the given phase without changing which phase is displayed. Updates can outlive their
    /// composition (e.g. a reset for a new run, or a call recorded before its phase composed); those are dropped.
    /// </summary>
    private void ReplacePhaseRecord(string phaseId, Func<PromptCompositionRecord, PromptCompositionRecord> update)
    {
        ArgumentException.ThrowIfNullOrEmpty(phaseId);

        int idx = -1;
        for (int i = 0; i < PhaseCompositions.Count; i++)
        {
            if (string.Equals(PhaseCompositions[i].PhaseId, phaseId, StringComparison.OrdinalIgnoreCase))
            {
                idx = i;
                break;
            }
        }
        if (idx < 0) return;

        var targetRecord = PhaseCompositions[idx];
        var updated = WithDisplayName(update(targetRecord));
        bool isDisplayed = ReferenceEquals(_currentRecord, targetRecord);
        PhaseCompositions[idx] = updated;

        if (isDisplayed)
        {
            SelectPhaseRecord(updated, forceRefresh: true);
        }
    }

    public void EnsureSelectionAndSegments()
    {
        if (_currentRecord == null && PhaseCompositions.Count > 0)
        {
            SelectPhaseRecord(PhaseCompositions[^1], forceRefresh: true);
            return;
        }

        if (_currentRecord != null && (VialSegments.Count == 0 || Segments.Count == 0))
        {
            RefreshDisplayedSegments();
            NotifyMetricsChanged();
        }
    }

    public void CommitCurrentRun() => CommitRun(_currentRecord);

    /// <summary>Commits the prefix hash of a run's record (a run not shown commits its own, not the displayed one).</summary>
    public void CommitRun(PromptCompositionRecord? record)
    {
        if (record != null)
        {
            _hashTracker?.CommitSessionPrefixHash(record.Proof.SessionPrefixHash);
        }
    }

    public void Clear()
    {
        PhaseCompositions.Clear();
        _currentRecord = null;
        Segments.Clear();
        VialSegments.Clear();
        SelectedSegment = null;
        OnPropertyChanged(nameof(SelectedPhaseComposition));
        NotifyMetricsChanged();
    }

    private void SelectPhaseRecord(PromptCompositionRecord? record, bool forceRefresh = false)
    {
        bool changed = !Equals(_currentRecord, record);
        _currentRecord = record;
        OnPropertyChanged(nameof(SelectedPhaseComposition));

        if (changed || forceRefresh)
        {
            RefreshDisplayedSegments();
            NotifyMetricsChanged();
        }
    }

    private void RefreshDisplayedSegments()
    {
        var previousSegmentId = _selectedSegment?.Id;
        Segments.Clear();
        VialSegments.Clear();

        var recordToDisplay = _currentRecord ?? (PhaseCompositions.Count > 0 ? PhaseCompositions[^1] : null);
        if (recordToDisplay != null)
        {
            _currentRecord = recordToDisplay;
            var orderedSegments = recordToDisplay.Segments.OrderBy(s => s.LogicalOrder).ToList();
            int tierCount = orderedSegments.Count;

            long totalBytes = 0;
            double totalRawPercent = 0.0;
            for (int i = 0; i < tierCount; i++)
            {
                totalBytes += Math.Max(0, orderedSegments[i].Bytes);
                totalRawPercent += Math.Max(0.0, orderedSegments[i].PercentOfTotal);
            }

            // Recompute normalized percentages when legacy persisted records have unnormalized sums (> 100.5%)
            bool needsByteNormalization = totalBytes > 0 && (totalRawPercent > 100.5 || totalRawPercent <= 0.0);
            bool needsPercentRescale = !needsByteNormalization && totalRawPercent > 100.5;

            double effectivePercentSum = 0.0;
            var normalizedPercentages = new double[tierCount];
            for (int i = 0; i < tierCount; i++)
            {
                var seg = orderedSegments[i];
                double pct = needsByteNormalization
                    ? Math.Round((Math.Max(0, seg.Bytes) / (double)totalBytes) * 100.0, 1)
                    : needsPercentRescale
                        ? Math.Round((Math.Max(0.0, seg.PercentOfTotal) / totalRawPercent) * 100.0, 1)
                        : Math.Max(0.0, seg.PercentOfTotal);

                normalizedPercentages[i] = pct;
                effectivePercentSum += pct;
            }

            for (int i = 0; i < tierCount; i++)
            {
                var seg = orderedSegments[i];
                double pct = normalizedPercentages[i];
                double fluidHeight = VialFluidLayoutCalculator.CalculateTierHeight(pct, VialTargetHeight, tierCount, effectivePercentSum);
                var segWithHeight = seg with
                {
                    PercentOfTotal = pct,
                    FluidHeight = fluidHeight
                };
                Segments.Add(segWithHeight);
                VialSegments.Add(segWithHeight);
            }
        }

        SelectedSegment = (previousSegmentId != null
            ? Segments.FirstOrDefault(s => s.Id == previousSegmentId)
            : null)
            ?? Segments.FirstOrDefault(s => s.Id == SourceCodeSegmentId)
            ?? Segments.FirstOrDefault(s => s.Id == LegacyRunContextSegmentId)
            ?? Segments.FirstOrDefault();

        AstPercentDisplay = FormatSegmentPercent(StructureSegmentId);
        FilesPercentDisplay = FormatSegmentPercent(SourceCodeSegmentId);

        OnPropertyChanged(nameof(VialSegments));
        OnPropertyChanged(nameof(Segments));
        OnPropertyChanged(nameof(SelectedSegment));
    }

    private const string StructureSegmentId = "RA";
    private const string SourceCodeSegmentId = "RC";
    // Records persisted before the run context was split keep their single combined segment.
    private const string LegacyRunContextSegmentId = "R";

    private string FormatSegmentPercent(string segmentId)
    {
        var seg = Segments.FirstOrDefault(s => string.Equals(s.Id, segmentId, StringComparison.OrdinalIgnoreCase));
        return $"{seg?.PercentOfTotal ?? 0.0:0.0}%";
    }

    private void NotifyMetricsChanged()
    {
        OnPropertyChanged(nameof(SessionPrefixLength));
        OnPropertyChanged(nameof(SessionPrefixHash));
        OnPropertyChanged(nameof(ExpectedCacheableTokens));
        OnPropertyChanged(nameof(ActualCachedTokens));
        OnPropertyChanged(nameof(CallSummary));
        OnPropertyChanged(nameof(HasCallSummary));
        OnPropertyChanged(nameof(CacheVerdict));
        OnPropertyChanged(nameof(CacheVerdictDetail));
        OnPropertyChanged(nameof(IsCacheHit));
        OnPropertyChanged(nameof(TotalEstimatedTokens));
        OnPropertyChanged(nameof(TotalContextBytes));
        OnPropertyChanged(nameof(TotalContextSizeDisplay));        
        OnPropertyChanged(nameof(CacheHitRatioDisplay));
        OnPropertyChanged(nameof(HydrationSegmentSummary));
    }
}
