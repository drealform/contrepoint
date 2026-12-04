using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using WonderBuild.Core.Attributes;
using WonderBuild.Presentation.Common;

namespace WonderBuild.Presentation.ViewModels.Components;

/// <summary>
/// The commit dialog: the files that will be committed, an editable message, and Suggest (one model call). The host
/// shows it and awaits <see cref="Result"/>: true for Commit, false for Cancel or a closed dialog.
/// </summary>
[GenViewModel]
public sealed partial class CommitDialogViewModel : ViewModelBase
{
    private readonly Func<CancellationToken, Task<string>>? _suggest;
    private readonly TaskCompletionSource<bool> _result = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly object _suggestLock = new();
    private CancellationTokenSource? _suggestCts;
    private bool _closed;

    public CommitDialogViewModel(
        string branch,
        IReadOnlyList<string> files,
        string defaultMessage,
        Func<CancellationToken, Task<string>>? suggest,
        string? suggestUnavailableReason)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(branch);
        Files = files ?? throw new ArgumentNullException(nameof(files));
        _suggest = suggest;
        _message = defaultMessage ?? string.Empty;
        HeaderText = $"Commit {files.Count} {(files.Count == 1 ? "file" : "files")} to {branch}";
        SuggestToolTip = suggest != null
            ? "Ask the prompt bar's model for a message from the task runs and the diff (one model call)"
            : suggestUnavailableReason ?? "No model is available.";
    }

    /// <summary>Raised when the dialog should close (after Commit or Cancel).</summary>
    public event Action? RequestClose;

    public string HeaderText { get; }

    /// <summary>One line per file: status letter and path.</summary>
    public IReadOnlyList<string> Files { get; }

    public string SuggestToolTip { get; }

    public bool CanSuggestAtAll => _suggest != null;

    public Task<bool> Result => _result.Task;

    [GenProp]
    [AlsoNotify(nameof(CanCommitNow))]
    private string _message;

    partial void OnMessageChanged(string value) => RaiseCommandStates();

    [GenProp]
    [AlsoNotify(nameof(CanCommitNow))]
    [AlsoNotify(nameof(CanSuggestNow))]
    private bool _isSuggesting;

    partial void OnIsSuggestingChanged(bool value) => RaiseCommandStates();

    [GenProp]
    private string _statusText = string.Empty;

    public bool CanCommitNow => !IsSuggesting && !string.IsNullOrWhiteSpace(Message);

    public bool CanSuggestNow => _suggest != null && !IsSuggesting;

    [GenCommand(nameof(CanSuggestNow), Name = "SuggestCommand")]
    private async Task SuggestAsync()
    {
        if (_suggest == null) return;

        CancellationTokenSource cts;
        lock (_suggestLock)
        {
            if (_closed || _suggestCts != null) return;
            cts = new CancellationTokenSource();
            _suggestCts = cts;
        }

        IsSuggesting = true;
        StatusText = "Asking the model for a message...";
        try
        {
            Message = await _suggest(cts.Token);
            StatusText = "Suggested by the model: edit it if needed.";
        }
        catch (OperationCanceledException)
        {
            StatusText = string.Empty;
        }
        catch (Exception error)
        {
            Serilog.Log.Warning(error, "[Commit] Suggesting a commit message failed.");
            StatusText = $"Suggestion failed. {error.Message}";
        }
        finally
        {
            lock (_suggestLock)
            {
                _suggestCts = null;
                cts.Dispose();
            }
            IsSuggesting = false;
        }
    }

    [GenCommand(nameof(CanCommitNow), Name = "CommitCommand")]
    private void Commit() => Close(true);

    [GenCommand(Name = "CancelCommand")]
    private void Cancel() => Close(false);

    /// <summary>The host calls this when the dialog is closed without a button.</summary>
    public void NotifyClosed() => Close(false);

    private void Close(bool commit)
    {
        if (commit && !CanCommitNow) return;
        lock (_suggestLock)
        {
            _closed = true;
            _suggestCts?.Cancel();
        }
        if (_result.TrySetResult(commit)) RequestClose?.Invoke();
    }
}
