using System;
using System.Collections.Generic;
using Godot;
using WonderBuild.Brain.Godot.Adapters;
using WonderBuild.Brain.Godot.Effects;
using WonderBuild.Brain.Godot.Themes;

namespace WonderBuild.Brain.Godot.Views.Components;

/// <summary>
/// Replaces the native OS title bar with WPF-matching caption controls (minimize, maximize/restore, close),
/// title-bar drag / double-click / drag-to-restore, and borderless edge/corner resize grips.
/// </summary>
public partial class SessionWindowControlsNode : HBoxContainer
{
    private const float DragThreshold = 4.0f;
    private static readonly Color CloseHoverBg = GodotStyleFactory.ParseHex("#E81123");
    private static readonly Color CloseHoverBorder = GodotStyleFactory.ParseHex("#FF4353");
    private static readonly Color ClosePressedBg = GodotStyleFactory.ParseHex("#BF101D");

    [Export] private Control _dragArea = null!;
    [Export] private Button _minimize = null!;
    [Export] private Button _maximizeRestore = null!;
    [Export] private Button _close = null!;

    private readonly List<Action> _teardowns = new();
    private Window? _window;
    private IntPtr _nativeFrameHandle;
    private CanvasLayer? _resizeLayer;
    private WindowResizeGrip? _resizeGrip;
    private WindowCaptionGlyph _minimizeGlyph = null!;
    private WindowCaptionGlyph _maximizeGlyph = null!;
    private WindowCaptionGlyph _closeGlyph = null!;
    private bool _dragPending;
    private Vector2 _dragStartPos;
    private bool _chromeEnabled;
    private bool _frameInstalled;

    public override void _Ready()
    {
        ArgumentNullException.ThrowIfNull(_dragArea);
        ArgumentNullException.ThrowIfNull(_minimize);
        ArgumentNullException.ThrowIfNull(_maximizeRestore);
        ArgumentNullException.ThrowIfNull(_close);

        _minimizeGlyph = AttachGlyph(_minimize, WindowCaptionGlyphKind.Minimize, isClose: false);
        _maximizeGlyph = AttachGlyph(_maximizeRestore, WindowCaptionGlyphKind.Maximize, isClose: false);
        _closeGlyph = AttachGlyph(_close, WindowCaptionGlyphKind.Close, isClose: true);

        ApplyTheme();
        CallDeferred(nameof(EnableChrome));
    }

    public void ApplyTheme()
    {
        if (_minimize == null || _maximizeRestore == null || _close == null) return;

        GodotStyleFactory.ApplyWpfButton(_minimize, WpfButtonKind.Secondary, padX: 0, padY: 0, cornerRadius: 4);
        GodotStyleFactory.ApplyWpfButton(_maximizeRestore, WpfButtonKind.Secondary, padX: 0, padY: 0, cornerRadius: 4);
        ApplyCloseButtonTheme();

        RefreshGlyphColors();
    }

    private void EnableChrome()
    {
        if (_chromeEnabled || !IsInsideTree()) return;
        _chromeEnabled = true;

        var window = GetWindow();
        string backend = DisplayServer.GetName();
        if (window.IsEmbedded() || backend is not ("Windows" or "X11" or "Wayland")) return;

        _window = window;

        _minimize.Pressed += Minimize;
        _maximizeRestore.Pressed += ToggleMaximize;
        _close.Pressed += RequestClose;
        _dragArea.GuiInput += OnDragAreaInput;
        window.SizeChanged += RefreshMode;
        window.FocusEntered += RefreshMode;
        window.FocusExited += CancelPendingDrag;

        _teardowns.Add(GodotVfxHelper.AttachButtonJuice(_minimize));
        _teardowns.Add(GodotVfxHelper.AttachButtonJuice(_maximizeRestore));
        _teardowns.Add(GodotVfxHelper.AttachButtonJuice(_close));

        Show();
        RefreshMode();
    }

    /// <summary>
    /// Installs the window's frame: on Windows the native one (rounded corners, outline, shadow, snapping), elsewhere the
    /// resize grips. The app calls it once its startup splash is about to fade (BrainGodotRoot), not at startup: Godot
    /// shows its splash in a plain borderless window, and the frame changing that window's edge under the logo showed.
    /// </summary>
    /// <summary>The Windows native frame is on (its invisible borders are part of the window's bounds).</summary>
    public bool HasNativeFrame => _nativeFrameHandle != IntPtr.Zero;

