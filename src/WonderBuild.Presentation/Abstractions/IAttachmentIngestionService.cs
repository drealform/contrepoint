using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using WonderBuild.Core.Models;

namespace WonderBuild.Presentation.Abstractions;

public interface IAttachmentIngestionService
{
    public const int MaxAttachmentsCount = 5;
    public const long MaxSingleFileSizeBytes = 10 * 1024 * 1024; // 10 MB
    public const long MaxAggregateSizeBytes = 25 * 1024 * 1024;  // 25 MB

    Task<PromptAttachment?> IngestFromFilePathAsync(string filePath, CancellationToken ct = default);
    Task<IReadOnlyList<PromptAttachment>> IngestFromFilePathsAsync(IEnumerable<string> filePaths, CancellationToken ct = default);
    Task<PromptAttachment?> IngestFromBytesAsync(string fileName, string mimeType, ReadOnlyMemory<byte> data, CancellationToken ct = default);
    Task<PromptAttachment?> IngestFromClipboardAsync(CancellationToken ct = default);
    bool CanIngestFromClipboard();
}