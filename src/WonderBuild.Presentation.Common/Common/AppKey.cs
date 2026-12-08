using System;

namespace WonderBuild.Presentation.Common;

[Flags]
public enum KeyModifier
{
    None = 0,
    Ctrl = 1 << 0,
    Shift = 1 << 1,
    Alt = 1 << 2
}

public enum AppKey
{
    None,
    Escape,
    Space,
    Enter,
    Delete,
    Backspace,
    Tab,
    Left,
    Right,
    Up,
    Down,
    A, B, C, D, E, F, G, H, I, J, K, L, M,
    N, O, P, Q, R, S, T, U, V, W, X, Y, Z,
    D0, D1, D2, D3, D4, D5, D6, D7, D8, D9,
    F1, F2, F3, F4, F5, F6, F7, F8, F9, F10, F11, F12
}

public readonly record struct IntentShortcut(AppKey Key, KeyModifier Modifiers = KeyModifier.None)
{
    /// <summary>A key a text field takes as typing (a letter, digit, Space, Delete or Backspace without Ctrl or Alt).</summary>
    public bool IsTypingKey =>
        (Modifiers & (KeyModifier.Ctrl | KeyModifier.Alt)) == 0 &&
        Key is AppKey.Space or AppKey.Delete or AppKey.Backspace or (>= AppKey.A and <= AppKey.Z) or (>= AppKey.D0 and <= AppKey.D9);
}