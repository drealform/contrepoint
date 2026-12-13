using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using WonderBuild.Core.Models;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.Services;
using WonderBuild.Presentation.Staging.Services;

namespace WonderBuild.Presentation.Tests;

internal sealed class ImmediateUiDispatcher : IUiDispatcher
{
    public void Invoke(Action action) => action();
    public T Invoke<T>(Func<T> callback) => callback();
    public Task InvokeAsync(Action action)
    {
        action();
        return Task.CompletedTask;
    }
    public Task<T> InvokeAsync<T>(Func<T> callback) => Task.FromResult(callback());
}

internal sealed class DummyClipboardService : IClipboardService
{
    public string? LastCopiedText { get; private set; }

    public Task SetTextAsync(string text)
    {
        LastCopiedText = text;
        return Task.CompletedTask;
    }

    public Task<string> GetTextAsync() => Task.FromResult(LastCopiedText ?? string.Empty);
}

internal sealed class DummyHostDockingService : IHostDockingService
{
    public bool FocusRequested { get; private set; }
    public bool CloseRequested { get; private set; }
    public bool HostFocused { get; private set; }

    public void RequestFocus() => FocusRequested = true;
    public void RequestClose() => CloseRequested = true;
    public void FocusHost() => HostFocused = true;

    /// <summary>Whether the editor was brought forward for a paste (Arm &amp; Locate), which may step the app aside.</summary>
    public bool HostFocusedForPaste { get; private set; }

    /// <summary>Whether the editor was brought forward to show code (Open in editor), which may step the app aside.</summary>
    public bool HostFocusedToShowCode { get; private set; }

    public Task FocusHostOrStepAsideAsync(string? activationToken, bool forPaste, CancellationToken ct = default)
    {
        if (forPaste) HostFocusedForPaste = true;
        else HostFocusedToShowCode = true;
        FocusHost();
        return Task.CompletedTask;
    }

    /// <summary>What the user answers the exit question with (an editor's close request).</summary>
    public bool ConfirmCloseAnswer { get; set; } = true;
    public int ConfirmCloseCount { get; private set; }
    /// <summary>When set, the exit question fails with it.</summary>
    public Exception? ConfirmCloseFailure { get; set; }
    /// <summary>Whether the app was brought forward before the exit question was asked.</summary>
    public bool FocusedBeforeConfirm { get; private set; }

    public Task<bool> ConfirmCloseAsync()
    {
        ConfirmCloseCount++;
        FocusedBeforeConfirm = FocusRequested;
        if (ConfirmCloseFailure != null) return Task.FromException<bool>(ConfirmCloseFailure);
        return Task.FromResult(ConfirmCloseAnswer);
    }
    public void SetHostWorkspace(string? workspaceName) { }
}

internal sealed class FakeConfirmationService : IUserConfirmationService
{
    public bool ResultToReturn { get; set; } = true;
    public int CallCount { get; private set; }

    public Task<bool> ConfirmAsync(string title, string message, CancellationToken ct = default)
    {
        CallCount++;
        return Task.FromResult(ResultToReturn);
    }

    public Task<int> ChooseAsync(string title, string message, IReadOnlyList<string> choices, CancellationToken ct = default) =>
        throw new InvalidOperationException($"Unexpected choice dialog '{title}': {message}");
}

internal sealed class TestDiagnosticsLogSink : IDiagnosticsLogSink
{
    public List<string> Messages { get; } = new();

    public void AppendLog(string message) => Messages.Add(message);
}

internal sealed class FakeMutationStagingDispatcher : IMutationStagingDispatcher
{
    public bool StageAndLocateResult { get; set; } = true;
    public bool DisarmResult { get; set; } = true;

    public MutationItemState? LastStagedItem { get; private set; }
    public Guid? LastStagedToken { get; private set; }
    public string? LastDisarmedMutationId { get; private set; }
    public Guid? LastDisarmedToken { get; private set; }
    public int StageAndLocateCallCount { get; private set; }
    public int DisarmCallCount { get; private set; }

    /// <summary>Why a failed locate found nothing (the editor's reason), sent with it.</summary>
    public string? LocateFailureReason { get; set; }

    /// <summary>Thrown by StageAndLocateAsync when set: the editor refused the locate (a "Conflict:" error).</summary>
    public string? LocateConflictReason { get; set; }

    /// <summary>The change baseline sent with the last locate or direct apply (selected as the real dispatcher does, by the item's path).</summary>
    public string? LastBaselineText { get; private set; }

