using Godot;

namespace WonderBuild.Brain.Godot.Common;

internal static class GodotAutomation
{
    // Godot scene tests use metadata. Native accessibility exposes the separate, spoken name.
    public static readonly StringName IdKey = "automation_id";

    public static T WithAutomationId<T>(this T control, string id, string? accessibleName = null) where T : Control
    {
        control.SetMeta(IdKey, id);
        if (accessibleName != null) control.AccessibilityName = accessibleName;
        return control;
    }
}
