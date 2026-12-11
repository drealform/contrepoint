using System;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using WonderBuild.Core.Attributes;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Llm.PromptCache;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.Common;

namespace WonderBuild.Presentation.ViewModels.Components;

[GenViewModel]
public sealed partial class DiagnosticConsoleViewModel : ViewModelBase, IDiagnosticsLogSink, IDisposable
{
    private const int VisibleLogCharacterLimit = 32 * 1024;
    private const string LogPreviewNotice = "Showing the end of the log. Copy to get the full log.";

    private readonly IUiDispatcher _dispatcher;
    private readonly IClipboardService _clipboard;
    private readonly Action<string> _onJsonStabilizedHandler;
    private readonly object _stabilizerLock = new();
    private string? _lastStabilizerReason;
    private int _stabilizerBurstCount;
    private DateTime _lastStabilizerTime = DateTime.MinValue;

    private readonly object _logLock = new();
    private readonly DiagnosticLogBuffer _logBuffer = new(VisibleLogCharacterLimit);
    private bool _disposed;
    private IReadOnlyList<string> _restoredLogLines = Array.Empty<string>();
    private string _rawPlanText = string.Empty;

    // Clear/SetLog replace the buffer and bump the epoch, which invalidates a task start mark taken before them.
    private int _logEpoch;
    private int _taskLogStartEpoch = -1;
    private long _taskLogStartOffset;

    [GenProp]
    private string _displayedDiagnosticsText = string.Empty;

    [GenProp]
    private bool _isLogViewSelected = true;

    partial void OnIsLogViewSelectedChanged(bool value)
    {
        if (value)
        {
            IsRawPlanViewSelected = false;
            IsCompositionViewSelected = false;
            UpdateDisplayedText();
        }
    }

    [GenProp]
    private bool _isRawPlanViewSelected;

    partial void OnIsRawPlanViewSelectedChanged(bool value)
    {
        if (value)
        {
            IsLogViewSelected = false;
            IsCompositionViewSelected = false;
            UpdateDisplayedText();
        }
    }

    [GenProp]
    [AlsoNotify(nameof(IsCompositionVisible))]
    private bool _isCompositionViewSelected;

    partial void OnIsCompositionViewSelectedChanged(bool value)
    {
        if (value)
        {
            IsLogViewSelected = false;
            IsRawPlanViewSelected = false;
        }
    }

    public bool IsCompositionVisible => IsCompositionViewSelected;

    public PromptCompositionViewModel Composition { get; }
    public TokenBudgetViewModel? TokenBudget { get; }

    public string DiagnosticsLog
    {
        get
        {
            lock (_logLock)
            {
                return GetFullLog();
            }
        }
    }

    public DiagnosticConsoleViewModel(
        IUiDispatcher dispatcher,
        IClipboardService clipboard,
        PromptCompositionViewModel? composition = null,
        TokenBudgetViewModel? tokenBudget = null)
    {
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _clipboard = clipboard ?? throw new ArgumentNullException(nameof(clipboard));
        TokenBudget = tokenBudget;

        Composition = composition ?? new PromptCompositionViewModel(clipboard);

        _onJsonStabilizedHandler = reason =>
        {
            var now = DateTime.UtcNow;
            lock (_stabilizerLock)
            {
                if (string.Equals(_lastStabilizerReason, reason, StringComparison.Ordinal) &&
                    (now - _lastStabilizerTime).TotalSeconds < 2.0)
                {
                    _stabilizerBurstCount++;
                    return;
                }

                if (_stabilizerBurstCount > 1)
                {
                    AppendLog($"[{DateTime.Now:HH:mm:ss}] [WARN] [JsonStabilizer] Previous repair repeated {_stabilizerBurstCount - 1} additional time(s)");
                }

                _lastStabilizerReason = reason;
                _stabilizerBurstCount = 1;
                _lastStabilizerTime = now;
            }

            AppendLog($"[{DateTime.Now:HH:mm:ss}] [WARN] [JsonStabilizer] Repaired malformed JSON payload: {reason}");
        };
        WonderBuild.Core.Telemetry.SystemHealthTelemetryStore.Instance.JsonStabilizedWithReason += _onJsonStabilizedHandler;
    }

    public void Dispose()
    {
        WonderBuild.Core.Telemetry.SystemHealthTelemetryStore.Instance.JsonStabilizedWithReason -= _onJsonStabilizedHandler;
        lock (_logLock)
        {
            _disposed = true;
            ResetLog();
        }
    }

