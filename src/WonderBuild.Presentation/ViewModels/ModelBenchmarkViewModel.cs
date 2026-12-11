using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using WonderBuild.Benchmarking.Execution;
using WonderBuild.Benchmarking.Fixtures;
using WonderBuild.Benchmarking.Models;
using WonderBuild.Benchmarking.Persistence;
using WonderBuild.Benchmarking.Scoring;
using WonderBuild.Core.Attributes;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Prompts;
using WonderBuild.Presentation.Common;
using WonderBuild.Presentation.Common.Abstractions;
using WonderBuild.Presentation.Services;

namespace WonderBuild.Presentation.ViewModels;

public sealed record BenchmarkCaseDisplayItem(
    string FixtureId,
    string Title,
    string CategoryGroup,
    string CategoryDetail,
    string Language,
    string QualityDisplay,
    string MechanicalDisplay,
    string SemanticDisplay,
    string SpeedDisplay,
    string LatencyDisplay,
    string TokensDisplay,
    string DriftFlagsDisplay,
    string DetailsText,
    string RawResponse,
    string GoldenAnswer,
    BenchmarkCaseResult Result,
    BenchmarkCaseOutlier? Outlier = null,
    bool WasRejudged = false)
{
    /// <summary>The judge failed or the grade is an outlier: worth grading again.</summary>
    public bool NeedsRejudge => Result.Judge is { Succeeded: false } || Outlier != null;

    /// <summary>"Usually 7.8 (2 other runs)" for an outlier, else empty.</summary>
    public string OutlierText => Outlier is { } o
        ? $"Usually {o.TypicalQuality:0.0} ({o.OtherRuns} other runs of this profile and level)"
        : string.Empty;

    /// <summary>"↻ rejudged (was 6.3)" for a case graded again after the run, else empty; shown in the warning colour.</summary>
    public string RejudgedText => !WasRejudged
        ? string.Empty
        : Result.QualityBeforeRejudge is { } before ? $"↻ rejudged (was {before:0.0})" : "↻ rejudged";
}

public sealed record BenchmarkHistoryDisplayItem(
    string Id,
    string DisplayLabel,
    BenchmarkRunRecord Record);

/// <summary>
/// One leaderboard bar: <see cref="Value"/> is the ranked metric's average (0–10), <see cref="Low"/> the weakest run's
/// (null with one run); the fractions are the same on a 0–1 scale for bar widths.
/// </summary>
public sealed record BenchmarkLeaderboardRowItem(
    int Rank,
    string Name,
    string Detail,
    string Level,
    double Value,
    double? Low,
    string ValueText,
    string LowText,
    double ValueFraction,
    double LowFraction,
    string Note,
    string Tooltip,
    BenchmarkLeaderboardEntry Entry);

[GenViewModel]
public sealed partial class ModelBenchmarkViewModel : ViewModelBase, IDisposable
{
    private readonly BenchmarkSuiteRunner _runner;
    private readonly BenchmarkFixtureLoader _fixtureLoader;
    private readonly IBenchmarkRepository _repository;
    private readonly IPromptCatalog _prompts;
    private readonly UserSettingsManager _settingsManager;
    private readonly IUiDispatcher _dispatcher;
    private readonly IClipboardService _clipboard;
    private readonly List<ModelProviderConfig> _profiles = new();
    private readonly List<BenchmarkFixture> _allFixtures = new();
    private CancellationTokenSource? _runCts;
    private bool _disposed;

    public event Action? RequestClose;

    public ObservableCollection<string> AvailableProfileNames { get; } = new();
    /// <summary>Every thinking level, lowest first (the leaderboard's filter and legend).</summary>
    public static IReadOnlyList<string> ReasoningLevelChoices => ThinkingLevels.All;

    /// <summary>The levels the subject profile takes (<see cref="ThinkingLevels.For(ModelProviderConfig?)"/>).</summary>
    public ObservableCollection<string> AvailableReasoningLevels { get; } = new(ReasoningLevelChoices);

    /// <summary>The levels the judge takes: the dedicated judge profile's, or the subject's when it judges itself.</summary>
    public ObservableCollection<string> AvailableJudgeReasoningLevels { get; } = new(ReasoningLevelChoices);
    public ObservableCollection<string> AvailableCategoryFilters { get; } = new() { "All", "Hydration", "Plan", "Coding" };
    public ObservableCollection<string> AvailableJudgeModes { get; } = new() { "Dedicated Profile", "Self-Judge", "Mechanical Only" };
    public ObservableCollection<BenchmarkCaseDisplayItem> CaseResults { get; } = new();
    public ObservableCollection<BenchmarkHistoryDisplayItem> SavedRuns { get; } = new();
    public ObservableCollection<string> AvailableLeaderboardLevels { get; } = new(new[] { BenchmarkLeaderboard.AllLevels }.Concat(ReasoningLevelChoices));
    public ObservableCollection<string> AvailableLeaderboardMetrics { get; } = new() { "Quality", "Speed", "Combined" };
    public ObservableCollection<BenchmarkLeaderboardRowItem> LeaderboardRows { get; } = new();

    /// <summary>Saved runs in the history dropdown; the leaderboard reads further back.</summary>
    private const int HistoryListSize = 40;
    private const int LeaderboardRunLimit = 300;

    /// <summary>Every loaded saved run, newest first (more than <see cref="SavedRuns"/> shows).</summary>
    private readonly List<BenchmarkRunRecord> _leaderboardRuns = new();

    [GenProp]
    [AlsoNotify(nameof(CanRun))]
    [AlsoNotify(nameof(IsSelfJudgeWarningVisible))]
    [AlsoNotify(nameof(RunButtonText))]
    private string _selectedSubjectProfile = string.Empty;

    [GenProp]
    [AlsoNotify(nameof(RunButtonText))]
    private string _selectedReasoningEffort = "None";

    [GenProp]
    [AlsoNotify(nameof(RunButtonText))]
    private string _selectedCategoryFilter = "All";

    [GenProp]
    [AlsoNotify(nameof(ShowJudgeProfilePicker))]
    [AlsoNotify(nameof(IsSelfJudgeWarningVisible))]
    [AlsoNotify(nameof(RunButtonText))]
    private string _selectedJudgeMode = "Dedicated Profile";

    [GenProp]
    [AlsoNotify(nameof(IsSelfJudgeWarningVisible))]
    [AlsoNotify(nameof(RunButtonText))]
    private string _selectedJudgeProfile = string.Empty;

    [GenProp]
    private string _selectedJudgeReasoningEffort = "None";

    [GenProp]
    [AlsoNotify(nameof(CanRun))]
    [AlsoNotify(nameof(CanCancel))]
    [AlsoNotify(nameof(IsIdle))]
    [AlsoNotify(nameof(RunButtonText))]
    private bool _isRunning;

    [GenProp]
    private double _progressPercent;

    [GenProp]
    private string _statusMessage = "Ready. Pick a subject profile and click Run Benchmark.";

    [GenProp]
    private string _errorMessage = string.Empty;

    [GenProp]
    private bool _hasResult;