    public void InstallWindowFrame()
    {
        EnableChrome(); // normally done already, deferred from _Ready
        if (_frameInstalled || _window is not { } window) return;
        _frameInstalled = true;
        string backend = DisplayServer.GetName();

        var clientSize = window.Size;
        window.Borderless = true;
        if (backend == "Windows" && window.Mode == Window.ModeEnum.Windowed)
            window.Size = clientSize;
        if (backend == "Windows")
        {
            var handle = (IntPtr)DisplayServer.WindowGetNativeHandle(DisplayServer.HandleType.WindowHandle, window.GetWindowId());
            if (WindowsWindowFrame.Apply(handle)) _nativeFrameHandle = handle;
        }

        if (_nativeFrameHandle == IntPtr.Zero)
        {
            _resizeGrip = new WindowResizeGrip { Name = "WindowResizeGrip", MouseFilter = MouseFilterEnum.Stop };
            _resizeLayer = new CanvasLayer { Layer = 10, Name = "WindowResizeLayer" };
            AddChild(_resizeLayer);
            _resizeLayer.AddChild(_resizeGrip);
            _resizeGrip.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        }

        Show();
        RefreshMode();
    }

    public override void _ExitTree()
    {
        for (int i = 0; i < _teardowns.Count; i++)
        {
            _teardowns[i].Invoke();
        }
        _teardowns.Clear();

        if (_window is { } window)
        {
            _minimize.Pressed -= Minimize;
            _maximizeRestore.Pressed -= ToggleMaximize;
            _close.Pressed -= RequestClose;
            _dragArea.GuiInput -= OnDragAreaInput;
            window.SizeChanged -= RefreshMode;
            window.FocusEntered -= RefreshMode;
            window.FocusExited -= CancelPendingDrag;
            // INVARIANT: the frame is not restored here: this runs as the Brain quits, and restoring it showed the
            // Windows title bar and border for a moment before the window closed.
            _window = null;
            _nativeFrameHandle = IntPtr.Zero;
        }
    }

    private WindowCaptionGlyph AttachGlyph(Button button, WindowCaptionGlyphKind kind, bool isClose)
    {
        button.Text = string.Empty;
        button.Flat = false;
        button.FocusMode = FocusModeEnum.None;

        var glyph = new WindowCaptionGlyph { Name = "Glyph", Kind = kind };
        button.AddChild(glyph);

        void SyncColor() => glyph.GlyphColor = ResolveGlyphColor(button, isClose);
        button.MouseEntered += SyncColor;
        button.MouseExited += SyncColor;
        button.ButtonDown += SyncColor;
        button.ButtonUp += SyncColor;
        _teardowns.Add(() =>
        {
            if (IsInstanceValid(button))
            {
                button.MouseEntered -= SyncColor;
                button.MouseExited -= SyncColor;
                button.ButtonDown -= SyncColor;
                button.ButtonUp -= SyncColor;
            }
        });

        return glyph;
    }

    private void ApplyCloseButtonTheme()
    {
        var normal = GodotStyleFactory.CreateBox(WpfColors.SecondaryButtonBackground, WpfColors.BorderMuted, cornerRadius: 4, padX: 0, padY: 0);
        var hover = GodotStyleFactory.CreateBox(CloseHoverBg, CloseHoverBorder, cornerRadius: 4, padX: 0, padY: 0);
        var pressed = GodotStyleFactory.CreateBox(ClosePressedBg, ClosePressedBg, cornerRadius: 4, padX: 0, padY: 0);
        var disabled = GodotStyleFactory.CreateBox(WpfColors.ControlDarkDisabled, WpfColors.BorderMuted, cornerRadius: 4, padX: 0, padY: 0);

        GodotStyleFactory.ApplyButtonStates(
            _close,
            normal,
            hover,
            pressed,
            disabled,
            WpfColors.TextSecondary,
            Colors.White,
            WpfColors.TextDisabled);
    }

    private void RefreshGlyphColors()
    {
        if (_minimizeGlyph != null) _minimizeGlyph.GlyphColor = ResolveGlyphColor(_minimize, isClose: false);
        if (_maximizeGlyph != null) _maximizeGlyph.GlyphColor = ResolveGlyphColor(_maximizeRestore, isClose: false);
        if (_closeGlyph != null) _closeGlyph.GlyphColor = ResolveGlyphColor(_close, isClose: true);
    }

