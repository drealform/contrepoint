using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Godot;
using Microsoft.Extensions.DependencyInjection;
using Serilog;
using WonderBuild.Brain.Godot.Adapters;
using WonderBuild.Brain.Godot.Common;
using WonderBuild.Brain.Godot.Effects;
using WonderBuild.Brain.Godot.Themes;
using WonderBuild.Brain.Godot.Views.Components;
using WonderBuild.Core.Audio;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.Ipc;
using WonderBuild.Core.Logging;
using WonderBuild.Persistence.LiteDb;
using WonderBuild.Presentation;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.Common.Abstractions;
using WonderBuild.Presentation.Common.Interop;
using WonderBuild.Presentation.Services;
using WonderBuild.Presentation.Architecture;
using WonderBuild.Presentation.Staging;
using WonderBuild.Presentation.Staging.ViewModels.Components;
using WonderBuild.Presentation.Staging.ViewModels.Manuscript;
using WonderBuild.Presentation.ViewModels;
using WonderBuild.Presentation.ViewModels.Components;

namespace WonderBuild.Brain.Godot.Views;

/// <summary>
/// Window placement, display scale, close handling and file drops.
/// </summary>
public partial class BrainGodotRoot
{
    private void ConfigureWindowResizeAndReflow()
    {
        var window = GetWindow();
        window.ContentScaleSize = Vector2I.Zero;
        window.ContentScaleMode = Window.ContentScaleModeEnum.CanvasItems;
        window.GuiSnapControlsToPixels = true;
        window.Oversampling = true;
        ApplyDisplayScale(window, initial: true);
        // Only when it changes: setting it rewrites the window style (SWP_FRAMECHANGED) even when it is already
        // resizable, and that repaint took Godot's boot splash off the window ~0.1 s before the app could draw its copy.
        if (window.Unresizable) window.Unresizable = false;
        GetTree().AutoAcceptQuit = false;
        window.CloseRequested += OnCloseRequested;
    }

    private void RestoreWindowPlacement()
    {
        if (_closing || _lifetime.IsCancellationRequested) return;
        var window = GetWindow();
        if (window.IsEmbedded() || DisplayServer.GetName() != "Windows") return;

        var handle = (IntPtr)DisplayServer.WindowGetNativeHandle(DisplayServer.HandleType.WindowHandle, window.GetWindowId());
        _windowPlacement = WindowsWindowPlacement.Attach(
            handle,
            Path.Combine(UserSettingsManager.Instance.AppFolder, "window-placement-godot.json"),
            () => WindowsWindowFrame.SetMaximized(handle, maximized: true),
            saved => GodotWindowStartPlacement.Write(saved, _sessionBar.HasNativeFrame ? WindowsWindowFrame.GetFrameInsets(handle) : (0, 0)));
    }

    /// <summary>
    /// Scales the UI by the screen's display scaling (GodotDisplayScale), so sizes match WPF's on any monitor. At startup
    /// the project's window size (1024x800, in WPF units) is scaled too; on a DPI change the window keeps its size in UI
    /// units.
    /// </summary>
    // INVARIANT: window sizes are screen pixels and UI sizes are UI units; convert with _displayScale, never mix them.
    private void ApplyDisplayScale(Window window, bool initial)
    {
        float previous = _displayScale;
        _displayScale = GodotDisplayScale.For(window);
        GodotFonts.ConfigureForDisplayScale(_displayScale);
        window.ContentScaleFactor = _displayScale;
        var minimum = new Vector2I(
            (int)Math.Ceiling(MinimumWindowWidth * _displayScale),
            (int)Math.Ceiling(MinimumWindowHeight * _displayScale));
        Rect2I usable = DisplayServer.ScreenGetUsableRect(window.CurrentScreen);
        if (usable.Size.X > 0 && usable.Size.Y > 0)
        {
            minimum = new Vector2I(Math.Min(minimum.X, usable.Size.X), Math.Min(minimum.Y, usable.Size.Y));
        }
        window.MinSize = minimum;
        Log.Information("[BrainGodotRoot] Display scale {Scale} (screen DPI {Dpi}).", _displayScale, DisplayServer.ScreenGetDpi(window.CurrentScreen));

        if (initial && GodotWindowStartPlacement.OpenedFromSavedPlacement)
        {
            // Godot opened the window where it was last (GodotWindowStartPlacement): it stays there.
            if (GodotWindowStartPlacement.AppliesToThisRun) return;
            // That placement is the default profile's: another profile, a test or the self-test starts as before.
            if (window.Mode != Window.ModeEnum.Windowed) window.Mode = Window.ModeEnum.Windowed;
        }

        if (window.Mode != Window.ModeEnum.Windowed) return;
        Vector2I size = initial
            ? new Vector2I(
                (int)Math.Round(ProjectSettings.GetSetting("display/window/size/viewport_width").AsInt32() * _displayScale),
                (int)Math.Round(ProjectSettings.GetSetting("display/window/size/viewport_height").AsInt32() * _displayScale))
            : new Vector2I((int)Math.Round(window.Size.X * _displayScale / previous), (int)Math.Round(window.Size.Y * _displayScale / previous));
        if (size == window.Size) return;

        if (usable.Size.X > 0 && usable.Size.Y > 0)
        {
            size = new Vector2I(Math.Min(size.X, usable.Size.X), Math.Min(size.Y, usable.Size.Y));
        }

        window.Size = size;
        if (initial && usable.Size.X > 0 && usable.Size.Y > 0)
        {
            window.Position = usable.Position + (usable.Size - size) / 2;
        }
    }