    [GenProp]
    private string _overallQualityText = "-";

    [GenProp]
    private string _overallSpeedText = "-";

    [GenProp]
    private string _reliabilityText = "-";

    [GenProp]
    private string _latencySummaryText = "-";

    [GenProp]
    private string _tokensSummaryText = "-";

    [GenProp]
    private string _categoryBreakdownText = string.Empty;

    [GenProp]
    private string _roleFitAdvisory = string.Empty;

    [GenProp]
    private bool _currentRunIsSelfJudged;

    [GenProp]
    private BenchmarkCaseDisplayItem? _selectedCase;

    [GenProp]
    private BenchmarkHistoryDisplayItem? _selectedHistoryRun;

    [GenProp]
    private BenchmarkHistoryDisplayItem? _baselineHistoryRun;

    [GenProp]
    private string _comparisonSummary = string.Empty;

    /// <summary>The structured comparison behind <see cref="ComparisonSummary"/>, for shells that show it as a table.</summary>
    [GenProp]
    private BenchmarkRunComparison? _comparison;

    /// <summary>Why some scores are low for reasons other than the model's answers: provider errors and judge failures.</summary>
    [GenProp]
    private string _runIssuesText = string.Empty;

    /// <summary>Cases finished in the running benchmark, and how many it has (for a per-case progress bar).</summary>
    [GenProp]
    private int _progressCompleted;

    [GenProp]
    private int _progressTotal;

    /// <summary>The case the running benchmark is on, its group, and "running…" or "judging…"; empty when idle.</summary>
    [GenProp]
    private string _currentCaseTitle = string.Empty;

    [GenProp]
    private string _currentCaseGroup = string.Empty;

    [GenProp]
    private string _currentCaseStage = string.Empty;

    /// <summary>Leaderboard filters: case group (All, Hydration, Plan, Coding), thinking level, and the ranking metric.</summary>
    [GenProp]
    private string _leaderboardGroup = BenchmarkLeaderboard.AllGroups;

    [GenProp]
    private string _leaderboardLevel = BenchmarkLeaderboard.AllLevels;

    [GenProp]
    private string _leaderboardMetric = "Quality";

    /// <summary>Profiles per thinking level ranked over the saved runs (several runs of one pair are averaged).</summary>
    [GenProp]
    private BenchmarkLeaderboardResult? _leaderboard;

    /// <summary>How many runs the leaderboard averages and which were left out, in one line.</summary>
    [GenProp]
    private string _leaderboardNote = string.Empty;

    /// <summary>What the bars show, e.g. "Quality (0–10) · all cases · every thinking level".</summary>
    [GenProp]
    private string _leaderboardTitle = string.Empty;

    [GenProp]
    private bool _hasLeaderboardRows;

    /// <summary>The leaderboard's reset point: runs saved before it are left out (kept in the settings); null counts every run.</summary>
    [GenProp]
    private DateTime? _leaderboardSinceUtc;

    /// <summary>Whether the leaderboard was reset, so earlier runs can be counted again.</summary>
    public bool HasLeaderboardReset => LeaderboardSinceUtc != null;

    /// <summary>The run shown in the scorecard (just finished or picked from history).</summary>
    public BenchmarkRunRecord? CurrentRun => _currentRun;

    private BenchmarkRunRecord? _currentRun;

    public bool CanRun => !IsRunning && !string.IsNullOrWhiteSpace(SelectedSubjectProfile) && _allFixtures.Count > 0;
    public bool CanCancel => IsRunning;

    /// <summary>No run or rejudge in progress: the setup and run pickers lock only while one runs (not when Run is unavailable).</summary>
    public bool IsIdle => !IsRunning;
    public bool ShowJudgeProfilePicker => SelectedJudgeMode == "Dedicated Profile";
    public bool ShowJudgeThinkingPicker => SelectedJudgeMode != "Mechanical Only";
    public bool IsSelfJudgeWarningVisible =>
        SelectedJudgeMode == "Self-Judge"
        || (SelectedJudgeMode == "Dedicated Profile"
            && !string.IsNullOrWhiteSpace(SelectedSubjectProfile)
            && string.Equals(SelectedSubjectProfile, SelectedJudgeProfile, StringComparison.OrdinalIgnoreCase));

    public string RunButtonText
    {
        get
        {
            var fixtures = FilterFixtures(SelectedCategoryFilter);
            if (fixtures.Count == 0) return "Run Benchmark";

            var judgeMode = ParseJudgeMode(SelectedJudgeMode);
            int judgeCalls = judgeMode == BenchmarkJudgeMode.MechanicalOnly
                ? 0
                : fixtures.Count(f => f.SupportsSemanticJudge);
            int totalCalls = fixtures.Count + judgeCalls;
            int estimatedInputTokens = EstimateRunInputTokens(fixtures, judgeMode);
            string tokText = estimatedInputTokens >= 1000
                ? $"~{estimatedInputTokens / 1000.0:0.#}k"
                : $"~{estimatedInputTokens}";
            return $"Run ({totalCalls} calls, {tokText} in)";
        }
    }

    partial void OnSelectedSubjectProfileChanged(string value)
    {
        RaiseCommandStates();
        SyncReasoningLevels();
    }

    partial void OnSelectedJudgeModeChanged(string value)
    {
        OnPropertyChanged(nameof(ShowJudgeThinkingPicker));
        SyncReasoningLevels();
    }

    partial void OnSelectedJudgeProfileChanged(string value) => SyncReasoningLevels();

    /// <summary>
    /// The thinking pickers offer the levels of the profiles they run: the subject's, and the judge's. A level the
    /// profile lacks moves to the closest one it has, before it leaves the list.
    /// </summary>
    private void SyncReasoningLevels()
    {
        ModelProviderConfig? subject = FindProfile(SelectedSubjectProfile);
        IReadOnlyList<string> subjectLevels = ThinkingLevels.For(subject);
        ReasoningLevelCollection.Sync(AvailableReasoningLevels, subjectLevels,
            () => SelectedReasoningEffort = ThinkingLevels.Nearest(SelectedReasoningEffort, subjectLevels));

        ModelProviderConfig? judge = SelectedJudgeMode == "Dedicated Profile" ? FindProfile(SelectedJudgeProfile) : subject;
        IReadOnlyList<string> judgeLevels = ThinkingLevels.For(judge);
        ReasoningLevelCollection.Sync(AvailableJudgeReasoningLevels, judgeLevels,
            () => SelectedJudgeReasoningEffort = ThinkingLevels.Nearest(SelectedJudgeReasoningEffort, judgeLevels));
    }
    partial void OnIsRunningChanged(bool value)
    {
        OnPropertyChanged(nameof(CanDeleteSelectedRun));
        UpdateRejudgeState();
    }

    partial void OnHasResultChanged(bool value) => RaiseCommandStates();

    partial void OnSelectedHistoryRunChanged(BenchmarkHistoryDisplayItem? value)
    {
        if (value != null && !IsRunning)
        {
            ApplyRunToView(value.Record);
        }
        UpdateComparison();
        OnPropertyChanged(nameof(CanDeleteSelectedRun));
        RaiseCommandStates();
    }

