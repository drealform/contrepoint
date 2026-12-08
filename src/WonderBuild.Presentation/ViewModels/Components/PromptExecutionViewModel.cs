using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using WonderBuild.Core.Attributes;
using WonderBuild.Core.History;
using WonderBuild.Core.Models;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.Common;
using WonderBuild.Presentation.Services;

namespace WonderBuild.Presentation.ViewModels.Components;

[GenViewModel]
public sealed partial class PromptExecutionViewModel : ViewModelBase, IDisposable
{
    private readonly PromptPipelineCoordinator _pipelineCoordinator;
    private readonly IPromptDraftStore? _draftStore;
    private readonly IMutationBranchSynthesisService? _synthesis;
    private readonly IUiDispatcher? _dispatcher;
    private readonly CancellationTokenSource _attachmentLoadingLifetime = new();
    private bool _isPromptDirty;
    private bool _isShowingSavedDraft;
    private bool _isPreparingAttachments;
    private bool _disposed;

    public PromptAttachmentTrayViewModel AttachmentTray { get; }
    public DiagnosticConsoleViewModel Diagnostics => _pipelineCoordinator.Diagnostics;
    public PromptPipelineCoordinator PipelineCoordinator => _pipelineCoordinator;

    public bool IsPromptDirty => _isPromptDirty;

    // --- Forwarded Events ---
    public event Action<TaskStartInfo>? TaskStarting
    {
        add => _pipelineCoordinator.TaskStarting += value;
        remove => _pipelineCoordinator.TaskStarting -= value;
    }

    public event Action<ChangeSet, string>? ChangeSetMaterialized
    {
        add => _pipelineCoordinator.ChangeSetMaterialized += value;
        remove => _pipelineCoordinator.ChangeSetMaterialized -= value;
    }

    public event Action<TaskGraphSnapshot>? GraphSnapshotUpdated
    {
        add => _pipelineCoordinator.GraphSnapshotUpdated += value;
        remove => _pipelineCoordinator.GraphSnapshotUpdated -= value;
    }

    public event Action<TaskCompletionInfo>? TaskFinished
    {
        add => _pipelineCoordinator.TaskFinished += value;
        remove => _pipelineCoordinator.TaskFinished -= value;
    }

    public event Action<string>? StatusUpdated
    {
        add => _pipelineCoordinator.StatusUpdated += value;
        remove => _pipelineCoordinator.StatusUpdated -= value;
    }

    /// <summary>Asks the shells to give the prompt box keyboard focus, caret at the end (Plan here / Task here).</summary>
    public event Action? PromptFocusRequested;

    /// <summary>Raises <see cref="PromptFocusRequested"/>.</summary>
    public void RequestPromptFocus() => PromptFocusRequested?.Invoke();

    [GenProp]
    [AlsoNotify(nameof(CanSendPrompt))]
    private string _userPrompt = string.Empty;

    partial void OnUserPromptChanged(string value)
    {
        _isPromptDirty = true;
        if (!_isShowingSavedDraft) _draftStore?.Save(value);
        RaiseCommandStates();
    }

    public Guid? CurrentTaskId => _pipelineCoordinator.CurrentTaskId;
    public bool HasExecutedPrompt => _pipelineCoordinator.HasExecutedPrompt;

    public string AgentResponse
    {
        get => _pipelineCoordinator.AgentResponse;
        set => _pipelineCoordinator.AgentResponse = value;
    }

    public bool IsGenerating => _pipelineCoordinator.IsGenerating;

    /// <summary>Code is being generated outside a prompt run: Retry Synthesis, Retry Failed or Load All Unloaded on a change set.</summary>
    public bool IsSynthesisBusy => _synthesis?.IsBusy == true;

    /// <summary>The prompt bar's working spinner: a prompt run, or code generated again for a change set.</summary>
    public bool IsWorking => IsGenerating || IsSynthesisBusy;

    /// <summary>The run's phase; "Coding" while only a change set's code is generated again.</summary>
    public string ActivePhaseLabel => _pipelineCoordinator.ActivePhaseLabel is { Length: > 0 } label
        ? label
        : IsSynthesisBusy ? PromptPhaseLabels.Coding : string.Empty;
    public bool HasHydrationFiles => _pipelineCoordinator.HasHydrationFiles;
    public IReadOnlyList<string> HydrationFiles => _pipelineCoordinator.HydrationFiles;
    public string HydrationFilesButtonText => _pipelineCoordinator.HydrationFilesButtonText;

