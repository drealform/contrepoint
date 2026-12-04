using System;
using Godot;
using Serilog;
using WonderBuild.Presentation.Common.Abstractions;

namespace WonderBuild.Brain.Godot.Adapters;

/// <summary>Flashes the Brain's taskbar button through DisplayServer.WindowRequestAttention, on the main thread.</summary>
public sealed class GodotTaskbarAttention : ITaskbarAttention
{
    public void FlashIfUnfocused()
    {
        Callable.From(() =>
        {
            try
            {
                if (DisplayServer.WindowIsFocused()) return;
                DisplayServer.WindowRequestAttention();
            }
            catch (Exception ex)
            {
                Log.Debug(ex, "[TaskbarAttention] Failed to flash the taskbar button.");
            }
        }).CallDeferred();
    }
}