    partial void OnBaselineHistoryRunChanged(BenchmarkHistoryDisplayItem? value) => UpdateComparison();
    partial void OnLeaderboardGroupChanged(string value) => RebuildLeaderboard();
    partial void OnLeaderboardLevelChanged(string value) => RebuildLeaderboard();
    partial void OnLeaderboardMetricChanged(string value) => RebuildLeaderboard();
    partial void OnLeaderboardSinceUtcChanged(DateTime? value)
    {
        OnPropertyChanged(nameof(HasLeaderboardReset));
        RebuildLeaderboard();
    }

    public ModelBenchmarkViewModel(
        BenchmarkSuiteRunner runner,
        BenchmarkFixtureLoader fixtureLoader,
        IBenchmarkRepository repository,
        IPromptCatalog prompts,
        UserSettingsManager settingsManager,
        IUiDispatcher dispatcher,
        IClipboardService clipboard)
    {
        _runner = runner ?? throw new ArgumentNullException(nameof(runner));
        _fixtureLoader = fixtureLoader ?? throw new ArgumentNullException(nameof(fixtureLoader));
        _repository = repository ?? throw new ArgumentNullException(nameof(repository));
        _prompts = prompts ?? throw new ArgumentNullException(nameof(prompts));
        _settingsManager = settingsManager ?? throw new ArgumentNullException(nameof(settingsManager));
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _clipboard = clipboard ?? throw new ArgumentNullException(nameof(clipboard));
    }

    public void Initialize(string? initialProfileName = null, IReadOnlyList<ModelProviderConfig>? draftProfiles = null)
    {
        _profiles.Clear();
        var sourceProfiles = draftProfiles is { Count: > 0 }
            ? draftProfiles
            : _settingsManager.Current.AgentProfiles;

        foreach (var profile in sourceProfiles)
        {
            if (!string.IsNullOrWhiteSpace(profile.ProfileName))
            {
                _profiles.Add(profile);
            }
        }

        AvailableProfileNames.Clear();
        foreach (var p in _profiles)
        {
            AvailableProfileNames.Add(p.ProfileName);
        }

        string preferred = !string.IsNullOrWhiteSpace(initialProfileName)
            ? initialProfileName
            : _settingsManager.Current.ActiveProfileName;

        SelectedSubjectProfile = AvailableProfileNames.FirstOrDefault(
                n => string.Equals(n, preferred, StringComparison.OrdinalIgnoreCase))
            ?? AvailableProfileNames.FirstOrDefault()
            ?? string.Empty;

        SelectedJudgeProfile = AvailableProfileNames.FirstOrDefault(
                n => !string.Equals(n, SelectedSubjectProfile, StringComparison.OrdinalIgnoreCase))
            ?? SelectedSubjectProfile;

        SelectedJudgeMode = AvailableProfileNames.Count > 1 ? "Dedicated Profile" : "Self-Judge";
        SelectedReasoningEffort = ThinkingLevels.Nearest(_settingsManager.Current.LastReasoningLevel, AvailableReasoningLevels);
        _leaderboardSinceUtc = _settingsManager.Current.BenchmarkLeaderboardSinceUtc;

        LoadFixtures();
        _ = LoadHistoryAsync();
    }

    private void LoadFixtures()
    {
        _allFixtures.Clear();
        try
        {
            var loaded = _fixtureLoader.LoadAllWithWarnings();
            _allFixtures.AddRange(loaded.Fixtures);
            StatusMessage = $"Loaded {_allFixtures.Count} benchmark case(s). Ready to run.";
            ErrorMessage = loaded.UserWarnings.Count > 0
                ? string.Join(" | ", loaded.UserWarnings)
                : string.Empty;
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Failed to load benchmark fixtures: {ex.Message}";
            StatusMessage = "Fixture load failed.";
        }
        OnPropertyChanged(nameof(RunButtonText));
        RaiseCommandStates();
    }

