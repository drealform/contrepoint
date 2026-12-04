using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Godot;
using WonderBuild.Core.Models;
using WonderBuild.Presentation.Abstractions;

namespace WonderBuild.Brain.Godot.Adapters;

/// <summary>
/// Platform clipboard attachment provider for Godot 4.7 using DisplayServer image buffer.
/// </summary>
public sealed class GodotClipboardAttachmentProvider : IClipboardAttachmentProvider
{
    private readonly IUiDispatcher _dispatcher;

    public GodotClipboardAttachmentProvider(IUiDispatcher dispatcher)
    {
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
    }

    public bool ContainsImage()
    {
        return DisplayServer.ClipboardHasImage();
    }

    public bool ContainsFileDropList() => false;

    public Task<PromptAttachment?> ReadImageAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        return _dispatcher.InvokeAsync(() =>
        {
            ct.ThrowIfCancellationRequested();
            if (!DisplayServer.ClipboardHasImage()) return null;

            var image = DisplayServer.ClipboardGetImage();
            if (image == null || image.IsEmpty()) return null;

            byte[] pngBytes = image.SavePngToBuffer();
            if (pngBytes == null || pngBytes.Length == 0) return null;

            string fileName = $"clipboard_image_{DateTime.Now:yyyyMMdd_HHmmss}.png";
            return PromptAttachment.FromBytes(fileName, "image/png", pngBytes);
        });
    }

    public Task<IReadOnlyList<string>> ReadFileDropListAsync(CancellationToken ct = default)
    {
        return Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());
    }
}
