using System;
using WonderBuild.Core.Attributes;
using WonderBuild.Core.Llm;
using WonderBuild.Presentation.Common;

namespace WonderBuild.Presentation.ViewModels.Components;

[GenViewModel]
public sealed partial class TokenBudgetViewModel : ViewModelBase
{
    public const double RingCircumferenceInThicknessUnits = 18.28;

    [GenProp]
    private string _contextUsageDisplay = "-- / --";

    [GenProp]
    private string _tokenUsageDisplay = string.Empty;

    [GenProp]
    private string _contextUsageColor = "#4EC9B0";

    [GenProp]
    private string _contextUsageTooltip = string.Empty;

    [GenProp]
    private string _runtimeTokenUsageDisplay = "Session: 0 in, 0 out (0 total)";

    [GenProp]
    private double _contextUsagePercent;

    [GenProp]
    private string _ringDashArray = "0 100";

    [GenProp]
    private double _progressBarFillWidth = 0.0;

    [GenProp]
    private bool _hasProviderUsage;

    [GenProp]
    private string _providerUsageDisplay = string.Empty;

    [GenProp]
    private string _providerUsageColor = "#F1F5F9";

    private TokenUsageInfo? _lastUsage;
    private TokenUsageInfo? _currentRunUsage;
    private long _runtimeInputTokens;
    private long _runtimeOutputTokens;
    private long _runtimeCachedTokens;
    private int _currentContextLimit = 16384;
    private string? _currentProfileName;

    public long RuntimeInputTokens => _runtimeInputTokens + (_currentRunUsage?.InputTokens ?? 0);
    public long RuntimeOutputTokens => _runtimeOutputTokens + (_currentRunUsage?.OutputTokens ?? 0);
    public long RuntimeCachedTokens => _runtimeCachedTokens + (_currentRunUsage?.CachedTokens ?? 0);
    public long RuntimeTotalTokens => RuntimeInputTokens + RuntimeOutputTokens;

    public void UpdateDisplays(TokenUsageInfo usage, int contextLimit, string? profileName)
    {
        ArgumentNullException.ThrowIfNull(usage);
        _currentRunUsage = usage;
        Display(usage, contextLimit, profileName);
    }

    /// <summary>
    /// Counts the generating run's usage in the session totals without showing it: the run fills a staging session that
    /// is not shown, so the context display stays the shown session's.
    /// </summary>
    public void TrackRunUsage(TokenUsageInfo usage)
    {
        _currentRunUsage = usage ?? throw new ArgumentNullException(nameof(usage));
        OnPropertyChanged(nameof(RuntimeInputTokens));
        OnPropertyChanged(nameof(RuntimeOutputTokens));
        OnPropertyChanged(nameof(RuntimeCachedTokens));
        OnPropertyChanged(nameof(RuntimeTotalTokens));
    }

    /// <summary>
    /// Shows a selected session's run: its last usage on its own profile's context window, or an empty window when it
    /// reported none. The session totals are not changed.
    /// </summary>
    public void ShowRunUsage(TokenUsageInfo? usage, int contextLimit, string? profileName)
    {
        if (usage != null)
        {
            Display(usage, contextLimit, profileName);
            return;
        }

        _lastUsage = null;
        RefreshContextLimitDisplay(contextLimit, profileName);
    }

