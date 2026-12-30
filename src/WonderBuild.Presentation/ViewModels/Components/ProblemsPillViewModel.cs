using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WonderBuild.Core.Attributes;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.Ipc;
using WonderBuild.Presentation.Common;
using WonderBuild.Presentation.Common.Abstractions;
using WonderBuild.Presentation.Services;

namespace WonderBuild.Presentation.ViewModels.Components;

/// <summary>
/// The errors pill below the prompt: shown while the editor's Problems list has errors (or warnings, with Warns on),
/// and appends them below the prompt text (Ctrl+Shift+E). Beside it, a warning while the editor has not loaded every
/// project: usages and tests in those projects cannot be looked up, so a change may miss its callers.
/// </summary>
[GenViewModel]
public sealed partial class ProblemsPillViewModel : ViewModelBase, IDisposable
{
    public const string ShortcutText = "Ctrl+Shift+E";

    public const string RestartToolTip = "Errors look wrong? Restart the editor's language server: it sometimes misses a new file.";

    private readonly IWorkspaceProblemsSource _problems;
    private readonly PromptExecutionViewModel _promptExecution;
    private readonly IUiDispatcher _dispatcher;
    private readonly IUserConfirmationService _confirmation;
    private readonly IDiagnosticsLogSink? _log;
    private readonly ProblemsPromptTracker _tracker;
    private readonly ICueSoundPlayer? _cueSounds;
    private volatile bool _disposed;

    [GenProp(isPrivateSet: true)]
    [AlsoNotify(nameof(IsVisible))]
    [AlsoNotify(nameof(ToolTipText))]
    private int _errorCount;

    [GenProp(isPrivateSet: true)]
    [AlsoNotify(nameof(IsVisible))]
    [AlsoNotify(nameof(ToolTipText))]
    private int _warningCount;

    [GenProp]
    [AlsoNotify(nameof(IsVisible))]
    [AlsoNotify(nameof(ToolTipText))]
    private bool _includeWarnings;

    /// <summary>The connected editor can restart its language server: the pill shows ↻.</summary>
    [GenProp(isPrivateSet: true)]
    private bool _canRestartLanguageServer;

    private bool _isRestartingLanguageServer;

    [GenProp(isPrivateSet: true)]
    [AlsoNotify(nameof(HasIndexWarning))]
    [AlsoNotify(nameof(IsIndexWarningMinor))]
    [AlsoNotify(nameof(IndexWarningText))]
    [AlsoNotify(nameof(IndexWarningToolTip))]
    private LanguageIndexStatusPayload? _incompleteIndex;

    /// <summary>Usage lookups are off for this solution (they kept running out of time): said on the index badge.</summary>
    [GenProp(isPrivateSet: true)]
    [AlsoNotify(nameof(HasIndexWarning))]
    [AlsoNotify(nameof(IsIndexWarningMinor))]
    [AlsoNotify(nameof(IndexWarningText))]
    [AlsoNotify(nameof(IndexWarningToolTip))]
    private bool _usagesOff;

    private readonly UserSettingsManager _settings;

