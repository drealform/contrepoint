using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using WonderBuild.Core.Models;

namespace WonderBuild.Presentation.Abstractions;

public interface IClipboardAttachmentProvider
{
    bool ContainsImage();
    bool ContainsFileDropList();
    Task<PromptAttachment?> ReadImageAsync(CancellationToken ct = default);
    Task<IReadOnlyList<string>> ReadFileDropListAsync(CancellationToken ct = default);
}

public sealed class NoOpClipboardAttachmentProvider : IClipboardAttachmentProvider
{
    public bool ContainsImage() => false;
    public bool ContainsFileDropList() => false;
    public Task<PromptAttachment?> ReadImageAsync(CancellationToken ct = default) => Task.FromResult<PromptAttachment?>(null);
    public Task<IReadOnlyList<string>> ReadFileDropListAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());
}