    // Forwarded Attachment Tray Properties & Commands for View compatibility
    public ObservableCollection<PromptAttachmentItemViewModel> Attachments => AttachmentTray.Items;
    public bool HasAttachments => AttachmentTray.HasAttachments;

    public bool PassAttachmentsToDiscovery
    {
        get => AttachmentTray.PassAttachmentsToDiscovery;
        set => AttachmentTray.PassAttachmentsToDiscovery = value;
    }

    public bool PassAttachmentsToCodeGen
    {
        get => AttachmentTray.PassAttachmentsToCodeGen;
        set => AttachmentTray.PassAttachmentsToCodeGen = value;
    }

    public ICommand AttachFilesCommand => AttachmentTray.AttachFilesCommand;
    public ICommand PasteClipboardAttachmentCommand => AttachmentTray.PasteClipboardAttachmentCommand;
    public ICommand ClearAttachmentsCommand => AttachmentTray.ClearAttachmentsCommand;

    public bool CanSendPrompt => CanConfigurePrompt && (!string.IsNullOrWhiteSpace(UserPrompt) || HasAttachments);
    public bool CanConfigurePrompt => !_disposed && !IsGenerating && !_isPreparingAttachments
        && !_pipelineCoordinator.IsWaitingForSessionSwitch;

    /// <summary>Stop (and Esc) applies to a running run and to one still waiting for a session switch.</summary>
    public bool CanCancelGeneration => IsGenerating || _pipelineCoordinator.IsWaitingForSessionSwitch;

    /// <param name="draftStore">Keeps the unsent prompt across restarts; null keeps none.</param>
    /// <param name="synthesis">Shows the working spinner while a change set's code is generated again; null shows prompt runs only.</param>
    public PromptExecutionViewModel(
        PromptPipelineCoordinator pipelineCoordinator,
        PromptAttachmentTrayViewModel attachmentTray,
        IPromptDraftStore? draftStore = null,
        IMutationBranchSynthesisService? synthesis = null,
        IUiDispatcher? dispatcher = null)
    {
        _pipelineCoordinator = pipelineCoordinator ?? throw new ArgumentNullException(nameof(pipelineCoordinator));
        AttachmentTray = attachmentTray ?? throw new ArgumentNullException(nameof(attachmentTray));
        _draftStore = draftStore;
        _synthesis = synthesis;
        _dispatcher = dispatcher;
        ShowSavedDraft();
        if (_synthesis != null) _synthesis.BusyChanged += OnSynthesisBusyChanged;

        _pipelineCoordinator.PropertyChanged += (s, e) =>
        {
            if (e.PropertyName is nameof(PromptPipelineCoordinator.IsGenerating) or nameof(PromptPipelineCoordinator.IsWaitingForSessionSwitch))
            {
                OnPropertyChanged(nameof(IsGenerating));
                OnPropertyChanged(nameof(IsWorking));
                OnPropertyChanged(nameof(CanCancelGeneration));
                OnPropertyChanged(nameof(CanConfigurePrompt));
                OnPropertyChanged(nameof(CanSendPrompt));
                RaiseCommandStates();
            }
            else if (e.PropertyName is nameof(PromptPipelineCoordinator.ActivePhaseLabel))
            {
                OnPropertyChanged(nameof(ActivePhaseLabel));
            }
            else if (e.PropertyName is nameof(PromptPipelineCoordinator.AgentResponse))
            {
                OnPropertyChanged(nameof(AgentResponse));
            }
            else if (e.PropertyName is nameof(PromptPipelineCoordinator.HasHydrationFiles))
            {
                OnPropertyChanged(nameof(HasHydrationFiles));
            }
            else if (e.PropertyName is nameof(PromptPipelineCoordinator.HydrationFiles))
            {
                OnPropertyChanged(nameof(HydrationFiles));
            }
            else if (e.PropertyName is nameof(PromptPipelineCoordinator.HydrationFilesButtonText))
            {
                OnPropertyChanged(nameof(HydrationFilesButtonText));
            }
        };

        AttachmentTray.AttachmentsChanged += ()
        => {
            OnPropertyChanged(nameof(HasAttachments));
            OnPropertyChanged(nameof(CanSendPrompt));
            RaiseCommandStates();
        };
    }