    public ProblemsPillViewModel(
        IWorkspaceProblemsSource problems,
        PromptExecutionViewModel promptExecution,
        IUiDispatcher dispatcher,
        IUserConfirmationService confirmation,
        ProblemsPromptTracker tracker,
        UserSettingsManager settings,
        IDiagnosticsLogSink? log = null,
        ICueSoundPlayer? cueSounds = null)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _tracker = tracker ?? throw new ArgumentNullException(nameof(tracker));
        _problems = problems ?? throw new ArgumentNullException(nameof(problems));
        _promptExecution = promptExecution ?? throw new ArgumentNullException(nameof(promptExecution));
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _confirmation = confirmation ?? throw new ArgumentNullException(nameof(confirmation));
        _log = log;
        _cueSounds = cueSounds;
        _includeWarnings = _settings.Current.IncludeWarningsInProblemsPill;
        _problems.ProblemsSummaryChanged += OnProblemsSummaryChanged;
        _incompleteIndex = Incomplete(_problems.LanguageIndex);
        _problems.LanguageIndexChanged += OnLanguageIndexChanged;
        _usagesOff = _problems.UsagesOff;
        _problems.UsagesOffChanged += OnUsagesTurnedOff;
    }

    public bool HasIndexWarning => IncompleteIndex != null || UsagesOff;

    /// <summary>Usages off, or fewer than <see cref="MinorIndexGapPercent"/>% of the projects not loaded: shown neutral, as a note.</summary>
    public bool IsIndexWarningMinor => UsagesOff || IncompleteIndex is { } index && IsMinorGap(index.UnloadedProjects.Count, index.ProjectCount);

    /// <summary>Below this share of projects not loaded, the index badge is a neutral note instead of a warning.</summary>
    public const int MinorIndexGapPercent = 10;

    internal static bool IsMinorGap(int unloaded, int total) => total > 0 && unloaded * 100 < total * MinorIndexGapPercent;

    public string IndexWarningText => UsagesOff
        ? "Usages off: too slow"
        : IncompleteIndex == null
        ? string.Empty
        : $"{LanguageName(IncompleteIndex.Language)} index: {IncompleteIndex.UnloadedProjects.Count}/{IncompleteIndex.ProjectCount} not loaded";

    public string IndexWarningToolTip
    {
        get
        {
            if (UsagesOff)
            {
                return "Looking up where a symbol is used kept running out of time in this solution, so tasks no longer wait for it."
                    + Environment.NewLine + "The model is told that callers were not looked up; check them yourself after a rename or a signature change."
                    + Environment.NewLine + Environment.NewLine + "To try again, reconnect the editor or restart the app.";
            }
            if (IncompleteIndex is not { } index) return string.Empty;
            string language = LanguageName(index.Language);
            return $"The editor has not loaded {index.UnloadedProjects.Count} of {index.ProjectCount} {language} projects:{Environment.NewLine}"
                + string.Join(Environment.NewLine, index.UnloadedProjects.Select(p => "  " + p)) + Environment.NewLine + Environment.NewLine
                + "Usages and tests in them cannot be looked up, so a change may miss its callers. "
                + $"In the editor, check the {language} output and C# Doctor; an outdated .NET SDK is a common cause.";
        }
    }

    /// <summary>INVARIANT: the pill shows exactly when Copy has something to append.</summary>
    public bool IsVisible => ErrorCount > 0 || (IncludeWarnings && WarningCount > 0);

    public string ToolTipText
    {
        get
        {
            string what = IncludeWarnings && WarningCount > 0
                ? $"{Plural(ErrorCount, "error")} and {Plural(WarningCount, "warning")}"
                : Plural(ErrorCount, "error");
            string hidden = !IncludeWarnings && WarningCount > 0 ? $" ({Plural(WarningCount, "warning")} hidden: tick Warns)" : string.Empty;
            return $"Append {what} from the Problems list below the prompt ({ShortcutText}){hidden}";
        }
    }

    partial void OnIncludeWarningsChanged(bool value)
    {
        RaiseCommandStates();
        _ = PersistIncludeWarningsAsync(value);
    }

    [GenCommand(nameof(CanCopyToPrompt))]
    private async Task CopyToPromptAsync()
    {
        if (!CanCopyToPrompt()) return;
        try
        {
            var payload = await _problems.GetProblemsAsync(new ProblemsRequest(IncludeWarnings));
            IReadOnlyList<WorkspaceProblem>? chosen = await ChooseProblemsAsync(payload.Problems);
            if (chosen is not { Count: > 0 }) return;
            string block = ProblemsPromptBlock.Format(chosen);
            await _dispatcher.InvokeAsync(() =>
            {
                _promptExecution.UserPrompt = ProblemsPromptBlock.ReplaceOrAppend(_promptExecution.UserPrompt, _tracker.LastBlock, block);
                _tracker.Remember(block);
            });
        }
        catch (Exception ex)
        {
            _log?.AppendLog($"[Problems] Could not copy problems into the prompt: {ex.Message}");
        }
    }

    private bool CanCopyToPrompt() => IsVisible && _problems.IsConnected;

    /// <summary>For errors that are not there: the server reads the projects again, and the errors that remain come back.</summary>
    [GenCommand(nameof(CanRestartServer))]
    private async Task RestartLanguageServerAsync()
    {
        if (!CanRestartServer()) return;
        _isRestartingLanguageServer = true;
        RaiseCommandStates();
        try
        {
            if (!await _problems.RestartLanguageServerAsync()) _log?.AppendLog("[Problems] The editor did not restart its language server.");
        }
        catch (Exception ex)
        {
            _log?.AppendLog($"[Problems] Could not restart the editor's language server: {ex.Message}");
        }
        finally
        {
            await _dispatcher.InvokeAsync(() =>
            {
                _isRestartingLanguageServer = false;
                RaiseCommandStates();
            });
        }
    }

    private bool CanRestartServer() => CanRestartLanguageServer && !_isRestartingLanguageServer && _problems.IsConnected;

    /// <summary>Up to the threshold everything is appended; above it the user picks the first 100, all, or nothing.</summary>
    private async Task<IReadOnlyList<WorkspaceProblem>?> ChooseProblemsAsync(IReadOnlyList<WorkspaceProblem> problems)
    {
        if (problems.Count <= ProblemsPromptBlock.LargeListThreshold) return problems;

        int choice = await _confirmation.ChooseAsync(
            "Many problems",
            $"The Problems list has {problems.Count} entries. Appending them all makes a long prompt.",
            [$"Copy first {ProblemsPromptBlock.LargeListThreshold}", $"Copy all {problems.Count}", "Cancel"]);
        return choice switch
        {
            0 => problems.Take(ProblemsPromptBlock.LargeListThreshold).ToList(),
            1 => problems,
            _ => null
        };
    }

    private void OnProblemsSummaryChanged(ProblemsSummaryPayload summary) => _ = _dispatcher.InvokeAsync(() =>
    {
        if (_disposed) return;
        bool wasVisible = IsVisible;
        ErrorCount = summary.ErrorCount;
        WarningCount = summary.WarningCount;
        CanRestartLanguageServer = summary.CanRestartLanguageServer;
        RaiseCommandStates();
        if (!wasVisible && ErrorCount > 0)
        {
            _cueSounds.PlayIfEnabled(_settings.Current, CueSound.ErrorsPillAppeared);
        }
    });

    private void OnLanguageIndexChanged(LanguageIndexStatusPayload? status) => _ = _dispatcher.InvokeAsync(() =>
    {
        if (_disposed) return;
        IncompleteIndex = Incomplete(status);
    });

    private void OnUsagesTurnedOff(bool off) => _ = _dispatcher.InvokeAsync(() =>
    {
        if (!_disposed) UsagesOff = off;
    });

    private static LanguageIndexStatusPayload? Incomplete(LanguageIndexStatusPayload? status) =>
        status is { UnloadedProjects.Count: > 0 } ? status : null;

    private static string LanguageName(string language) =>
        string.Equals(language, "csharp", StringComparison.OrdinalIgnoreCase) ? "C#" : language;

    private async Task PersistIncludeWarningsAsync(bool value)
    {
        try
        {
            await _settings.UpdateIfChangedAsync(settings =>
            {
                settings.IncludeWarningsInProblemsPill = value;
                return true;
            }, notify: false);
        }
        catch (Exception ex)
        {
            _log?.AppendLog($"[Problems] Could not save the Warns choice: {ex.Message}");
        }
    }

    private static string Plural(int count, string noun) => count == 1 ? $"1 {noun}" : $"{count} {noun}s";

    public void Dispose()
    {
        _disposed = true;
        _problems.ProblemsSummaryChanged -= OnProblemsSummaryChanged;
        _problems.LanguageIndexChanged -= OnLanguageIndexChanged;
        _problems.UsagesOffChanged -= OnUsagesTurnedOff;
    }
}