    /// <summary>Runs while a locate is in the editor, with its arm token: where an editor event sent before the answer arrives.</summary>
    public Action<MutationItemState, Guid>? DuringStageAndLocate { get; set; }

    /// <summary>When set, each locate waits on it before answering (to hold locates open at once).</summary>
    public Func<Task>? StageAndLocateGate { get; set; }

    /// <summary>Whether the last locate was asked to bring the editor forward.</summary>
    public bool LastLocateBroughtEditorForward { get; private set; }

    /// <summary>The code a successful locate reports the change replaces (the editor's replacedText).</summary>
    public string? LocatedReplacedText { get; set; }

    /// <summary>What a read of the replaced code answers (Inspection Focus before Arm &amp; Locate); the items asked for.</summary>
    public string? ReadReplacedText { get; set; }
    public List<MutationItemState> ReadReplacedTextItems { get; } = new();

    public Task<string?> ReadReplacedTextAsync(MutationItemState item, CancellationToken ct = default)
    {
        ReadReplacedTextItems.Add(item);
        return Task.FromResult(ReadReplacedText);
    }

    public async Task<WonderBuild.Core.Ipc.LocateMutationResultPayload> StageAndLocateAsync(MutationItemState item, Guid armSessionToken, FileBaselineStore? baselines = null, CancellationToken ct = default, bool bringEditorForward = true)
    {
        StageAndLocateCallCount++;
        LastLocateBroughtEditorForward = bringEditorForward;
        LastStagedItem = item;
        LastStagedToken = armSessionToken;
        if (LocateConflictReason != null) throw new WonderBuild.Core.Ipc.MutationConflictException(LocateConflictReason);
        LastBaselineText = baselines?.SelectForSend(item.Id, item.FilePath, item.FilePath)?.Text;
        if (StageAndLocateGate != null) await StageAndLocateGate();
        DuringStageAndLocate?.Invoke(item, armSessionToken);
        return new WonderBuild.Core.Ipc.LocateMutationResultPayload(StageAndLocateResult, StageAndLocateResult ? LocatedReplacedText : null,
            StageAndLocateResult ? null : LocateFailureReason);
    }

    public bool DirectApplyResult { get; set; } = true;
    public string? DirectApplyFailureReason { get; set; }
    public string DirectApplyFailureStage { get; set; } = "AstIntegrity";
    public MutationItemState? LastDirectAppliedItem { get; private set; }
    public Guid? LastDirectAppliedToken { get; private set; }
    public int DirectApplyCallCount { get; private set; }

    /// <summary>What a successful direct apply returns as the file's next baseline.</summary>
    public string? NextBaselineText { get; set; }

    /// <summary>Runs while a direct apply is in the editor, with its arm token: where the editor's own status event arrives.</summary>
    public Action<MutationItemState, Guid>? DuringDirectApply { get; set; }

    public Task<WonderBuild.Core.Ipc.ApplyMutationResultPayload> DirectApplyAsync(MutationItemState item, Guid armSessionToken, FileBaselineStore? baselines = null, CancellationToken ct = default)
    {
        DirectApplyCallCount++;
        LastDirectAppliedItem = item;
        LastDirectAppliedToken = armSessionToken;
        LastBaselineText = baselines?.SelectForSend(item.Id, item.FilePath, item.FilePath)?.Text;
        DuringDirectApply?.Invoke(item, armSessionToken);
        return Task.FromResult(new WonderBuild.Core.Ipc.ApplyMutationResultPayload(
            Success: DirectApplyResult,
            WasReverted: !DirectApplyResult,
            FailureStage: DirectApplyResult ? null : DirectApplyFailureStage,
            Reason: DirectApplyFailureReason,
            NextBaselineText: DirectApplyResult ? NextBaselineText : null,
            ReplacedText: DirectApplyResult ? LocatedReplacedText : null));
    }

    /// <summary>Runs while a disarm is in the editor: where a sync from the staging graph can land.</summary>
    public Action? DuringDisarm { get; set; }

    public Task<bool> DisarmPeripheralAsync(string mutationId, Guid armSessionToken, CancellationToken ct = default)
    {
        DisarmCallCount++;
        LastDisarmedMutationId = mutationId;
        LastDisarmedToken = armSessionToken;
        DuringDisarm?.Invoke();
        return Task.FromResult(DisarmResult);
    }

    public bool PeekInEditorResult { get; set; } = true;
    public int PeekInEditorCallCount { get; private set; }
    public string? LastPeekedFilePath { get; private set; }
    public string? LastPeekedAnchor { get; private set; }
    public string? LastPeekedSymbol { get; private set; }
    public MutationAction? LastPeekedAction { get; private set; }

