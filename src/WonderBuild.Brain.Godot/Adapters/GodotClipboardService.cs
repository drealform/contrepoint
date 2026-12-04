using System;
using System.Threading.Tasks;
using Godot;
using Serilog;
using WonderBuild.Presentation.Abstractions;

namespace WonderBuild.Brain.Godot.Adapters;

/// <summary>
/// Platform clipboard adapter for Godot 4.7 using DisplayServer.
/// </summary>
public sealed class GodotClipboardService : IClipboardService
{
    private readonly IUiDispatcher _dispatcher;

    public GodotClipboardService(IUiDispatcher dispatcher)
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
                DisplayServer.ClipboardSet(text);
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "[GodotClipboard] Failed to write text to system clipboard.");
            }
        });
    }

    public Task<string> GetTextAsync()
    {
        return _dispatcher.InvokeAsync(() =>
        {
            try
            {
                return DisplayServer.ClipboardGet() ?? string.Empty;
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "[GodotClipboard] Failed to read text from system clipboard.");
                return string.Empty;
            }
        });
    }
}
