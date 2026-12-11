using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using WonderBuild.Core.Attributes;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.History;
using WonderBuild.Core.Models;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.Common;
using WonderBuild.Presentation.Common.Abstractions;

namespace WonderBuild.Presentation.ViewModels.Components;

[GenViewModel]
public sealed partial class PromptAttachmentTrayViewModel : ViewModelBase
{
    private readonly IAttachmentIngestionService? _ingestionService;
    private readonly IFileFolderPickerService? _filePicker;
    private readonly IDiagnosticsLogSink? _logSink;

    public event Action? AttachmentsChanged;

    public ObservableCollection<PromptAttachmentItemViewModel> Items { get; } = new();

    [GenProp]
    private bool _hasAttachments;

    [GenProp]
    private bool _passAttachmentsToDiscovery;

    [GenProp]
    private bool _passAttachmentsToCodeGen;

    public bool CanAttachFiles => _filePicker != null && _ingestionService != null && Items.Count < IAttachmentIngestionService.MaxAttachmentsCount;
    public bool CanPasteClipboard => _ingestionService != null && _ingestionService.CanIngestFromClipboard() && Items.Count < IAttachmentIngestionService.MaxAttachmentsCount;
    public bool CanClear => HasAttachments;

    public PromptAttachmentTrayViewModel(
        IUserSettingsSource settingsSource,
        IAttachmentIngestionService? ingestionService = null,
        IFileFolderPickerService? filePicker = null,
        IDiagnosticsLogSink? logSink = null)
    {
        _ingestionService = ingestionService;
        _filePicker = filePicker;
        _logSink = logSink;

        var settings = (settingsSource ?? throw new ArgumentNullException(nameof(settingsSource))).Current;
        _passAttachmentsToDiscovery = settings.DefaultPassAttachmentsToDiscovery;
        _passAttachmentsToCodeGen = settings.DefaultPassAttachmentsToCodeGen;
    }

    [GenCommand(nameof(CanAttachFiles), Name = "AttachFilesCommand")]
    public async Task AttachFilesAsync()
    {
        if (_filePicker == null || _ingestionService == null) return;

        try
        {
            var picked = await _filePicker.PickFileAsync(null, "Select File to Attach");
            if (!string.IsNullOrWhiteSpace(picked))
            {
                await AddFilesAsync(new[] { picked });
            }
        }
        catch (Exception ex)
        {
            _logSink?.AppendLog($"[{DateTime.Now:HH:mm:ss}] [ATTACH ERROR] {ex.Message}");
        }
    }

    [GenCommand(nameof(CanPasteClipboard), Name = "PasteClipboardAttachmentCommand")]
    public async Task PasteClipboardAttachmentAsync()
    {
        if (_ingestionService == null) return;

        try
        {
            var att = await _ingestionService.IngestFromClipboardAsync();
            if (att != null)
            {
                AddAttachment(att);
            }
        }
        catch (Exception ex)
        {
            _logSink?.AppendLog($"[{DateTime.Now:HH:mm:ss}] [CLIPBOARD ATTACH ERROR] {ex.Message}");
        }
    }

    [GenCommand(nameof(CanClear), Name = "ClearAttachmentsCommand")]
    public void ClearAttachments()
    {
        Items.Clear();
        SyncState();
    }

    public async Task AddFilesAsync(IEnumerable<string> filePaths)
    {
        if (_ingestionService == null || filePaths == null) return;

        try
        {
            var ingested = await _ingestionService.IngestFromFilePathsAsync(filePaths);
            foreach (var att in ingested)
            {
                AddAttachment(att);
            }
        }
        catch (Exception ex)
        {
            _logSink?.AppendLog($"[{DateTime.Now:HH:mm:ss}] [ATTACH ERROR] {ex.Message}");
        }
    }

    public void AddAttachment(PromptAttachment att)
    {
        ArgumentNullException.ThrowIfNull(att);
        if (!HasRoom()) return;

        Items.Add(new PromptAttachmentItemViewModel(att, RemoveAttachment));
        SyncState();
    }

    /// <summary>Puts back attachments taken by a send whose run never started; ones already in the tray are kept once.</summary>
    internal void PutBack(IReadOnlyList<PromptAttachmentItemViewModel> items)
    {
        bool added = false;
        foreach (var item in items)
        {
            if (Items.Contains(item)) continue;
            if (!HasRoom()) break;
            Items.Add(item);
            added = true;
        }
        if (added) SyncState();
    }

    internal void RestoreAttachments(Guid taskId, IReadOnlyList<TaskAttachmentRecord>? records, SessionHistoryService history)
    {
        ArgumentNullException.ThrowIfNull(history);
        Items.Clear();
        if (records != null)
        {
            foreach (var record in records)
            {
                if (!HasRoom()) break;
                Items.Add(new PromptAttachmentItemViewModel(record, ct => history.LoadTaskAttachmentAsync(taskId, record, ct), RemoveAttachment));
            }
        }
        SyncState();
    }

    private bool HasRoom()
    {
        if (Items.Count < IAttachmentIngestionService.MaxAttachmentsCount) return true;
        _logSink?.AppendLog($"[{DateTime.Now:HH:mm:ss}] [WARN] Maximum attachment limit ({IAttachmentIngestionService.MaxAttachmentsCount}) reached.");
        return false;
    }

    public void RemoveAttachment(PromptAttachmentItemViewModel item)
    {
        if (Items.Remove(item))
        {
            SyncState();
        }
    }

    /// <summary>
    /// Resolves the bitmask propagation flags based on user toggles.
    /// Planning (Phase 1) is always enabled as the core baseline.
    /// </summary>
    public AttachmentPhases ResolvePhases()
    {
        var phases = AttachmentPhases.Planning;
        if (PassAttachmentsToDiscovery) phases |= AttachmentPhases.Discovery;
        if (PassAttachmentsToCodeGen) phases |= AttachmentPhases.CodeGen;
        return phases;
    }

    internal static async Task<IReadOnlyList<PromptAttachment>> LoadAttachmentsAsync(
        IReadOnlyList<PromptAttachmentItemViewModel> items, CancellationToken ct)
    {
        if (items.Count == 0) return Array.Empty<PromptAttachment>();
        var attachments = new PromptAttachment[items.Count];
        for (int i = 0; i < attachments.Length; i++) attachments[i] = await items[i].LoadAsync(ct);
        ct.ThrowIfCancellationRequested();
        return attachments;
    }

    private void SyncState()
    {
        HasAttachments = Items.Count > 0;
        RaiseCommandStates();
        AttachmentsChanged?.Invoke();
    }
}