    /// <summary>
    /// The prompt typed and not sent before the last close, shown as typed text (dirty), so the restored task's prompt
    /// does not replace it.
    /// </summary>
    private void ShowSavedDraft()
    {
        if (_draftStore?.Load() is not { Length: > 0 } draft) return;

        _isShowingSavedDraft = true;
        try
        {
            UserPrompt = draft;
        }
        finally
        {
            _isShowingSavedDraft = false;
        }
    }

    public void SetUserPromptFromHistory(string prompt)
    {
        if (!_isPromptDirty || string.IsNullOrWhiteSpace(UserPrompt))
        {
            UserPrompt = prompt ?? string.Empty;
            _isPromptDirty = false;
            _draftStore?.Save(null); // a task's own prompt, not a draft
        }
    }

    [GenCommand(nameof(CanSendPrompt))]
    public Task ExecuteSendPromptAsync() => _disposed ? Task.CompletedTask : SendPromptAsync(_attachmentLoadingLifetime.Token);

    private async Task SendPromptAsync(CancellationToken ct)
    {
        if (!CanSendPrompt) return;

        var promptText = UserPrompt;
        var items = AttachmentTray.Items.ToArray();
        var phases = AttachmentTray.ResolvePhases();
        var load = PromptAttachmentTrayViewModel.LoadAttachmentsAsync(items, ct);
        bool pending = !load.IsCompleted;
        if (pending) SetPreparingAttachments(true);
        IReadOnlyList<PromptAttachment> attachments;
        try
        {
            attachments = await load;
            ct.ThrowIfCancellationRequested();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return;
        }
        finally
        {
            if (pending && !ct.IsCancellationRequested) SetPreparingAttachments(false);
        }

        if (IsGenerating || UserPrompt != promptText || !AttachmentTray.Items.SequenceEqual(items)) return;
        if (items.Length > 0) AttachmentTray.ClearAttachments();
        _isPromptDirty = false;
        _draftStore?.Save(null);

        if (!await _pipelineCoordinator.ExecuteAsync(promptText, attachments, phases))
        {
            GiveBackUnsentPrompt(promptText, items);
        }
    }

    /// <summary>
    /// A sent prompt whose run never started (refused or stopped while a session switch ran) gets back what sending
    /// cleared: its attachments, and its draft for the next start. The text never left the box. Skipped when the prompt
    /// was changed meanwhile.
    /// </summary>
    private void GiveBackUnsentPrompt(string promptText, IReadOnlyList<PromptAttachmentItemViewModel> items)
    {
        if (_disposed || UserPrompt != promptText) return;
        _isPromptDirty = true;
        _draftStore?.Save(promptText);
        AttachmentTray.PutBack(items);
    }

    private void SetPreparingAttachments(bool preparing)
    {
        _isPreparingAttachments = preparing;
        OnPropertyChanged(nameof(CanSendPrompt));
        OnPropertyChanged(nameof(CanConfigurePrompt));
        RaiseCommandStates();
    }

    [GenCommand(nameof(CanCancelGeneration), Name = "CancelGenerationCommand")]
    public void CancelGeneration()
    {
        _pipelineCoordinator.Cancel();
    }

    public Task AddAttachmentFilesAsync(IEnumerable<string> filePaths)
    {
        return AttachmentTray.AddFilesAsync(filePaths);
    }

    public void AddAttachment(PromptAttachment attachment)
    {
        AttachmentTray.AddAttachment(attachment);
    }

    public Task PasteClipboardAttachmentAsync()
    {
        return AttachmentTray.PasteClipboardAttachmentAsync();
    }

    /// <summary>Raised from the thread that started or finished the generation: the change is shown on the UI thread.</summary>
    private void OnSynthesisBusyChanged()
    {
        void Notify()
        {
            OnPropertyChanged(nameof(IsWorking));
            OnPropertyChanged(nameof(ActivePhaseLabel));
        }
        if (_dispatcher != null) _dispatcher.Invoke(Notify);
        else Notify();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_synthesis != null) _synthesis.BusyChanged -= OnSynthesisBusyChanged;
        _attachmentLoadingLifetime.Cancel();
        _attachmentLoadingLifetime.Dispose();
        _pipelineCoordinator.Dispose();
    }
}
