using System;
using System.Threading.Tasks;
using System.Windows;
using WonderBuild.Presentation.Abstractions;

namespace WonderBuild.Brain.Wpf.Common;

public sealed class WpfClipboardService : IClipboardService
{
    private readonly IUiDispatcher _dispatcher;

    public WpfClipboardService(IUiDispatcher dispatcher)
    {
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
    }

    public Task SetTextAsync(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        return _dispatcher.InvokeAsync(() =>
        {
            try
            {
                Clipboard.SetText(text);
            }
            catch (Exception ex)
            {
                Serilog.Log.Warning(ex, "[Clipboard] Failed to write text to system clipboard.");
            }
        });
    }

    public Task<string> GetTextAsync()
    {
        return _dispatcher.InvokeAsync(() =>
        {
            try
            {
                return Clipboard.ContainsText() ? Clipboard.GetText() : string.Empty;
            }
            catch (Exception ex)
            {
                Serilog.Log.Warning(ex, "[Clipboard] Failed to read text from system clipboard.");
                return string.Empty;
            }
        });
    }
}
