using System.Collections.Generic;
using Godot;
using Serilog;
using WonderBuild.Presentation.Common;

namespace WonderBuild.Brain.Godot.Themes;

/// <summary>
/// The shared line icons (<see cref="LineIcons"/>, <see cref="SettingsTabIcons"/>) as white textures, rendered at twice
/// their 16 px size so they stay sharp when scaled. Tint them with Modulate / SelfModulate, a Button's icon colour
/// overrides or PopupMenu.SetItemIconModulate, so they follow the theme like text.
/// </summary>
internal static class LineIconTextures
{
    public const float Size = (float)SettingsTabIcons.Size;

    private static readonly Dictionary<string, Texture2D> Cache = new();

    public static Texture2D Get(string pathData)
    {
        if (Cache.TryGetValue(pathData, out var cached)) return cached;
        var image = new Image();
        var error = image.LoadSvgFromString(SettingsTabIcons.ToSvg(pathData, "#FFFFFF"), 2f);
        Texture2D texture = error == Error.Ok ? ImageTexture.CreateFromImage(image) : new PlaceholderTexture2D();
        if (error != Error.Ok)
        {
            // Logged once: the placeholder is cached, so later calls for this icon return before reaching here.
            Log.Warning("[LineIconTextures] Icon SVG failed to load ({Error}); showing a blank icon. Path data: {PathData}",
                error, pathData.Length > 40 ? pathData[..40] + "..." : pathData);
        }
        Cache[pathData] = texture;
        return texture;
    }

    /// <summary>A 16 px icon control tinted <paramref name="color"/>, for rows of labels.</summary>
    public static TextureRect Rect(string pathData, Color color, float size = Size) => new()
    {
        Texture = Get(pathData),
        CustomMinimumSize = new Vector2(size, size),
        ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
        StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
        SizeFlagsVertical = Control.SizeFlags.ShrinkCenter,
        MouseFilter = Control.MouseFilterEnum.Ignore,
        SelfModulate = color
    };

    /// <summary>Puts the icon on <paramref name="button"/> (before its text), drawn in the button's font colours per state.</summary>
    public static void SetButtonIcon(Button button, string pathData, int maxWidth = 14)
    {
        button.Icon = Get(pathData);
        button.ExpandIcon = false;
        button.AddThemeConstantOverride("icon_max_width", maxWidth);
        // Only overrides count: HasThemeColor also sees the default theme, whose near-white colours would
        // tint the icon on a light theme. A state without its own override takes the overridden font_color, at half
        // alpha when disabled (as the default theme dims it) so a disabled button's icon still looks disabled.
        bool hasBaseColor = button.HasThemeColorOverride("font_color");
        foreach (var (iconColor, fontColor) in StateColors)
        {
            if (button.HasThemeColorOverride(fontColor))
            {
                button.AddThemeColorOverride(iconColor, button.GetThemeColor(fontColor));
            }
            else if (hasBaseColor)
            {
                Color baseColor = button.GetThemeColor("font_color");
                if (iconColor == "icon_disabled_color") baseColor.A *= 0.5f;
                button.AddThemeColorOverride(iconColor, baseColor);
            }
        }
    }

    private static readonly (string Icon, string Font)[] StateColors =
    {
        ("icon_normal_color", "font_color"), ("icon_hover_color", "font_hover_color"),
        ("icon_pressed_color", "font_pressed_color"), ("icon_focus_color", "font_focus_color"),
        ("icon_hover_pressed_color", "font_hover_pressed_color"), ("icon_disabled_color", "font_disabled_color")
    };
}
