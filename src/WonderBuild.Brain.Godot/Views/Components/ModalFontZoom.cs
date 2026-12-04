using System;
using System.Threading.Tasks;
using Godot;
using Serilog;
using WonderBuild.Brain.Godot.Themes;
using WonderBuild.Core.Configuration;
using WonderBuild.Presentation.Common;

namespace WonderBuild.Brain.Godot.Views.Components;

/// <summary>
/// Font zoom for a full-window dialog, as in the codex but with no on-screen controls: Ctrl + mouse wheel,
/// Ctrl + plus / minus, Ctrl + 0 to reset. Every control under the root gets its font size scaled from the size it had
/// before any zoom (kept on the control), so zooming again never compounds and rebuilt controls join in on the next
/// <see cref="Apply"/>. The scale is kept in the user settings (saved after a short pause).
/// </summary>
public sealed class ModalFontZoom : IDisposable
{
    private const double MinZoom = 0.70;
    private const double MaxZoom = 1.80;
    private const double ZoomStep = 0.10;
    private const int SaveDebounceMs = 300;

    private readonly Action<UserSettings, double> _write;
    private readonly DebouncedSave _save;

    public ModalFontZoom(string name, Func<UserSettings, double> read, Action<UserSettings, double> write)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(read);
        _write = write ?? throw new ArgumentNullException(nameof(write));
        _save = CreateSettingsSave(name);
        Scale = Math.Clamp(read(UserSettingsManager.Instance.Current), MinZoom, MaxZoom);
    }

    public double Scale { get; private set; }

    /// <summary>
    /// Handles a zoom key or Ctrl + wheel; true when the scale changed (then <see cref="Apply"/> the root again).
    /// The event is marked handled so the view behind the dialog does not zoom too.
    /// </summary>
    public bool TryHandle(InputEvent @event, Viewport viewport)
    {
        double? target = @event switch
        {
            InputEventKey { Pressed: true, CtrlPressed: true } key => ReadZoomKey(key) switch
            {
                ZoomKey.Out => Scale - ZoomStep,
                ZoomKey.In => Scale + ZoomStep,
                ZoomKey.Reset => 1.0,
                _ => null
            },
            InputEventMouseButton { Pressed: true, CtrlPressed: true } mb => mb.ButtonIndex switch
            {
                MouseButton.WheelUp => Scale + ZoomStep,
                MouseButton.WheelDown => Scale - ZoomStep,
                _ => null
            },
            _ => null
        };
        if (target == null) return false;

        viewport.SetInputAsHandled();
        double clamped = Math.Round(Math.Clamp(target.Value, MinZoom, MaxZoom), 2);
        if (Math.Abs(clamped - Scale) < 0.001) return false;

        Scale = clamped;
        _write(UserSettingsManager.Instance.Current, Scale);
        _save.Schedule();
        return true;
    }

    public enum ZoomKey
    {
        None,
        In,
        Out,
        Reset
    }

    /// <summary>
    /// Which zoom key a Ctrl key press is. The printed label, the layout keycode and the physical key are all checked:
    /// with Ctrl held, some keyboard layouts report a different keycode for the minus and plus keys.
    /// </summary>
    public static ZoomKey ReadZoomKey(InputEventKey key)
    {
        foreach (var k in new[] { key.KeyLabel, key.Keycode, key.PhysicalKeycode })
        {
            switch (k)
            {
                case Key.Minus or Key.KpSubtract: return ZoomKey.Out;
                case Key.Equal or Key.Plus or Key.KpAdd: return ZoomKey.In;
                case Key.Key0 or Key.Kp0: return ZoomKey.Reset;
            }
        }
        return ZoomKey.None;
    }

    /// <summary>Keeps <paramref name="node"/> and everything under it at its own size (a dialog's action buttons).</summary>
    public static void Exclude(Node node) => GodotFontSizes.ExcludeFromZoom(node);

    /// <summary>Sets every font size under <paramref name="root"/> to its unzoomed size times the scale.</summary>
    public void Apply(Node root) => GodotFontSizes.ApplyZoom(root, Scale);

    public Task FlushAsync() => _save.FlushAsync();

    public void Dispose() => _save.Dispose();

    public static DebouncedSave CreateSettingsSave(string viewName) => new(
        () =>
        {
            var manager = UserSettingsManager.Instance;
            return manager.SaveAsync(manager.Current, notify: false);
        },
        TimeSpan.FromMilliseconds(SaveDebounceMs),
        ex => Log.Warning(ex, "[{View}] Failed to save the zoom.", viewName));
}
