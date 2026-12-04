using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using WonderBuild.Core.Attributes;
using WonderBuild.Core.History;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Models;
using WonderBuild.Presentation.Common;

namespace WonderBuild.Presentation.ViewModels.Components;

[GenViewModel]
public sealed partial class PromptAttachmentItemViewModel : ViewModelBase
{
    private readonly Func<CancellationToken, Task<PromptAttachment>> _loadAttachment;

    public string FileName { get; }
    public string MimeType { get; }
    public AttachmentKind Kind { get; }
    public long ByteLength { get; }

    public bool IsImage => Kind == AttachmentKind.Image;
    public bool IsTextFile => Kind == AttachmentKind.TextFile;
    public bool IsBinaryDocument => Kind == AttachmentKind.BinaryDocument;

    public int EstimatedTokens { get; }
    public string TokenBadge { get; }
    public string FileSizeDisplay { get; }
    public string KindIconData { get; }

    public ICommand RemoveCommand { get; }

    public PromptAttachmentItemViewModel(
        PromptAttachment attachment,
        Action<PromptAttachmentItemViewModel>? onRemove = null)
        : this((attachment ?? throw new ArgumentNullException(nameof(attachment))).FileName,
            attachment.MimeType, attachment.Kind, attachment.ByteLength, TokenEstimator.EstimateTokens(attachment),
            _ => Task.FromResult(attachment), onRemove)
    {
    }

    internal PromptAttachmentItemViewModel(
        TaskAttachmentRecord record,
        Func<CancellationToken, Task<PromptAttachment>> loadAttachment,
        Action<PromptAttachmentItemViewModel> onRemove)
        : this((record ?? throw new ArgumentNullException(nameof(record))).FileName,
            record.MimeType, record.Kind, record.FileSizeBytes, record.EstimatedTokens, loadAttachment, onRemove)
    {
    }

    private PromptAttachmentItemViewModel(
        string fileName, string mimeType, AttachmentKind kind, long byteLength, int estimatedTokens,
        Func<CancellationToken, Task<PromptAttachment>> loadAttachment, Action<PromptAttachmentItemViewModel>? onRemove)
    {
        _loadAttachment = loadAttachment ?? throw new ArgumentNullException(nameof(loadAttachment));
        FileName = fileName;
        MimeType = mimeType;
        Kind = kind;
        ByteLength = byteLength;
        EstimatedTokens = estimatedTokens;
        TokenBadge = FormatTokenBadge(EstimatedTokens);
        FileSizeDisplay = FormatFileSize(ByteLength);
        KindIconData = ResolveKindIconData(Kind);

        RemoveCommand = new RelayCommand(() => onRemove?.Invoke(this));
    }

    public Task<PromptAttachment> LoadAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return _loadAttachment(ct);
    }

    private static string FormatTokenBadge(int tokens)
    {
        if (tokens >= 1000)
        {
            return $"~{tokens / 1000.0:0.#}k tok";
        }
        return $"~{tokens} tok";
    }

    private static string FormatFileSize(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024 * 1024) return $"{bytes / 1024.0:0.#} KB";
        return $"{bytes / (1024.0 * 1024.0):0.##} MB";
    }

    private static string ResolveKindIconData(AttachmentKind kind) => kind switch
    {
        AttachmentKind.Image => LineIcons.Easel,
        AttachmentKind.TextFile => LineIcons.Folio,
        _ => LineIcons.Scroll
    };
}