    [GenCommand(Name = "CopyDiagnosticsLogCommand")]
    private async Task CopyDiagnosticsLogAsync()
    {
        var text = IsLogViewSelected ? DiagnosticsLog : DisplayedDiagnosticsText;
        if (!string.IsNullOrEmpty(text))
        {
            await _clipboard.SetTextAsync(text);
        }
    }

    [GenCommand(Name = "ClearDiagnosticsLogCommand")]
    private void ClearDiagnosticsLog()
    {
        lock (_logLock)
        {
            ResetLog();
        }
        UpdateDisplayedText();
        OnPropertyChanged(nameof(DiagnosticsLog));
    }

    public void UpdateRawPlan(string rawPlan)
    {
        _dispatcher.Invoke(() =>
        {
            _rawPlanText = rawPlan ?? string.Empty;
            if (IsRawPlanViewSelected)
            {
                DisplayedDiagnosticsText = _rawPlanText;
            }
        });
    }

    /// <summary>
    /// Appends a line at once (so <see cref="DiagnosticsLog"/> and <see cref="GetTaskLog"/> see it immediately) and
    /// refreshes the shown text later on the UI thread, without making the caller wait for it.
    /// </summary>
    public void AppendLog(string message)
    {
        if (string.IsNullOrEmpty(message)) return;

        lock (_logLock)
        {
            if (_disposed) return;
            _logBuffer.Append(message, endLine: true);
        }
        ScheduleLogRefresh();
    }

    // 1 while a refresh is queued on the UI thread.
    private int _logRefreshPending;

    // INVARIANT: at most one refresh is queued; it reads the buffer when it runs, so a burst of lines costs one copy.
    private void ScheduleLogRefresh()
    {
        if (Interlocked.Exchange(ref _logRefreshPending, 1) == 1) return;

        _ = _dispatcher.InvokeAsync(() =>
        {
            // Cleared before the read: a line appended after it queues the next refresh.
            Volatile.Write(ref _logRefreshPending, 0);
            try
            {
                if (IsLogViewSelected) UpdateDisplayedText();
                OnPropertyChanged(nameof(DiagnosticsLog));
            }
            catch (Exception ex)
            {
                Serilog.Log.Warning(ex, "[Diagnostics] Refreshing the diagnostics log view failed.");
            }
        });
    }

    /// <summary>Marks where the running task's log begins; <see cref="GetTaskLog"/> returns the lines after it.</summary>
    public void MarkTaskLogStart()
    {
        lock (_logLock)
        {
            _taskLogStartEpoch = _logEpoch;
            _taskLogStartOffset = _logBuffer.Length;
        }
    }

    /// <summary>
    /// The running task's own log. When no mark was taken, or the console was cleared or replaced since the mark,
    /// the whole console is returned, as the start of the task can no longer be located.
    /// </summary>
    public string GetTaskLog()
    {
        lock (_logLock)
        {
            return HasTaskLogStart ? ReadAppendedLog(_taskLogStartOffset) : GetFullLog();
        }
    }