    private static Color ResolveGlyphColor(Button button, bool isClose)
    {
        if (button.Disabled) return WpfColors.TextDisabled;
        if (button.IsHovered() || button.ButtonPressed)
            return isClose ? Colors.White : WpfColors.TextBright;
        return WpfColors.TextSecondary;
    }

    private void OnDragAreaInput(InputEvent @event)
    {
        if (_window is not { } window) return;

        if (@event is InputEventMouseButton { ButtonIndex: MouseButton.Left } click)
        {
            if (!click.Pressed)
            {
                _dragPending = false;
                return;
            }

            if (window.Mode is not (Window.ModeEnum.Windowed or Window.ModeEnum.Maximized)) return;

            _dragArea.AcceptEvent();
            if (click.DoubleClick)
            {
                _dragPending = false;
                ToggleMaximize();
            }
            else
            {
                _dragPending = true;
                _dragStartPos = click.Position;
            }
            return;
        }

        if (_dragPending && @event is InputEventMouseMotion motion && motion.Position.DistanceTo(_dragStartPos) >= DragThreshold)
        {
            _dragPending = false;
            _dragArea.AcceptEvent();

            if (window.Mode == Window.ModeEnum.Maximized)
                RestoreAndDrag(window, motion.Position);
            else if (window.Mode == Window.ModeEnum.Windowed)
                window.StartDrag();
        }
    }

    private void RestoreAndDrag(Window window, Vector2 localCursor)
    {
        if (window.MaximizeDisabled) return;

        float ratio = _dragArea.Size.X > 0.0f ? Math.Clamp(localCursor.X / _dragArea.Size.X, 0.0f, 1.0f) : 0.5f;
        Vector2I mouseScreen = DisplayServer.MouseGetPosition();

        SetMaximized(window, maximized: false);
        Vector2I restoredSize = window.Size;
        // The cursor offset is in UI units; window positions are screen pixels (UI units times the display scale).
        float scale = window.ContentScaleFactor;
        int targetX = mouseScreen.X - (int)Math.Round(restoredSize.X * ratio);
        int targetY = mouseScreen.Y - (int)Math.Round(Math.Clamp(localCursor.Y, 0.0f, _dragArea.Size.Y) * scale);

        Rect2I usable = DisplayServer.ScreenGetUsableRect(window.CurrentScreen);
        if (usable.Size.X > 0 && usable.Size.Y > 0)
        {
            targetY = Math.Clamp(targetY, usable.Position.Y, usable.Position.Y + Math.Max(0, usable.Size.Y - (int)Math.Round(40 * scale)));
        }

        window.Position = new Vector2I(targetX, targetY);
        RefreshMode();
        window.StartDrag();
    }

    private void CancelPendingDrag() => _dragPending = false;

    private void Minimize()
    {
        if (_window is not { MinimizeDisabled: false } window) return;
        window.Mode = Window.ModeEnum.Minimized;
    }

    private void ToggleMaximize()
    {
        if (_window is not { MaximizeDisabled: false } window) return;
        SetMaximized(window, window.Mode != Window.ModeEnum.Maximized);
        RefreshMode();
    }

    private void SetMaximized(Window window, bool maximized)
    {
        // Godot's borderless maximize resizes to the work area without setting Windows' maximized state.
        if (_nativeFrameHandle != IntPtr.Zero)
            WindowsWindowFrame.SetMaximized(_nativeFrameHandle, maximized);
        else
            window.Mode = maximized ? Window.ModeEnum.Maximized : Window.ModeEnum.Windowed;
    }

    private void RequestClose() => _window?.EmitSignal(Window.SignalName.CloseRequested);

    private void RefreshMode()
    {
        if (_window is not { } window) return;

        var mode = window.Mode;
        bool maximized = mode == Window.ModeEnum.Maximized;
        _maximizeGlyph.Kind = maximized ? WindowCaptionGlyphKind.Restore : WindowCaptionGlyphKind.Maximize;
        _maximizeRestore.TooltipText = maximized ? "Restore" : "Maximize";
        _maximizeRestore.AccessibilityName = maximized ? "Restore window" : "Maximize window";
        _minimize.Disabled = window.MinimizeDisabled;
        _maximizeRestore.Disabled = window.MaximizeDisabled;
        RefreshGlyphColors();

        bool showResizeGrip = mode == Window.ModeEnum.Windowed && !window.Unresizable;
        if (_resizeLayer != null) _resizeLayer.Visible = showResizeGrip;
        if (_resizeGrip != null) _resizeGrip.Visible = showResizeGrip;
    }
}