    public Task<bool> PeekInEditorAsync(
        string filePath,
        string? searchAnchor,
        string? targetSymbol,
        MutationAction action,
        CancellationToken ct = default)
    {
        PeekInEditorCallCount++;
        LastPeekedFilePath = filePath;
        LastPeekedAnchor = searchAnchor;
        LastPeekedSymbol = targetSymbol;
        LastPeekedAction = action;
        return Task.FromResult(PeekInEditorResult);
    }

    public bool ShowAppliedResult { get; set; } = true;
    public int ShowAppliedCallCount { get; private set; }
    public string? LastShownAppliedCode { get; private set; }
    public string? LastShownFilePath { get; private set; }

    public Task<bool> ShowAppliedInEditorAsync(
        string filePath,
        string? appliedCode,
        string? searchAnchor,
        string? targetSymbol,
        MutationAction action,
        CancellationToken ct = default)
    {
        ShowAppliedCallCount++;
        LastShownFilePath = filePath;
        LastShownAppliedCode = appliedCode;
        return Task.FromResult(ShowAppliedResult);
    }
}

internal sealed class DummySettingsDialogService : ISettingsDialogService
{
    public List<string?> OpenedTabs { get; } = new();

    public Task<bool?> ShowDialogAsync(string? startTab = null)
    {
        OpenedTabs.Add(startTab);
        return Task.FromResult<bool?>(true);
    }
}

internal sealed class DummyHydrationFilesDialogService : IHydrationFilesDialogService
{
    public IReadOnlyList<string>? LastShownFiles { get; private set; }
    public string? LastTitle { get; private set; }
    public string? LastSubtitle { get; private set; }
    public string? LastEmptyMessage { get; private set; }
    public int CallCount { get; private set; }

    public void ShowDialog(
        IReadOnlyList<string> files,
        string? title = null,
        string? headerTitle = null,
        string? subtitle = null,
        string? emptyMessage = null)
    {
        CallCount++;
        LastShownFiles = files;
        LastTitle = title;
        LastSubtitle = subtitle;
        LastEmptyMessage = emptyMessage;
    }
}

/// <summary>Answers the commit dialog with <see cref="Answer"/>, after letting the test edit the dialog.</summary>
/// <summary>Records the shown session manager; <see cref="OnShowAsync"/> drives it, then the dialog is closed.</summary>
internal sealed class FakeSessionManagerDialogService : ISessionManagerDialogService
{
    public WonderBuild.Presentation.ViewModels.Components.SessionManagerViewModel? LastDialog { get; private set; }

    public Func<WonderBuild.Presentation.ViewModels.Components.SessionManagerViewModel, Task>? OnShowAsync { get; set; }

    public async Task ShowAsync(WonderBuild.Presentation.ViewModels.Components.SessionManagerViewModel dialog, CancellationToken ct = default)
    {
        LastDialog = dialog;
        if (OnShowAsync != null) await OnShowAsync(dialog);
        dialog.NotifyClosed();
        await dialog.Closed;
    }
}

internal sealed class FakeCommitDialogService : ICommitDialogService
{
    public bool Answer { get; set; } = true;
    public Action<WonderBuild.Presentation.ViewModels.Components.CommitDialogViewModel>? OnShow { get; set; }
    public WonderBuild.Presentation.ViewModels.Components.CommitDialogViewModel? LastDialog { get; private set; }

    public Func<WonderBuild.Presentation.ViewModels.Components.CommitDialogViewModel, Task>? OnShowAsync { get; set; }

    public async Task<bool> ShowAsync(WonderBuild.Presentation.ViewModels.Components.CommitDialogViewModel dialog, CancellationToken ct = default)
    {
        LastDialog = dialog;
        OnShow?.Invoke(dialog);
        if (OnShowAsync != null) await OnShowAsync(dialog);
        return Answer;
    }
}

/// <summary>Keeps the prompt draft in memory, so a test container neither reads nor writes the settings file's draft.</summary>
internal sealed class InMemoryPromptDraftStore : IPromptDraftStore
{
    public string? Draft { get; set; }
    public int SaveCount { get; private set; }

    public string? Load() => Draft;

    public void Save(string? draft)
    {
        Draft = string.IsNullOrWhiteSpace(draft) ? null : draft;
        SaveCount++;
    }

    public Task FlushAsync() => Task.CompletedTask;
}
