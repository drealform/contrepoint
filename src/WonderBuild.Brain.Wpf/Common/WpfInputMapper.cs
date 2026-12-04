using System.Windows.Input;
using WonderBuild.Presentation.Common;

namespace WonderBuild.Brain.Wpf.Common;

public static class WpfInputMapper
{
    public static IntentShortcut? ToShortcut(Key key, ModifierKeys modifiers)
    {
        var actualKey = key == Key.System ? Keyboard.Modifiers == ModifierKeys.Alt ? Key.System : key : key;
        var appKey = ToAppKey(actualKey);
        if (appKey == AppKey.None) return null;

        var mod = KeyModifier.None;
        if (modifiers.HasFlag(ModifierKeys.Control)) mod |= KeyModifier.Ctrl;
        if (modifiers.HasFlag(ModifierKeys.Shift)) mod |= KeyModifier.Shift;
        if (modifiers.HasFlag(ModifierKeys.Alt)) mod |= KeyModifier.Alt;

        return new IntentShortcut(appKey, mod);
    }

    public static AppKey ToAppKey(Key key) => key switch
    {
        Key.Escape => AppKey.Escape,
        Key.Space => AppKey.Space,
        Key.Enter or Key.Return => AppKey.Enter,
        Key.Delete => AppKey.Delete,
        Key.Back => AppKey.Backspace,
        Key.Tab => AppKey.Tab,
        Key.Left => AppKey.Left,
        Key.Right => AppKey.Right,
        Key.Up => AppKey.Up,
        Key.Down => AppKey.Down,

        >= Key.A and <= Key.Z => AppKey.A + (key - Key.A),
        >= Key.D0 and <= Key.D9 => AppKey.D0 + (key - Key.D0),
        >= Key.F1 and <= Key.F12 => AppKey.F1 + (key - Key.F1),

        _ => AppKey.None
    };
}