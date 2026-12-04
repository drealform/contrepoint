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

public readonly record struct IntentShortcut(AppKey Key, KeyModifier Modifiers = KeyModifier.None);