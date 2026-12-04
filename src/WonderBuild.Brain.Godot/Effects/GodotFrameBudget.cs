using Godot;

namespace WonderBuild.Brain.Godot.Effects;

/// <summary>
/// Keeps an idle window cheap. The project runs in low-processor mode, so Godot draws a frame only when something
/// changed; this node sets how often the animations may change something:
/// - While the user works the window (input within the last <see cref="InteractionHoldSeconds"/> s, or a key or
///   button held), frames are uncapped, so drags, zooms and hovers stay smooth.
/// - Otherwise frames are capped at <see cref="IdleFps"/>; effects, spinners and progress keep moving at that rate.
/// - While another app has focus, decorative effects (<see cref="AnimateDecorations"/>: edge pulses and the effect
///   shaders, whose clock this node runs) hold still, so an idle window draws nothing. Status animations (spinners,
///   progress) keep the idle rate.
/// Measured on the Architecture map at 3456×1408: about 70% of a core before, 20% focused, 1–2% unfocused.
/// </summary>
public sealed partial class GodotFrameBudget : Control
{
    public const int IdleFps = 30;
    private const double InteractionHoldSeconds = 1.5;

    // While the app counts as unfocused, how often it asks the OS whether one of its windows has focus after all.
    private const double FocusRecheckSeconds = 0.5;

    private double _sinceInput;
    private double _sinceFocusCheck;
    private bool _uncapped;

    /// <summary>True while one of the app's windows has OS focus.</summary>
    public static bool IsAppFocused { get; private set; } = true;

    /// <summary>Whether purely decorative animations (edge pulses, star twinkle, outline pulses) should run now.</summary>
    public static bool AnimateDecorations => IsAppFocused && GodotVfxHelper.AreEffectsEnabled;

    public GodotFrameBudget()
    {
        Name = nameof(GodotFrameBudget);
        MouseFilter = MouseFilterEnum.Ignore;
    }

    public override void _Ready()
    {
        Window? window = GetWindow();
        IsAppFocused = window == null || window.HasFocus();
        Uncap();
    }

    public override void _Notification(int what)
    {
        if (what == NotificationApplicationFocusIn)
        {
            IsAppFocused = true;
            Uncap();
        }
        else if (what == NotificationApplicationFocusOut)
        {
            // Cap now rather than after the interaction hold: a spinner or progress strip still animating would
            // otherwise draw uncapped for up to 1.5 s after the user switched away.
            IsAppFocused = false;
            _uncapped = false;
            Engine.MaxFps = IdleFps;
            // Focus may have gone to another of the app's own windows (a popup menu, a tooltip, a dialog), which the
            // OS reports as the main window losing it, and no focus-in may follow when it comes back: ask once the
            // move has settled.
            Callable.From(RecheckFocus).CallDeferred();
        }
    }

    public override void _Input(InputEvent @event)
    {
        // A key or a click reaches only a window the user is in: the app has focus whatever the notifications said.
        if (!IsAppFocused && @event is InputEventKey or InputEventMouseButton) IsAppFocused = true;
        Uncap();
    }

    /// <summary>
    /// Whether one of the app's windows has OS focus. INVARIANT: IsAppFocused must not trust the focus notifications
    /// alone: a focus-out with no focus-in after it (focus moving through the app's own windows) left the edge pulses
    /// and effect shaders still until the user switched to another app and back.
    /// </summary>
    private static bool AnyAppWindowFocused()
    {
        foreach (int id in DisplayServer.GetWindowList())
        {
            if (DisplayServer.WindowIsFocused(id)) return true;
        }
        return false;
    }

    private void RecheckFocus()
    {
        if (IsAppFocused || !AnyAppWindowFocused()) return;
        IsAppFocused = true;
        Uncap();
    }

    public override void _Process(double delta)
    {
        // Unfocused, ask the OS now and then (low-processor mode still runs this without drawing): the way back to
        // focus must not depend on a notification that may not come.
        if (!IsAppFocused)
        {
            _sinceFocusCheck += delta;
            if (_sinceFocusCheck >= FocusRecheckSeconds)
            {
                _sinceFocusCheck = 0;
                RecheckFocus();
            }
        }

        if (Input.IsAnythingPressed())
        {
            Uncap(); // a held key or button: a drag or a key repeat in progress
        }
        else if (_uncapped)
        {
            _sinceInput += delta;
            if (_sinceInput >= InteractionHoldSeconds)
            {
                _uncapped = false;
                Engine.MaxFps = IdleFps;
            }
        }

        // The effect shaders (star twinkle, solar corona, fluid, backdrops) move only when their clock does; moving it
        // asks for a frame, at the idle rate unless the user is interacting. Unfocused, they hold still. With no live
        // effect material (a page without one), nothing asks, so low-processor mode draws nothing.
        if (AnimateDecorations && GodotShaderLibrary.AdvanceAnimationTime(delta))
        {
            QueueRedraw();
        }
    }

    private void Uncap()
    {
        _sinceInput = 0;
        if (_uncapped) return;
        _uncapped = true;
        Engine.MaxFps = 0;
    }
}