    private void Display(TokenUsageInfo usage, int contextLimit, string? profileName)
    {
        _lastUsage = usage;
        if (contextLimit > 0) _currentContextLimit = contextLimit;
        if (profileName != null) _currentProfileName = profileName;

        int limit = _currentContextLimit > 0 ? _currentContextLimit : 16384;
        int total = usage.TotalTokens > 0 ? usage.TotalTokens : (usage.InputTokens + usage.OutputTokens);
        double percentUsed = limit > 0 ? Math.Clamp((double)total / limit * 100.0, 0, 100) : 0;

        ApplyPercentMetrics(total, limit, percentUsed, _currentProfileName);

        long currentSessionTotal = RuntimeTotalTokens;
        string sessTotalStr = FormatCompactTokens(currentSessionTotal);

        string inTokensDisplay = usage.CachedTokens > 0
            ? $"{usage.InputTokens:N0} in ({usage.CachedTokens:N0} cached)"
            : $"{usage.InputTokens:N0} in";

        TokenUsageDisplay = $"Tokens: {inTokensDisplay}, {usage.OutputTokens:N0} out (Session: {sessTotalStr})";

        string runDetails = usage.CachedTokens > 0
            ? $"Run: {usage.InputTokens:N0} in ({usage.CachedTokens:N0} cached), {usage.OutputTokens:N0} out ({total:N0} total)"
            : $"Run: {usage.InputTokens:N0} in, {usage.OutputTokens:N0} out ({total:N0} total)";

        long sessCached = RuntimeCachedTokens;
        string sessDetails = sessCached > 0
            ? $"Session: {RuntimeInputTokens:N0} in ({sessCached:N0} cached), {RuntimeOutputTokens:N0} out ({currentSessionTotal:N0} total)"
            : $"Session: {RuntimeInputTokens:N0} in, {RuntimeOutputTokens:N0} out ({currentSessionTotal:N0} total)";

        RuntimeTokenUsageDisplay = $"{runDetails}\n{sessDetails}";

        OnPropertyChanged(nameof(RuntimeInputTokens));
        OnPropertyChanged(nameof(RuntimeOutputTokens));
        OnPropertyChanged(nameof(RuntimeCachedTokens));
        OnPropertyChanged(nameof(RuntimeTotalTokens));
    }

    public void UpdateEstimatedTokens(int estimatedTokens)
    {
        if (estimatedTokens <= 0)
        {
            if (_lastUsage == null)
            {
                RefreshContextLimitDisplay(_currentContextLimit, _currentProfileName);
            }
            return;
        }

        int limit = _currentContextLimit > 0 ? _currentContextLimit : 16384;
        int total = _lastUsage is { TotalTokens: > 0 } u
            ? u.TotalTokens
            : estimatedTokens;
        double percentUsed = limit > 0 ? Math.Clamp((double)total / limit * 100.0, 0, 100) : 0;

        ApplyPercentMetrics(total, limit, percentUsed, _currentProfileName);
    }

    public void RefreshContextLimitDisplay(int contextLimit, string? profileName)
    {
        if (contextLimit > 0) _currentContextLimit = contextLimit;
        if (profileName != null) _currentProfileName = profileName;

        if (_lastUsage != null)
        {
            UpdateDisplays(_lastUsage, _currentContextLimit, _currentProfileName);
            return;
        }

        int limit = _currentContextLimit > 0 ? _currentContextLimit : 16384;
        string limitStr = FormatCompactTokens(limit);
        ContextUsagePercent = 0.0;
        RingDashArray = "0 100";
        ProgressBarFillWidth = 0.0;
        ContextUsageDisplay = $"0 / {limitStr} (0.0%)";
        ContextUsageColor = "#4EC9B0";
        ContextUsageTooltip = $"Context Window Limit: {limit:N0} tokens\nProfile: {_currentProfileName ?? "Default"}";
    }

