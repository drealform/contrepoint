using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Serilog;
using WonderBuild.Core.Models;
using WonderBuild.Presentation.Abstractions;

namespace WonderBuild.Presentation.Services;

public sealed class AttachmentIngestionService : IAttachmentIngestionService
{
    private readonly IClipboardAttachmentProvider _clipboardAttachmentProvider;

    public AttachmentIngestionService(IClipboardAttachmentProvider clipboardAttachmentProvider)
    {
        _clipboardAttachmentProvider = clipboardAttachmentProvider ?? throw new ArgumentNullException(nameof(clipboardAttachmentProvider));
    }

    public async Task<PromptAttachment?> IngestFromFilePathAsync(string filePath, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            Log.Warning("[Attachment] File path not found or empty: '{Path}'", filePath);
            return null;
        }

        var fileInfo = new FileInfo(filePath);
        if (fileInfo.Length > IAttachmentIngestionService.MaxSingleFileSizeBytes)
        {
            throw new InvalidOperationException(
                $"File '{fileInfo.Name}' exceeds the maximum allowed size of {IAttachmentIngestionService.MaxSingleFileSizeBytes / (1024 * 1024)} MB.");
        }

        byte[] bytes = await File.ReadAllBytesAsync(filePath, ct);
        string mimeType = MimeTypeDetector.Detect(fileInfo.Name, bytes.AsSpan(0, Math.Min(bytes.Length, 16)));

        return PromptAttachment.FromBytes(fileInfo.Name, mimeType, bytes);
    }

    public async Task<IReadOnlyList<PromptAttachment>> IngestFromFilePathsAsync(IEnumerable<string> filePaths, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(filePaths);

        var results = new List<PromptAttachment>();
        long totalBytes = 0;

        foreach (var path in filePaths)
        {
            if (results.Count >= IAttachmentIngestionService.MaxAttachmentsCount)
            {
                Log.Warning("[Attachment] Maximum attachment limit reached ({Limit}). Omitting subsequent files.",
                    IAttachmentIngestionService.MaxAttachmentsCount);
                break;
            }

            var att = await IngestFromFilePathAsync(path, ct);
            if (att != null)
            {
                if (totalBytes + att.ByteLength > IAttachmentIngestionService.MaxAggregateSizeBytes)
                {
                    throw new InvalidOperationException(
                        $"Adding '{att.FileName}' would exceed the aggregate attachments budget of {IAttachmentIngestionService.MaxAggregateSizeBytes / (1024 * 1024)} MB.");
                }

                results.Add(att);
                totalBytes += att.ByteLength;
            }
        }

        return results;
    }

    public Task<PromptAttachment?> IngestFromBytesAsync(
        string fileName,
        string mimeType,
        ReadOnlyMemory<byte> data,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
        ArgumentException.ThrowIfNullOrWhiteSpace(mimeType);

        if (data.Length > IAttachmentIngestionService.MaxSingleFileSizeBytes)
        {
            throw new InvalidOperationException(
                $"Attachment '{fileName}' exceeds the maximum allowed size of {IAttachmentIngestionService.MaxSingleFileSizeBytes / (1024 * 1024)} MB.");
        }

        var att = PromptAttachment.FromBytes(fileName, mimeType, data);
        return Task.FromResult<PromptAttachment?>(att);
    }

    public Task<PromptAttachment?> IngestFromClipboardAsync(CancellationToken ct = default)
    {
        return _clipboardAttachmentProvider.ReadImageAsync(ct);
    }

    public bool CanIngestFromClipboard()
    {
        return _clipboardAttachmentProvider.ContainsImage() || _clipboardAttachmentProvider.ContainsFileDropList();
    }
}