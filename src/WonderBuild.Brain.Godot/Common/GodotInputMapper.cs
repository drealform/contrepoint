using System;
using Godot;
using WonderBuild.Presentation.Common;

namespace WonderBuild.Brain.Godot.Common;

/// <summary>
/// Maps Godot 4.7 <see cref="InputEventKey"/> events into platform-agnostic <see cref="IntentShortcut"/> models.
/// </summary>
public static class GodotInputMapper
{
    public static IntentShortcut? ToShortcut(InputEventKey keyEvent)
    {
        ArgumentNullException.ThrowIfNull(keyEvent);

        var appKey = ToAppKey(keyEvent.Keycode);
        if (appKey == AppKey.None)
        {
            return null;
        }

        var mod = KeyModifier.None;
        if (keyEvent.CtrlPressed || keyEvent.CommandOrControlAutoremap)
        {
            mod |= KeyModifier.Ctrl;
        }

        if (keyEvent.ShiftPressed)
        {
            mod |= KeyModifier.Shift;
        }

        if (keyEvent.AltPressed)
        {
            mod |= KeyModifier.Alt;
        }

        return new IntentShortcut(appKey, mod);
    }

    public static AppKey ToAppKey(Key key) => key switch
    {
        Key.Escape => AppKey.Escape,
        Key.Space => AppKey.Space,
        Key.Enter or Key.KpEnter => AppKey.Enter,
        Key.Delete => AppKey.Delete,
        Key.Backspace => AppKey.Backspace,
        Key.Tab => AppKey.Tab,
        Key.Left => AppKey.Left,
        Key.Right => AppKey.Right,
        Key.Up => AppKey.Up,
        Key.Down => AppKey.Down,

        >= Key.A and <= Key.Z => AppKey.A + (int)(key - Key.A),
        >= Key.Key0 and <= Key.Key9 => AppKey.D0 + (int)(key - Key.Key0),
        >= Key.F1 and <= Key.F12 => AppKey.F1 + (int)(key - Key.F1),

        _ => AppKey.None
    };
}