    private async Task LoadHistoryAsync()
    {
        try
        {
            // Off the UI thread: the repository reads and deserializes every run synchronously.
            var runs = await Task.Run(() => _repository.ListRunsAsync(LeaderboardRunLimit));
            _dispatcher.Invoke(() =>
            {
                if (_disposed) return;
                SavedRuns.Clear();
                foreach (var run in runs.Take(HistoryListSize))
                {
                    SavedRuns.Add(ToHistoryItem(run));
                }
                _leaderboardRuns.Clear();
                _leaderboardRuns.AddRange(runs);
                RebuildLeaderboard();
            });
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "[Benchmark] Failed to load saved benchmark history.");
        }
    }

    [GenCommand(nameof(CanRun), Name = "RunBenchmarkCommand")]
    private async Task RunBenchmarkAsync()
    {
        if (IsRunning) return;

        var subject = FindProfile(SelectedSubjectProfile);
        if (subject == null)
        {
            ErrorMessage = $"Subject profile '{SelectedSubjectProfile}' not found.";
            return;
        }

        var judgeMode = ParseJudgeMode(SelectedJudgeMode);
        ModelProviderConfig? judgeProfile = null;
        if (judgeMode == BenchmarkJudgeMode.DedicatedProfile)
        {
            judgeProfile = FindProfile(SelectedJudgeProfile);
            if (judgeProfile == null)
            {
                ErrorMessage = $"Judge profile '{SelectedJudgeProfile}' not found.";
                return;
            }
        }

        var selectedFixtures = FilterFixtures(SelectedCategoryFilter);
        if (selectedFixtures.Count == 0)
        {
            ErrorMessage = $"No benchmark fixtures match filter '{SelectedCategoryFilter}'.";
            return;
        }

        ErrorMessage = string.Empty;
        CaseResults.Clear();
        SelectedCase = null;
        HasResult = false;
        ProgressPercent = 0;
        ProgressTotal = selectedFixtures.Count;
        ProgressCompleted = 0;
        CurrentCaseTitle = string.Empty;
        CurrentCaseGroup = string.Empty;
        CurrentCaseStage = string.Empty;
        IsRunning = true;

        _runCts?.Cancel();
        _runCts?.Dispose();
        _runCts = new CancellationTokenSource();
        var ct = _runCts.Token;

        var progress = new Progress<BenchmarkProgress>(p =>
        {
            _dispatcher.Invoke(() =>
            {
                if (_disposed) return;
                StatusMessage = p.StatusMessage;
                ProgressPercent = p.TotalCases > 0 ? Math.Round((double)p.CompletedCases / p.TotalCases * 100.0, 0) : 0;
                ProgressTotal = p.TotalCases;
                ProgressCompleted = p.CompletedCases;
                var running = p.CurrentStage is "Subject" or "Judge"
                    ? selectedFixtures.FirstOrDefault(f => f.Id == p.CurrentFixtureId)
                    : null;
                CurrentCaseTitle = running?.Title ?? string.Empty;
                CurrentCaseGroup = running == null ? string.Empty : BenchmarkCompositeScorer.CategoryGroupName(running.Category);
                CurrentCaseStage = running == null ? string.Empty : p.CurrentStage == "Judge" ? "judging…" : "running…";
                if (p.LatestCaseResult != null)
                {
                    var item = ToCaseItem(p.LatestCaseResult);
                    CaseResults.Add(item);
                    SelectedCase ??= item;
                }
            });
        });

        try
        {
            var request = new BenchmarkRunRequest(
                SubjectProfile: subject,
                SubjectReasoningEffort: SelectedReasoningEffort,
                JudgeMode: judgeMode,
                JudgeProfile: judgeProfile,
                JudgeReasoningEffort: SelectedJudgeReasoningEffort,
                Fixtures: selectedFixtures,
                SaveToRepository: true);

            var record = await Task.Run(() => _runner.RunAsync(request, progress, ct), ct);

            _dispatcher.Invoke(() =>
            {
                if (_disposed) return;
                ApplyRunToView(record);
                ProgressPercent = record.IsPartial
                    ? Math.Round((double)record.TotalCount / selectedFixtures.Count * 100.0, 0)
                    : 100;
                StatusMessage = record.IsPartial
                    ? $"Cancelled — saved {record.TotalCount}/{selectedFixtures.Count} completed case(s): Quality {record.OverallQualityScore:0.0}/10, Speed {record.OverallSpeedScore:0.0}/10."
                    : $"Completed {record.TotalCount} case(s): Quality {record.OverallQualityScore:0.0}/10, Speed {record.OverallSpeedScore:0.0}/10.";
                // Provider errors and judge failures are explained by RunIssuesText next to the scores.
                if (!string.IsNullOrWhiteSpace(record.PersistenceWarning))
                {
                    ErrorMessage = record.PersistenceWarning;
                }
                var historyItem = ToHistoryItem(record);
                SavedRuns.Insert(0, historyItem);
                SelectedHistoryRun = historyItem;
                if (BaselineHistoryRun == null && SavedRuns.Count > 1)
                {
                    BaselineHistoryRun = SavedRuns[1];
                }
                UpdateComparison();
                _leaderboardRuns.Insert(0, record);
                RebuildLeaderboard();
                UpdateRejudgeState();
            });
        }
        catch (OperationCanceledException)
        {
            _dispatcher.Invoke(() =>
            {
                if (_disposed) return;
                StatusMessage = "Benchmark run cancelled.";
            });
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "[Benchmark] Benchmark run failed.");
            _dispatcher.Invoke(() =>
            {
                if (_disposed) return;
                ErrorMessage = ex.Message;
                StatusMessage = "Benchmark failed.";
            });
        }
        finally
        {
            _dispatcher.Invoke(() =>
            {
                if (_disposed) return;
                CurrentCaseTitle = string.Empty;
                CurrentCaseGroup = string.Empty;
                CurrentCaseStage = string.Empty;
                IsRunning = false;
            });
        }
    }

    [GenCommand(nameof(CanCancel), Name = "CancelBenchmarkCommand")]
    private void CancelBenchmark()
    {
        _runCts?.Cancel();
        StatusMessage = "Cancelling benchmark...";
    }

    public bool CanDeleteSelectedRun => !IsRunning && SelectedHistoryRun != null;

    [GenCommand(nameof(HasResult), Name = "CopyReportCommand")]
    private async Task CopyReportAsync()
    {
        if (_currentRun == null) return;
        await _clipboard.SetTextAsync(FormatMarkdownReport(_currentRun));
        StatusMessage = "Copied Markdown benchmark report to clipboard.";
    }

    [GenCommand(nameof(CanDeleteSelectedRun), Name = "DeleteSelectedRunCommand")]
    private async Task DeleteSelectedRunAsync()
    {
        if (SelectedHistoryRun == null || IsRunning) return;
        var toDelete = SelectedHistoryRun;
        await _repository.DeleteRunAsync(toDelete.Id);
        SavedRuns.Remove(toDelete);
        _leaderboardRuns.RemoveAll(r => string.Equals(r.Id, toDelete.Id, StringComparison.OrdinalIgnoreCase));
        if (BaselineHistoryRun == toDelete) BaselineHistoryRun = null;
        SelectedHistoryRun = SavedRuns.FirstOrDefault();
        // No other saved run took its place (it was the last): the deleted run must not stay shown, or Rejudge would
        // grade it again and save it back.
        if (_currentRun != null && string.Equals(_currentRun.Id, toDelete.Id, StringComparison.OrdinalIgnoreCase)) ClearRunView();
        RebuildLeaderboard();
    }

    private void ClearRunView()
    {
        _currentRun = null;
        HasResult = false;
        _outliers = new Dictionary<string, BenchmarkCaseOutlier>();
        CaseResults.Clear();
        SelectedCase = null;
        OnPropertyChanged(nameof(CurrentRun));
        UpdateRejudgeState();
    }

    private void RebuildLeaderboard()
    {
        var metric = LeaderboardMetric switch
        {
            "Speed" => BenchmarkLeaderboardMetric.Speed,
            "Combined" => BenchmarkLeaderboardMetric.Combined,
            _ => BenchmarkLeaderboardMetric.Quality
        };
        var board = BenchmarkLeaderboard.Build(_leaderboardRuns, _allFixtures, LeaderboardGroup, LeaderboardLevel, metric, LeaderboardSinceUtc);

        LeaderboardRows.Clear();
        foreach (var e in board.Entries)
        {
            LeaderboardRows.Add(ToLeaderboardRow(e, metric));
        }
        HasLeaderboardRows = LeaderboardRows.Count > 0;
        string cases = LeaderboardGroup == BenchmarkLeaderboard.AllGroups ? "all cases" : $"{LeaderboardGroup} cases";
        string levels = LeaderboardLevel == BenchmarkLeaderboard.AllLevels ? "every thinking level" : $"{LeaderboardLevel} thinking";
        string metricName = metric switch
        {
            BenchmarkLeaderboardMetric.Speed => "Speed",
            BenchmarkLeaderboardMetric.Combined => $"Combined ({BenchmarkLeaderboard.CombinedQualityWeight:0%} quality + {1 - BenchmarkLeaderboard.CombinedQualityWeight:0%} speed)",
            _ => "Quality"
        };
        LeaderboardTitle = $"{metricName} (0–10) · {cases} · {levels}";
        LeaderboardNote = BuildLeaderboardNote(board, LeaderboardSinceUtc);
        // Last: shells redraw on this one, after the rows and texts are in place.
        Leaderboard = board;
    }

    internal static BenchmarkLeaderboardRowItem ToLeaderboardRow(BenchmarkLeaderboardEntry e, BenchmarkLeaderboardMetric metric)
    {
        var (value, lowest) = metric switch
        {
            BenchmarkLeaderboardMetric.Speed => (e.AverageSpeed, e.LowestSpeed),
            BenchmarkLeaderboardMetric.Combined => (e.AverageCombined, e.LowestCombined),
            _ => (e.AverageQuality, e.LowestQuality)
        };
        double? low = e.RunCount > 1 ? lowest : null;
        string runs = e.RunCount == 1 ? "1 run" : $"{e.RunCount} runs";
        string note = $"{runs} · {e.MedianElapsedSeconds:0.0} s"
                      + (e.AnySelfJudged ? " · self-judged" : string.Empty)
                      + (e.RejudgedCases > 0 ? $" · {e.RejudgedCases} rejudged" : string.Empty);
        string tooltip =
            $"#{e.Rank}  {e.ProfileName} · {e.ReasoningEffort} thinking ({e.ModelName})\n" +
            $"Quality {e.AverageQuality:0.0} average" +
            (e.RunCount > 1 ? $", {e.LowestQuality:0.0}–{e.HighestQuality:0.0} across {e.RunCount} runs" : " (1 run)") + "\n" +
            $"Speed {e.AverageSpeed:0.0} · median {e.MedianElapsedSeconds:0.0} s per case\n" +
            $"Combined {e.AverageCombined:0.0} ({BenchmarkLeaderboard.CombinedQualityWeight:0%} quality + {1 - BenchmarkLeaderboard.CombinedQualityWeight:0%} speed)\n" +
            // Mechanical-only runs have no judge (they count only where no case is judged, as in Hydration).
            (e.JudgeNames.Count == 0 ? "Not judged (mechanical checks only)" : $"Judged by {string.Join(", ", e.JudgeNames)}") +
            $" · latest run {e.LatestRunUtc.ToLocalTime():yyyy-MM-dd HH:mm}";
        return new BenchmarkLeaderboardRowItem(
            e.Rank,
            e.ProfileName,
            $"{e.ReasoningEffort} · {e.ModelName}",
            e.ReasoningEffort,
            value,
            low,
            $"{value:0.0}",
            low is { } l ? $"{l:0.0}" : string.Empty,
            Math.Clamp(value / 10.0, 0, 1),
            // No light bar when the weakest run equals the average, or it would cover the whole bar (as in Godot).
            low is { } lf && lf < value - 0.05 ? Math.Clamp(lf / 10.0, 0, 1) : 0,
            note,
            tooltip,
            e);
    }

    internal static string BuildLeaderboardNote(BenchmarkLeaderboardResult board, DateTime? sinceUtc = null)
    {
        string note = board.CountedRuns == 0
            ? "No saved run counts yet: run a profile with a judge on the current cases."
            : $"Averages of {board.CountedRuns} saved run(s); the light bar is each entry's weakest run.";
        if (sinceUtc is { } since)
        {
            note += $" Counting runs since the reset on {since.ToLocalTime():g}.";
        }
        if (board.LeftOut.Count > 0)
        {
            note += $" Left out: {string.Join(", ", board.LeftOut)}.";
        }
        return note;
    }

    /// <summary>
    /// Starts the leaderboard over: from now on it counts only new runs (after a prompt or scoring change, older runs
    /// measure something else). Saved runs are kept, in the history and for <see cref="CountAllRunsAsync"/>.
    /// </summary>
    [GenCommand(Name = "ResetLeaderboardCommand")]
    private Task ResetLeaderboardAsync() => SetLeaderboardSinceAsync(DateTime.UtcNow);

    /// <summary>Undoes the reset: the leaderboard counts every saved run again.</summary>
    [GenCommand(nameof(HasLeaderboardReset), Name = "CountAllRunsCommand")]
    private Task CountAllRunsAsync() => SetLeaderboardSinceAsync(null);

    private async Task SetLeaderboardSinceAsync(DateTime? sinceUtc)
    {
        LeaderboardSinceUtc = sinceUtc;
        RaiseCommandStates();
        StatusMessage = sinceUtc == null
            ? "The leaderboard counts every saved run again."
            : "Leaderboard reset: it counts only runs from now on. Saved runs are kept.";
        try
        {
            await _settingsManager.UpdateAsync(s => s.BenchmarkLeaderboardSinceUtc = sinceUtc);
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "[Benchmark] Could not save the leaderboard reset; it holds until the window closes.");
        }
    }

    [GenCommand(Name = "CloseCommand")]
    private void Close()
    {
        _runCts?.Cancel();
        RequestClose?.Invoke();
    }

    private void ApplyRunToView(BenchmarkRunRecord record)
    {
        _currentRun = record;
        HasResult = true;
        OverallQualityText = $"{record.OverallQualityScore:0.0} / 10";
        OverallSpeedText = $"{record.OverallSpeedScore:0.0} / 10";
        ReliabilityText = $"{record.ReliableCount} / {record.TotalCount} clean";
        LatencySummaryText = $"Median {record.MedianElapsedSeconds:0.0}s | TTFT {record.MedianTtftSeconds:0.0}s | {record.MedianTokensPerSec:0.0} tok/s";
        TokensSummaryText = $"Subject: {record.TotalSubjectInputTokens:N0} in / {record.TotalSubjectOutputTokens:N0} out" +
                            (record.TotalJudgeInputTokens > 0
                                ? $" | Judge: {record.TotalJudgeInputTokens:N0} in / {record.TotalJudgeOutputTokens:N0} out"
                                : string.Empty);

        CategoryBreakdownText = string.Join("   •   ",
            record.CategoryScores.Select(c => $"{c.GroupName}: Q {c.QualityScore:0.0} / S {c.SpeedScore:0.0} ({c.MedianElapsedSeconds:0.0}s)"));
        RoleFitAdvisory = record.RoleFitAdvisory;
        CurrentRunIsSelfJudged = record.IsSelfJudged;
        RunIssuesText = BuildRunIssuesText(record);
        OnPropertyChanged(nameof(CurrentRun));

        _outliers = BenchmarkOutliers.Find(record, _leaderboardRuns);
        var rejudged = (record.RejudgedCaseIds ?? Array.Empty<string>()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        CaseResults.Clear();
        foreach (var c in record.Cases)
        {
            CaseResults.Add(ToCaseItem(c, _outliers.GetValueOrDefault(c.FixtureId), rejudged.Contains(c.FixtureId)));
        }
        SelectedCase = CaseResults.FirstOrDefault();
        UpdateRejudgeState();
    }

    // --- Rejudge ---

    private IReadOnlyDictionary<string, BenchmarkCaseOutlier> _outliers = new Dictionary<string, BenchmarkCaseOutlier>();

    /// <summary>The selected case's saved answer can be graded again (the run was judged and saved, the case has a rubric).</summary>
    public bool CanRejudgeSelectedCase =>
        !IsRunning && SelectedCase != null && CanRejudgeCase(SelectedCase.Result);

    /// <summary>The shown run has cases whose judge failed or whose grade is an outlier.</summary>
    public bool CanRejudgeFlagged => !IsRunning && FlaggedCaseIds().Count > 0;

    public string RejudgeFlaggedText
    {
        get
        {
            int count = FlaggedCaseIds().Count;
            return count == 0 ? "Rejudge flagged" : $"Rejudge flagged ({count})";
        }
    }

    public string RejudgeHint =>
        _currentRun == null || _currentRun.JudgeMode == BenchmarkJudgeMode.MechanicalOnly
            ? "Rejudge needs a judged run."
            : "Rejudge grades a saved answer again with the run's judge (any judged case; the model is not called). Cases graded again show in yellow. Flagged: the judge failed, or the grade is far from this profile and level's other runs.";

    partial void OnSelectedCaseChanged(BenchmarkCaseDisplayItem? value) => UpdateRejudgeState();

    private void UpdateRejudgeState()
    {
        OnPropertyChanged(nameof(CanRejudgeSelectedCase));
        OnPropertyChanged(nameof(CanRejudgeFlagged));
        OnPropertyChanged(nameof(RejudgeFlaggedText));
        OnPropertyChanged(nameof(RejudgeHint));
        RaiseCommandStates();
    }

    private bool CanRejudgeCase(BenchmarkCaseResult c) =>
        _currentRun != null
        && _currentRun.JudgeMode != BenchmarkJudgeMode.MechanicalOnly
        && _leaderboardRuns.Any(r => r.Id == _currentRun.Id)
        && _currentRun.Cases.Any(x => x.FixtureId == c.FixtureId)
        && BenchmarkSuiteRunner.RejudgeSkipReason(c, FixturesById()) == null;

    private List<string> FlaggedCaseIds() =>
        CaseResults.Where(c => c.NeedsRejudge && CanRejudgeCase(c.Result)).Select(c => c.FixtureId).ToList();

    private Dictionary<string, BenchmarkFixture> FixturesById() =>
        _allFixtures.GroupBy(f => f.Id, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

    [GenCommand(nameof(CanRejudgeSelectedCase), Name = "RejudgeSelectedCaseCommand")]
    private Task RejudgeSelectedCaseAsync() =>
        SelectedCase == null ? Task.CompletedTask : RejudgeAsync(new[] { SelectedCase.FixtureId });

    [GenCommand(nameof(CanRejudgeFlagged), Name = "RejudgeFlaggedCommand")]
    private Task RejudgeFlaggedAsync() => RejudgeAsync(FlaggedCaseIds());

    private async Task RejudgeAsync(IReadOnlyList<string> fixtureIds)
    {
        var run = _currentRun;
        if (IsRunning || run == null || fixtureIds.Count == 0) return;

        // The run's own judge, so the new grades are comparable with its other cases.
        string? judgeName = run.JudgeMode == BenchmarkJudgeMode.SelfJudge ? run.SubjectProfileName : run.JudgeProfileName;
        var judge = judgeName == null ? null : FindProfile(judgeName);
        if (judge == null)
        {
            ErrorMessage = $"The run's judge profile '{judgeName ?? "?"}' no longer exists, so its cases cannot be graded again.";
            return;
        }
        string? judgeLevel = run.JudgeReasoningEffort ?? SelectedJudgeReasoningEffort;
        string keepSelected = SelectedCase?.FixtureId ?? string.Empty;

        ErrorMessage = string.Empty;
        ProgressTotal = fixtureIds.Count;
        ProgressCompleted = 0;
        ProgressPercent = 0;
        IsRunning = true;

        _runCts?.Cancel();
        _runCts?.Dispose();
        _runCts = new CancellationTokenSource();
        var ct = _runCts.Token;

        var progress = new Progress<BenchmarkProgress>(p =>
        {
            _dispatcher.Invoke(() =>
            {
                if (_disposed) return;
                StatusMessage = p.StatusMessage;
                ProgressTotal = p.TotalCases;
                ProgressCompleted = p.CompletedCases;
                ProgressPercent = p.TotalCases > 0 ? Math.Round((double)p.CompletedCases / p.TotalCases * 100.0, 0) : 0;
                if (p.LatestCaseResult is { } updated)
                {
                    int idx = CaseResults.ToList().FindIndex(c => c.FixtureId == updated.FixtureId);
                    if (idx >= 0)
                    {
                        bool wasSelected = ReferenceEquals(SelectedCase, CaseResults[idx]);
                        CaseResults[idx] = ToCaseItem(updated, wasRejudged: true);
                        if (wasSelected) SelectedCase = CaseResults[idx];
                    }
                }
            });
        });

        try
        {
            var result = await Task.Run(() => _runner.RejudgeAsync(run, fixtureIds, _allFixtures, judge, judgeLevel, progress, ct), ct);
            _dispatcher.Invoke(() =>
            {
                if (_disposed) return;
                ApplyRejudgedRun(result.Run, keepSelected);
                string skipped = result.Skipped.Count > 0 ? $" Skipped: {string.Join("; ", result.Skipped)}." : string.Empty;
                StatusMessage = result.RejudgedCaseIds.Count == 0
                    ? $"No case was graded again.{skipped}"
                    : $"Graded {result.RejudgedCaseIds.Count} case(s) again: Quality {run.OverallQualityScore:0.0} -> {result.Run.OverallQualityScore:0.0}.{skipped}";
                if (result.PersistenceWarning != null) ErrorMessage = result.PersistenceWarning;
            });
        }
        catch (OperationCanceledException)
        {
            _dispatcher.Invoke(() => { if (!_disposed) StatusMessage = "Rejudge cancelled."; });
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "[Benchmark] Rejudge failed.");
            _dispatcher.Invoke(() =>
            {
                if (_disposed) return;
                ErrorMessage = ex.Message;
                StatusMessage = "Rejudge failed.";
            });
        }
        finally
        {
            _dispatcher.Invoke(() =>
            {
                if (_disposed) return;
                IsRunning = false;
                UpdateRejudgeState();
            });
        }
    }

    /// <summary>Puts the re-graded run in place of the saved one everywhere (history, comparison, leaderboard, scorecard).</summary>
    private void ApplyRejudgedRun(BenchmarkRunRecord record, string keepSelectedFixtureId)
    {
        int boardIdx = _leaderboardRuns.FindIndex(r => r.Id == record.Id);
        if (boardIdx >= 0) _leaderboardRuns[boardIdx] = record;

        int histIdx = SavedRuns.ToList().FindIndex(r => r.Id == record.Id);
        if (histIdx >= 0)
        {
            bool wasBaseline = BaselineHistoryRun?.Id == record.Id;
            var item = ToHistoryItem(record);
            SavedRuns[histIdx] = item;
            // IsRunning is still set, so selecting does not re-apply the run; ApplyRunToView below does.
            SelectedHistoryRun = item;
            if (wasBaseline) BaselineHistoryRun = item;
        }

        ApplyRunToView(record);
        SelectedCase = CaseResults.FirstOrDefault(c => c.FixtureId == keepSelectedFixtureId) ?? CaseResults.FirstOrDefault();
        UpdateComparison();
        RebuildLeaderboard();
    }

    private void UpdateComparison()
    {
        if (SelectedHistoryRun == null || BaselineHistoryRun == null || SelectedHistoryRun.Id == BaselineHistoryRun.Id)
        {
            ComparisonSummary = string.Empty;
            Comparison = null;
            return;
        }

        var cmp = BenchmarkCompositeScorer.CompareRuns(BaselineHistoryRun.Record, SelectedHistoryRun.Record);
        Comparison = cmp;
        string flags = cmp.Flags.Count > 0 ? $" [{string.Join(", ", cmp.Flags)}]" : " [stable]";
        var sb = new StringBuilder();
        sb.AppendLine($"Comparing {cmp.Current.SubjectProfileName} ({cmp.Current.SubjectModelName}) vs baseline {cmp.Baseline.SubjectProfileName} ({cmp.Baseline.SubjectModelName}){flags}");
        sb.AppendLine($"Quality: {cmp.QualityDelta:+0.0;-0.0;0.0} | Speed: {cmp.SpeedDelta:+0.0;-0.0;0.0} | Median Latency: {cmp.MedianLatencyDeltaSeconds:+0.00;-0.00;0.00}s");
        if (cmp.OnlyInBaseline is { Count: > 0 } || cmp.OnlyInCurrent is { Count: > 0 })
        {
            sb.AppendLine($"Warning: Different case sets (only in baseline: {cmp.OnlyInBaseline?.Count ?? 0}, only in current: {cmp.OnlyInCurrent?.Count ?? 0}).");
        }
        foreach (var d in cmp.CaseDeltas)
        {
            string drift = d.NewDriftFlags.Count > 0 ? $" | NEW DRIFT: {string.Join(", ", d.NewDriftFlags)}" : string.Empty;
            sb.AppendLine($"  - {d.FixtureId}: Q {d.BaselineQuality:0.0} -> {d.CurrentQuality:0.0} ({d.QualityDelta:+0.0;-0.0;0.0}), {d.BaselineElapsedSeconds:0.0}s -> {d.CurrentElapsedSeconds:0.0}s{drift}");
        }
        ComparisonSummary = sb.ToString().TrimEnd();
    }

    private int EstimateRunInputTokens(IReadOnlyList<BenchmarkFixture> fixtures, BenchmarkJudgeMode judgeMode)
    {
        var profile = FindProfile(SelectedSubjectProfile) ?? new ModelProviderConfig { ProfileName = "Default" };
        int total = 0;

        try
        {
            if (_prompts.IsLoaded)
            {
                var builder = new BenchmarkPromptBuilder(_prompts);
                foreach (var fixture in fixtures)
                {
                    var composed = builder.Build(fixture, profile, SelectedReasoningEffort);
                    total += TokenEstimator.EstimateTokens(composed.Messages);
                    if (judgeMode != BenchmarkJudgeMode.MechanicalOnly && fixture.SupportsSemanticJudge)
                    {
                        // Judge receives prompt + golden + expected candidate (~golden size) + rubric (~600 overhead).
                        total += 600 + TokenEstimator.EstimateTokens(fixture.UserPrompt)
                                 + TokenEstimator.EstimateTokens(fixture.GoldenAnswer) * 2;
                    }
                }
                return total;
            }
        }
        catch (Exception ex)
        {
            Serilog.Log.Debug(ex, "[Benchmark] Token estimate fell back to fixture character count.");
        }

        foreach (var f in fixtures)
        {
            total += 3800 + TokenEstimator.EstimateTokens(f.UserPrompt) + TokenEstimator.EstimateTokens(f.SymbolOutline ?? string.Empty);
            if (f.HydratedFiles != null)
            {
                foreach (string content in f.HydratedFiles.Values) total += TokenEstimator.EstimateTokens(content);
            }
            if (judgeMode != BenchmarkJudgeMode.MechanicalOnly && f.SupportsSemanticJudge)
            {
                total += 600 + TokenEstimator.EstimateTokens(f.GoldenAnswer) * 2;
            }
        }
        return total;
    }

    private ModelProviderConfig? FindProfile(string? name) =>
        _profiles.FirstOrDefault(p => string.Equals(p.ProfileName, name, StringComparison.OrdinalIgnoreCase));

    private List<BenchmarkFixture> FilterFixtures(string filter) => filter switch
    {
        "Hydration" => _allFixtures.Where(f => f.Category == BenchmarkCategory.Hydration).ToList(),
        "Plan" => _allFixtures.Where(f => f.Category is BenchmarkCategory.PlanGoal or BenchmarkCategory.PlanChangeSet).ToList(),
        "Coding" => _allFixtures.Where(f => f.Category is BenchmarkCategory.CodingSingle or BenchmarkCategory.CodingBatch).ToList(),
        _ => _allFixtures.ToList()
    };

    private static BenchmarkJudgeMode ParseJudgeMode(string label) => label switch
    {
        "Self-Judge" => BenchmarkJudgeMode.SelfJudge,
        "Mechanical Only" => BenchmarkJudgeMode.MechanicalOnly,
        _ => BenchmarkJudgeMode.DedicatedProfile
    };

    /// <summary>
    /// A case whose provider call failed scores 0 without the model having answered (a gateway that could not switch
    /// models, a timeout); say so, with the first error, so the score is not read as the model's.
    /// </summary>
    internal static string BuildRunIssuesText(BenchmarkRunRecord record)
    {
        var lines = new List<string>();
        var failed = record.Cases.Where(c => !c.TransportSucceeded).ToList();
        if (failed.Count > 0)
        {
            string firstError = failed.Select(c => c.TransportError).FirstOrDefault(e => !string.IsNullOrWhiteSpace(e)) ?? "no error text";
            firstError = firstError.ReplaceLineEndings(" ").Trim();
            if (firstError.Length > 140) firstError = firstError[..140] + "…";
            lines.Add($"{failed.Count} of {record.Cases.Count} case(s) got no answer from the provider and score 0 ({firstError}).");
        }
        if (record.JudgeFailedCount > 0)
        {
            lines.Add($"The judge failed on {record.JudgeFailedCount} case(s); those use mechanical scores only.");
        }
        return string.Join("\n", lines);
    }

    private static BenchmarkHistoryDisplayItem ToHistoryItem(BenchmarkRunRecord r) =>
        new(r.Id,
            $"{r.ExecutedAtUtc.ToLocalTime():MM-dd HH:mm} | {r.SubjectProfileName} ({r.SubjectModelName}) | Q:{r.OverallQualityScore:0.0} S:{r.OverallSpeedScore:0.0}" +
            (r.IsPartial ? $" [partial {r.TotalCount}]" : string.Empty) +
            (r.JudgeFailedCount > 0 ? " [judge err]" : string.Empty) +
            (r.RejudgedCaseIds is { Count: > 0 } rejudged ? $" [rejudged {rejudged.Count}]" : string.Empty),
            r);

    private static BenchmarkCaseDisplayItem ToCaseItem(BenchmarkCaseResult c, BenchmarkCaseOutlier? outlier = null, bool wasRejudged = false)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Case: {c.FixtureTitle} ({c.Category}, {c.Language})");
        if (outlier != null)
        {
            sb.AppendLine($"Outlier: this profile and level usually get {outlier.TypicalQuality:0.0} here (median of {outlier.OtherRuns} other runs). Rejudge to check the grade.");
        }
        if (c.Judge is { Succeeded: false })
        {
            sb.AppendLine("The judge failed, so this case uses its mechanical score only. Rejudge grades the saved answer again.");
        }
        if (wasRejudged)
        {
            sb.AppendLine(c.QualityBeforeRejudge is { } before
                ? $"Graded again after the run (Rejudge): quality was {before:0.0}, now {c.QualityScore:0.0}."
                : "Graded again after the run (Rejudge).");
        }
        sb.AppendLine($"Quality: {c.QualityScore:0.0}/10 (Mechanical: {c.Mechanical.MechanicalScore:0.0}/10" +
                      (c.Judge?.SemanticScore is { } sem ? $", Judge: {sem:0.0}/10" : ", Mechanical-only") +
                      (c.Mechanical.QualityScoreCap is { } cap ? $", Cap: {cap:0.0}" : string.Empty) + ")");
        sb.AppendLine($"Speed: {c.SpeedScore:0.0}/10 | Total: {c.ElapsedSeconds:0.00}s | TTFT: {c.TtftSeconds:0.00}s | {c.GenerationTokensPerSec:0.0} tok/s");
        sb.AppendLine($"Tokens: {c.SubjectInputTokens:N0} in / {c.SubjectOutputTokens:N0} out (cached {c.SubjectCachedTokens:N0})");
        if (!c.TransportSucceeded && !string.IsNullOrWhiteSpace(c.TransportError))
        {
            sb.AppendLine($"Transport Error: {c.TransportError}");
        }

        sb.AppendLine("\n--- Mechanical Checks ---");
        foreach (var check in c.Mechanical.Checks)
        {
            sb.AppendLine($"[{(check.Passed ? "PASS" : "FAIL")}] {check.Name}: {check.Detail}");
        }

        if (c.Judge != null)
        {
            sb.AppendLine($"\n--- Judge Rubric ({(c.Judge.Succeeded ? $"{c.Judge.SemanticScore:0.0}/10" : $"Failed: {c.Judge.Error}")}) ---");
            if (!string.IsNullOrWhiteSpace(c.Judge.Summary))
            {
                sb.AppendLine($"Summary: {c.Judge.Summary}");
            }
            foreach (var g in c.Judge.Grades)
            {
                sb.AppendLine($"[{g.Verdict.ToString().ToUpperInvariant()}] ({g.Weight:0.#}w) {g.CriterionId}: {g.Reason}");
            }
        }

        if (c.AllDriftFlags.Count > 0)
        {
            sb.AppendLine($"\nDrift Flags: {string.Join(", ", c.AllDriftFlags)}");
        }

        return new BenchmarkCaseDisplayItem(
            FixtureId: c.FixtureId,
            Title: c.FixtureTitle,
            CategoryGroup: BenchmarkCompositeScorer.CategoryGroupName(c.Category),
            CategoryDetail: c.Category.ToString(),
            Language: c.Language,
            QualityDisplay: $"{c.QualityScore:0.0}",
            MechanicalDisplay: $"{c.Mechanical.MechanicalScore:0.0}",
            SemanticDisplay: c.Judge == null ? "-" : c.Judge.Succeeded && c.Judge.SemanticScore is { } s ? $"{s:0.0}" : "ERR",
            SpeedDisplay: $"{c.SpeedScore:0.0}",
            LatencyDisplay: $"{c.ElapsedSeconds:0.0}s",
            TokensDisplay: $"{c.SubjectInputTokens:N0}/{c.SubjectOutputTokens:N0}",
            DriftFlagsDisplay: c.AllDriftFlags.Count > 0 ? string.Join(", ", c.AllDriftFlags) : "none",
            DetailsText: sb.ToString().TrimEnd(),
            RawResponse: IndentJsonForDisplay(c.RawSubjectResponse),
            GoldenAnswer: IndentJsonForDisplay(c.GoldenAnswer),
            Result: c,
            Outlier: outlier,
            WasRejudged: wasRejudged);
    }

    private static readonly System.Text.Json.JsonSerializerOptions IndentedJson = new()
    {
        WriteIndented = true,
        // Keep quotes, <, > and non-ASCII readable in code strings instead of "-style escapes.
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    /// <summary>
    /// For the answer tabs only: a reply that is JSON (optionally inside a ```json fence) is shown indented; anything
    /// else, or JSON that does not parse, is shown exactly as received. The stored answer is never changed.
    /// </summary>
    internal static string IndentJsonForDisplay(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return text ?? string.Empty;
        string body = text.Trim();
        if (body.StartsWith("```", StringComparison.Ordinal))
        {
            int firstNewline = body.IndexOf('\n');
            int closingFence = body.LastIndexOf("```", StringComparison.Ordinal);
            if (firstNewline < 0 || closingFence <= firstNewline) return text;
            body = body[(firstNewline + 1)..closingFence].Trim();
        }
        if (body.Length == 0 || (body[0] != '{' && body[0] != '[')) return text;

        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(body);
            return System.Text.Json.JsonSerializer.Serialize(doc.RootElement, IndentedJson);
        }
        catch (System.Text.Json.JsonException)
        {
            return text;
        }
    }

    public static string FormatMarkdownReport(BenchmarkRunRecord r)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"# Model Benchmark: {r.SubjectProfileName} (`{r.SubjectModelName}`)");
        sb.AppendLine($"- Executed: {r.ExecutedAtUtc:yyyy-MM-dd HH:mm} UTC | Thinking: `{r.ReasoningEffort ?? "None"}` | Judge: `{r.JudgeMode}` ({r.JudgeProfileName ?? "none"})");
        sb.AppendLine($"- **Quality:** {r.OverallQualityScore:0.0}/10 | **Speed:** {r.OverallSpeedScore:0.0}/10 | **Reliability:** {r.ReliableCount}/{r.TotalCount}");
        sb.AppendLine($"- **Latency:** median {r.MedianElapsedSeconds:0.0}s, TTFT {r.MedianTtftSeconds:0.0}s, {r.MedianTokensPerSec:0.0} tok/s");
        sb.AppendLine($"- **Tokens:** Subject {r.TotalSubjectInputTokens:N0} in / {r.TotalSubjectOutputTokens:N0} out | Judge {r.TotalJudgeInputTokens:N0} in / {r.TotalJudgeOutputTokens:N0} out");
        sb.AppendLine($"- **Advisory:** {r.RoleFitAdvisory}");
        sb.AppendLine();
        sb.AppendLine("| Case | Category | Quality | Mech | Judge | Speed | Elapsed | Drift Flags |");
        sb.AppendLine("|---|---|---:|---:|---:|---:|---:|---|");
        foreach (var c in r.Cases)
        {
            string judgeTxt = c.Judge?.SemanticScore is { } s ? $"{s:0.0}" : "-";
            string flags = c.AllDriftFlags.Count > 0 ? string.Join(", ", c.AllDriftFlags) : "-";
            sb.AppendLine($"| `{c.FixtureId}` | {c.Category} | {c.QualityScore:0.0} | {c.Mechanical.MechanicalScore:0.0} | {judgeTxt} | {c.SpeedScore:0.0} | {c.ElapsedSeconds:0.0}s | {flags} |");
        }
        return sb.ToString().TrimEnd();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _runCts?.Cancel();
        _runCts?.Dispose();
        _runCts = null;
    }
}
