using System;

namespace WonderBuild.Brain.Godot.Common;

/// <summary>
/// Whether something stands in front of the shell's views: a modal, Quick Ask with the focus, an open menu.
/// The root answers (it knows the modals); a view's own shortcuts ask before acting, so a key never acts behind a modal.
/// </summary>
public static class ShellInputGate
{
    private static Func<bool>? _isBlocked;

    public static bool IsBlocked => _isBlocked?.Invoke() == true;

    public static void SetSource(Func<bool>? isBlocked) => _isBlocked = isBlocked;
}
