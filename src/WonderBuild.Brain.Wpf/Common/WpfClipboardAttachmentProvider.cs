using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media.Imaging;
using WonderBuild.Core.Models;
using WonderBuild.Presentation.Abstractions;

namespace WonderBuild.Brain.Wpf.Common;

public sealed class WpfClipboardAttachmentProvider : IClipboardAttachmentProvider
{
    private readonly IUiDispatcher _dispatcher;

    public WpfClipboardAttachmentProvider(IUiDispatcher dispatcher)
    {
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
    }

    public bool ContainsImage()
    {
        return _dispatcher.Invoke(() =>
        {
            try { return Clipboard.ContainsImage(); }
            catch { return false; }
        });
    }

    public bool ContainsFileDropList()
    {
        return _dispatcher.Invoke(() =>
        {
            try { return Clipboard.ContainsFileDropList(); }
            catch { return false; }
        });
    }

    public Task<PromptAttachment?> ReadImageAsync(CancellationToken ct = default)
    {
        return _dispatcher.InvokeAsync(() =>
        {
            try
            {
                if (!Clipboard.ContainsImage()) return null;

                var bitmapSource = Clipboard.GetImage();
                if (bitmapSource == null) return null;

                byte[] pngBytes = EncodeToPng(bitmapSource);
                string fileName = $"clipboard_{DateTime.Now:yyyyMMdd_HHmmss}.png";

                return PromptAttachment.FromBytes(fileName, "image/png", pngBytes);
            }
            catch (Exception ex)
            {
                Serilog.Log.Warning(ex, "[WpfClipboard] Failed to extract image from system clipboard.");
                return null;
            }
        });
    }

    public Task<IReadOnlyList<string>> ReadFileDropListAsync(CancellationToken ct = default)
    {
        return _dispatcher.InvokeAsync<IReadOnlyList<string>>(() =>
        {
            try
            {
                if (!Clipboard.ContainsFileDropList()) return Array.Empty<string>();

                var dropList = Clipboard.GetFileDropList();
                var results = new List<string>(dropList.Count);
                foreach (var path in dropList)
                {
                    if (!string.IsNullOrWhiteSpace(path)) results.Add(path);
                }
                return results;
            }
            catch (Exception ex)
            {
                Serilog.Log.Warning(ex, "[WpfClipboard] Failed to extract file drop list from system clipboard.");
                return Array.Empty<string>();
            }
        });
    }

    public static byte[] EncodeToPng(BitmapSource source)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(source));

        using var ms = new MemoryStream();
        encoder.Save(ms);
        return ms.ToArray();
    }
}