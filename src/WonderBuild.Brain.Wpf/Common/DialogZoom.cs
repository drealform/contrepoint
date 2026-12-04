using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Serilog;
using WonderBuild.Core.Configuration;

namespace WonderBuild.Brain.Wpf.Common;

/// <summary>
/// Zoom for a full-window dialog, as in the codex but with no on-screen controls: Ctrl + mouse wheel,
/// Ctrl + plus / minus, Ctrl + 0 to reset. The dialog's content is scaled (a layout transform, so it reflows) and the
/// scale is kept in the user settings. While such a dialog is open the codex behind it leaves the keys alone.
/// </summary>
public sealed class DialogZoom
{
    private const double MinZoom = 0.70;
    private const double MaxZoom = 1.80;
    private const double ZoomStep = 0.10;
    private const int SaveDebounceMs = 300;

    private static readonly HashSet<DialogZoom> Open = new();

    private readonly FrameworkElement _dialog;
    private readonly ScaleTransform _scale = new(1.0, 1.0);
    private readonly ScaleTransform _unscale = new(1.0, 1.0);
    private readonly Func<UserSettings, double> _read;
    private readonly Action<UserSettings, double> _write;
    private readonly string _name;
    private Window? _window;
    private CancellationTokenSource? _saveCts;

    /// <summary>True while a zoomable dialog covers the window: the codex then does not zoom on the same keys.</summary>
    public static bool AnyOpen => Open.Count > 0;

    /// <param name="dialog">The dialog's backdrop: visible exactly while the dialog is open; takes the mouse wheel.</param>
    /// <param name="content">What is scaled: the card's content.</param>
    /// <param name="unscaled">Parts of the content that keep their size at any zoom (the action buttons).</param>
    public DialogZoom(string name, FrameworkElement dialog, FrameworkElement content,
        Func<UserSettings, double> read, Action<UserSettings, double> write, params FrameworkElement[] unscaled)
    {
        _name = name;
        _dialog = dialog;
        _read = read;
        _write = write;
        content.LayoutTransform = _scale;
        foreach (var element in unscaled) element.LayoutTransform = _unscale; // undoes the content's scale
        SetScale(read(UserSettingsManager.Instance.Current), persist: false);

        dialog.IsVisibleChanged += OnVisibleChanged;
        dialog.PreviewMouseWheel += OnPreviewMouseWheel;
        dialog.Unloaded += (_, _) => Detach();
    }

    private void OnVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_dialog.IsVisible)
        {
            Open.Add(this);
            SetScale(_read(UserSettingsManager.Instance.Current), persist: false); // the other UI may have changed it
            _window ??= Window.GetWindow(_dialog);
            if (_window != null)
            {
                _window.PreviewKeyDown -= OnWindowPreviewKeyDown;
                _window.PreviewKeyDown += OnWindowPreviewKeyDown;
            }
        }
        else
        {
            Detach();
        }
    }

    private void Detach()
    {
        Open.Remove(this);
        if (_window != null) _window.PreviewKeyDown -= OnWindowPreviewKeyDown;
        FlushSave();
    }

    private void OnWindowPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Handled || !_dialog.IsVisible || !Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) return;

        double? target = e.Key switch
        {
            Key.OemMinus or Key.Subtract => _scale.ScaleX - ZoomStep,
            Key.OemPlus or Key.Add => _scale.ScaleX + ZoomStep,
            Key.D0 or Key.NumPad0 => 1.0,
            _ => null
        };
        if (target == null) return;

        SetScale(target.Value, persist: true);
        e.Handled = true;
    }

    private void OnPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (!Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) return;
        SetScale(_scale.ScaleX + (e.Delta > 0 ? ZoomStep : -ZoomStep), persist: true);
        e.Handled = true;
    }

    private void SetScale(double scale, bool persist)
    {
        double clamped = Math.Round(Math.Clamp(scale, MinZoom, MaxZoom), 2);
        _scale.ScaleX = clamped;
        _scale.ScaleY = clamped;
        _unscale.ScaleX = 1.0 / clamped;
        _unscale.ScaleY = 1.0 / clamped;
        if (!persist) return;

        var current = UserSettingsManager.Instance.Current;
        if (Math.Abs(_read(current) - clamped) < 0.001) return;
        _write(current, clamped);
        ScheduleSave();
    }

    private void ScheduleSave()
    {
        CancelSave();
        _saveCts = new CancellationTokenSource();
        _ = SaveAsync(_saveCts.Token);
    }

    private async Task SaveAsync(CancellationToken token)
    {
        try
        {
            await Task.Delay(SaveDebounceMs, token).ConfigureAwait(false);
            var manager = UserSettingsManager.Instance;
            await manager.SaveAsync(manager.Current, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "[{Dialog}] Failed to save the zoom.", _name);
        }
    }

    private void FlushSave()
    {
        if (_saveCts == null) return;
        CancelSave();
        var manager = UserSettingsManager.Instance;
        _ = manager.SaveAsync(manager.Current).ContinueWith(
            t => Log.Warning(t.Exception, "[{Dialog}] Failed to save the zoom.", _name),
            TaskContinuationOptions.OnlyOnFaulted);
    }

    private void CancelSave()
    {
        if (_saveCts == null) return;
        _saveCts.Cancel();
        _saveCts.Dispose();
        _saveCts = null;
    }
}
