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
/// and appends them below the prompt text (Ctrl+Shift+E).
/// </summary>
[GenViewModel]
public sealed partial class ProblemsPillViewModel : ViewModelBase, IDisposable
{
    public const string ShortcutText = "Ctrl+Shift+E";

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

    public ProblemsPillViewModel(
        IWorkspaceProblemsSource problems,
        PromptExecutionViewModel promptExecution,
        IUiDispatcher dispatcher,
        IUserConfirmationService confirmation,
        ProblemsPromptTracker tracker,
        IDiagnosticsLogSink? log = null,
        ICueSoundPlayer? cueSounds = null)
    {
        _tracker = tracker ?? throw new ArgumentNullException(nameof(tracker));
        _problems = problems ?? throw new ArgumentNullException(nameof(problems));
        _promptExecution = promptExecution ?? throw new ArgumentNullException(nameof(promptExecution));
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _confirmation = confirmation ?? throw new ArgumentNullException(nameof(confirmation));
        _log = log;
        _cueSounds = cueSounds;
        _includeWarnings = UserSettingsManager.Instance.Current.IncludeWarningsInProblemsPill;
        _problems.ProblemsSummaryChanged += OnProblemsSummaryChanged;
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
        RaiseCommandStates();
        if (!wasVisible && ErrorCount > 0)
        {
            _cueSounds.PlayIfEnabled(CueSound.ErrorsPillAppeared);
        }
    });

    private async Task PersistIncludeWarningsAsync(bool value)
    {
        try
        {
            await UserSettingsManager.Instance.UpdateIfChangedAsync(settings =>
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
    }
}