    /// <summary>The window's close (caption button, Alt+F4): asks first when there is work to lose, as WPF does.</summary>
    private void OnCloseRequested() => CloseWindow(confirm: true);

    /// <summary>Hands closing the Brain: no question, as WPF's CloseFromPeripheral.</summary>
    private void CloseFromHost() => CloseWindow(confirm: false);

    /// <summary>
    /// Asks before exiting when there is work to lose (a running prompt, prompts or changes since startup); true when
    /// there is nothing to lose or the user chose Exit. The window's own close and the editor's close request both ask it.
    /// </summary>
    private Task<bool>? _exitQuestion;

    /// <summary>
    /// Asks whether to exit when there is work to lose. One question at a time: the window's close and the editor's
    /// close asking together share it, so a second dialog never replaces the first one's answer.
    /// </summary>
    private Task<bool> ConfirmExitAsync()
    {
        if (_exitQuestion is { IsCompleted: false } open) return open;
        // Exit was chosen and the window is closing: an editor's close request during the shutdown gets that answer,
        // not a second dialog. (Not just _closing: CloseWindow sets it before it asks.)
        if (_closing && _exitQuestion is { IsCompletedSuccessfully: true, Result: true } answered) return answered;
        _exitQuestion = AskExitAsync();
        return _exitQuestion;
    }

    private async Task<bool> AskExitAsync()
    {
        if (_viewModel?.ShouldConfirmClose() != true) return true;
        string message = _viewModel.IsGenerating
            ? "A prompt is currently being executed. Are you sure you want to cancel and exit Contrepoint?"
            : "Prompts or changes were made since startup. Are you sure you want to exit Contrepoint?";
        return await _promptDialog.ShowConfirmAsync(
            "Confirm Exit",
            message,
            _lifetime.Token,
            confirmText: "Exit",
            cancelText: "Cancel",
            isDestructive: true);
    }

    private async void CloseWindow(bool confirm)
    {
        if (_closing || _lifetime.IsCancellationRequested) return;
        _closing = true;
        var cancellationToken = _lifetime.Token;
        try
        {
            if (confirm && !await ConfirmExitAsync())
            {
                _closing = false;
                return;
            }

            await Task.WhenAll(
                _linearManuscriptView.FlushZoomAsync(),
                _focusSpotlightModal.FlushZoomAsync(),
                _planEditor?.FlushZoomAsync() ?? Task.CompletedTask);
            if (!cancellationToken.IsCancellationRequested)
            {
                _windowPlacement?.Save();
                QuitApp();
            }
        }
        catch (Exception ex)
        {
            _closing = false;
            _exitQuestion = null; // the next close asks again
            Log.Error(ex, "[BrainGodotRoot] Could not close the window.");
        }
    }

    private async void OnWindowFilesDropped(string[] files)
    {
        if (!_closing && _viewModel != null && files != null && files.Length > 0)
        {
            try
            {
                await _viewModel.AddAttachmentFilesAsync(files);
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "[BrainGodotRoot] Failed to ingest dropped files.");
            }
        }
    }

    public override void _ExitTree()
    {
        if (_launchOptionsInvalid)
        {
            // Nothing was built (TryReadLaunchOptions stopped _EnterTree and _Ready): only the lifetime to release.
            _lifetime.Dispose();
            base._ExitTree();
            return;
        }

        ShellInputGate.SetSource(null);
        DisposeAutomationAgent();
        _lifetime.Cancel();
        _stallWatchdog?.Dispose();
        _windowPlacement?.Dispose();
        TeardownAll();
        _fontSizes.Dispose();
        _checkBoxTheme.Dispose();
        _tooltipTheme.Dispose();
        _lifetime.Dispose();
        base._ExitTree();
    }

    /// <summary>Quits the app; every quit goes through here, the window's close included.</summary>
    private void QuitApp(int exitCode = 0) => GetTree().Quit(exitCode);
}