    /// <summary>
    /// Shows the usage limits the last call's provider reported (e.g. "5h 0% · weekly 5%"); null hides the row,
    /// since that provider reports none.
    /// </summary>
    public void UpdateProviderUsage(ProviderUsageLimits? limits)
    {
        if (limits == null || limits.Windows.Count == 0)
        {
            HasProviderUsage = false;
            ProviderUsageDisplay = string.Empty;
            return;
        }

        double fullest = 0.0;
        var parts = new string[limits.Windows.Count];
        for (int i = 0; i < parts.Length; i++)
        {
            var window = limits.Windows[i];
            fullest = Math.Max(fullest, window.UsedPercent);
            parts[i] = string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{window.Name} {window.UsedPercent:0.#}%");
        }

        ProviderUsageDisplay = string.Join(" · ", parts);
        ProviderUsageColor = fullest >= 90.0 ? "#F14C4C" : fullest >= 75.0 ? "#E5C07B" : "#F1F5F9";
        HasProviderUsage = true;
    }

    private void ApplyPercentMetrics(int total, int limit, double percentUsed, string? profileName)
    {
        string usedStr = FormatCompactTokens(total);
        string limitStr = FormatCompactTokens(limit);

        ContextUsagePercent = percentUsed;
        double visualRatio = total > 0 ? Math.Max(0.08, percentUsed / 100.0) : 0.0;
        RingDashArray = string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{Math.Round(visualRatio * RingCircumferenceInThicknessUnits, 2)} 100");
        ProgressBarFillWidth = total > 0 ? Math.Max(6.0, Math.Round((percentUsed / 100.0) * 204.0, 1)) : 0.0;

        ContextUsageDisplay = $"{usedStr}/{limitStr} ({percentUsed:0.0}%)";
        ContextUsageColor = percentUsed >= 90.0 ? "#F14C4C" : percentUsed >= 75.0 ? "#E5C07B" : "#38BDF8";
        ContextUsageTooltip = $"Context Window: {total:N0} / {limit:N0} tokens ({percentUsed:0.1}% used)\n" +
                              $"Profile: {profileName ?? "Default"} (Limit: {limit:N0} tokens)";
    }

    private static string FormatCompactTokens(long tokens)
    {
        if (tokens >= 1_000_000)
        {
            return $"{tokens / 1_000_000.0:0.#}M";
        }
        if (tokens > 9999)
        {
            return $"{tokens / 1000.0:0.#}K";
        }
        return $"{tokens:N0}";
    }

    public void CommitRunUsage()
    {
        if (_currentRunUsage == null) return;

        _runtimeInputTokens += _currentRunUsage.InputTokens;
        _runtimeOutputTokens += _currentRunUsage.OutputTokens;
        _runtimeCachedTokens += _currentRunUsage.CachedTokens;
        _currentRunUsage = null;

        long totalSess = _runtimeInputTokens + _runtimeOutputTokens;
        string sessTotalStr = FormatCompactTokens(totalSess);

        if (_lastUsage != null)
        {
            int total = _lastUsage.TotalTokens > 0 ? _lastUsage.TotalTokens : (_lastUsage.InputTokens + _lastUsage.OutputTokens);

            string inTokensDisplay = _lastUsage.CachedTokens > 0
                ? $"{_lastUsage.InputTokens:N0} in ({_lastUsage.CachedTokens:N0} cached)"
                : $"{_lastUsage.InputTokens:N0} in";

            TokenUsageDisplay = $"Tokens: {inTokensDisplay}, {_lastUsage.OutputTokens:N0} out (Session: {sessTotalStr})";

            string runDetails = _lastUsage.CachedTokens > 0
                ? $"Last Run: {_lastUsage.InputTokens:N0} in ({_lastUsage.CachedTokens:N0} cached), {_lastUsage.OutputTokens:N0} out ({total:N0} total)"
                : $"Last Run: {_lastUsage.InputTokens:N0} in, {_lastUsage.OutputTokens:N0} out ({total:N0} total)";

            string sessDetails = _runtimeCachedTokens > 0
                ? $"Session: {_runtimeInputTokens:N0} in ({_runtimeCachedTokens:N0} cached), {_runtimeOutputTokens:N0} out ({totalSess:N0} total)"
                : $"Session: {_runtimeInputTokens:N0} in, {_runtimeOutputTokens:N0} out ({totalSess:N0} total)";

            RuntimeTokenUsageDisplay = $"{runDetails}\n{sessDetails}";
        }

        OnPropertyChanged(nameof(RuntimeInputTokens));
        OnPropertyChanged(nameof(RuntimeOutputTokens));
        OnPropertyChanged(nameof(RuntimeCachedTokens));
        OnPropertyChanged(nameof(RuntimeTotalTokens));
    }

    public void ResetRuntimeTotals()
    {
        _runtimeInputTokens = 0;
        _runtimeOutputTokens = 0;
        _runtimeCachedTokens = 0;
        _currentRunUsage = null;

        if (_lastUsage != null)
        {
            UpdateDisplays(_lastUsage, _currentContextLimit, _currentProfileName);
        }
        else
        {
            TokenUsageDisplay = string.Empty;
            RuntimeTokenUsageDisplay = "Session: 0 in, 0 out (0 total)";
        }

        OnPropertyChanged(nameof(RuntimeInputTokens));
        OnPropertyChanged(nameof(RuntimeOutputTokens));
        OnPropertyChanged(nameof(RuntimeCachedTokens));
        OnPropertyChanged(nameof(RuntimeTotalTokens));
    }
}