    internal string GetTaskLogTail(int characterLimit, out bool truncated)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(characterLimit);
        lock (_logLock)
        {
            return ReadLogTail(characterLimit, HasTaskLogStart ? _taskLogStartOffset : 0, !HasTaskLogStart, out truncated);
        }
    }

    private bool HasTaskLogStart => _taskLogStartEpoch == _logEpoch && _taskLogStartOffset <= _logBuffer.Length;

    public void SetLog(string? logText)
    {
        _dispatcher.Invoke(() =>
        {
            lock (_logLock)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                ResetLog();
                _logBuffer.Append(logText);
            }
            UpdateDisplayedText();
            OnPropertyChanged(nameof(DiagnosticsLog));
        });
    }

    public void RestoreLog(IReadOnlyList<string> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        _dispatcher.Invoke(() =>
        {
            lock (_logLock)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                ResetLog();
                _restoredLogLines = lines;
            }
            UpdateDisplayedText();
            OnPropertyChanged(nameof(DiagnosticsLog));
        });
    }

    private void ResetLog()
    {
        _logBuffer.Clear();
        _restoredLogLines = Array.Empty<string>();
        _logEpoch++;
    }

    private string GetFullLog() => _restoredLogLines.Count == 0
        ? ReadAppendedLog(0)
        : string.Concat(string.Join(Environment.NewLine, _restoredLogLines), ReadAppendedLog(0));

    private string ReadAppendedLog(long start) => _logBuffer.Read(start, checked((int)(_logBuffer.Length - start)));

    private string GetLogPreview()
    {
        var tail = ReadLogTail(VisibleLogCharacterLimit, 0, includeRestored: true, out bool truncated);
        return truncated ? LogPreviewNotice + Environment.NewLine + tail : tail;
    }

    private string ReadLogTail(int limit, long start, bool includeRestored, out bool truncated)
    {
        int suffixLength = (int)Math.Min(_logBuffer.Length - start, limit);
        long suffixStart = _logBuffer.Length - suffixLength;
        truncated = suffixStart > start;
        var tail = _logBuffer.Read(suffixStart, suffixLength);
        if (truncated || !includeRestored || _restoredLogLines.Count == 0) return tail;
        var builder = new StringBuilder();
        truncated = AppendRestoredLogTail(builder, limit - suffixLength);
        builder.Append(tail);
        return builder.ToString();
    }

    private bool AppendRestoredLogTail(StringBuilder builder, int budget)
    {
        var separator = Environment.NewLine;
        int start = _restoredLogLines.Count;
        int remaining = budget;
        while (start > 0)
        {
            int length = _restoredLogLines[start - 1]?.Length ?? 0;
            if (start < _restoredLogLines.Count) length += separator.Length;
            if (length > remaining) break;
            remaining -= length;
            start--;
        }

        if (start > 0 && remaining > 0)
        {
            var line = _restoredLogLines[start - 1] ?? string.Empty;
            int separatorLength = start < _restoredLogLines.Count ? separator.Length : 0;
            int separatorTail = Math.Min(remaining, separatorLength);
            int lineTail = remaining - separatorTail;
            builder.Append(line, line.Length - lineTail, lineTail);
            builder.Append(separator, separator.Length - separatorTail, separatorTail);
        }

        for (int i = start; i < _restoredLogLines.Count; i++)
        {
            if (i > start) builder.Append(separator);
            builder.Append(_restoredLogLines[i]);
        }
        return start > 0;
    }

    public void SetCompositions(IReadOnlyList<PromptCompositionRecord>? records)
    {
        _dispatcher.Invoke(() =>
        {
            Composition.SetCompositions(records);
            TokenBudget?.UpdateEstimatedTokens(Composition.TotalEstimatedTokens);
        });
    }

    public void AppendStreamingChunk(string? chunk, bool isReasoning = false)
    {
        // Streaming chunk display is driven by UpdateRawPlan
    }

    public void NotifyAgentResponseChanged()
    {
        _dispatcher.Invoke(() =>
        {
            if (IsRawPlanViewSelected)
            {
                DisplayedDiagnosticsText = _rawPlanText;
            }
        });
    }

    public void UpdateComposition(PromptCompositionRecord record)
    {
        _dispatcher.Invoke(() =>
        {
            Composition.UpdateComposition(record);
            TokenBudget?.UpdateEstimatedTokens(Composition.TotalEstimatedTokens);
        });
    }

    public void UpdateCallSummary(string phaseId, string callSummary)
    {
        _dispatcher.Invoke(() =>
        {
            Composition.UpdateCallSummary(phaseId, callSummary);
        });
    }

    public void UpdateCallUsage(string phaseId, TokenUsageInfo usage, int contextWindow)
    {
        _dispatcher.Invoke(() =>
        {
            Composition.UpdateCallUsage(phaseId, usage, contextWindow);
        });
    }

    public void CommitRun()
    {
        _dispatcher.Invoke(() =>
        {
            Composition.CommitCurrentRun();
        });
    }

    /// <summary>Commits <paramref name="record"/>'s prefix hash: the last record of a run whose compositions are not shown.</summary>
    public void CommitRun(PromptCompositionRecord? record)
    {
        _dispatcher.Invoke(() =>
        {
            Composition.CommitRun(record);
        });
    }

    public void EnsureSelectionAndSegments()
    {
        _dispatcher.Invoke(() =>
        {
            Composition.EnsureSelectionAndSegments();
        });
    }

    private void UpdateDisplayedText()
    {
        if (IsLogViewSelected)
        {
            string preview;
            lock (_logLock)
            {
                preview = GetLogPreview();
            }
            DisplayedDiagnosticsText = preview;
        }
        else if (IsRawPlanViewSelected)
        {
            DisplayedDiagnosticsText = _rawPlanText;
        }
    }
}
