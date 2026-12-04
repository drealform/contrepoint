using System;
using System.Text;
using Godot;

namespace WonderBuild.Brain.Godot.Themes;

/// <summary>
/// Every tooltip in the app: an opaque plate in the theme's panel colour with a border (Godot's default is a see-through
/// dark box), and plain tooltip text wrapped at <see cref="MaxTextWidth"/> instead of one long line. Kept in one Theme
/// that each tooltip popup gets as its own when Godot creates it, as <see cref="GodotCheckBoxTheme"/> does for
/// checkboxes. Structured card tooltips (ArchCardTip) sit on the same plate.
/// INVARIANT: never put these in the window theme (see GodotCheckBoxTheme: an edit there restyles every control).
/// </summary>
internal sealed class GodotTooltipTheme : IDisposable
{
    private static readonly StringName PanelType = "TooltipPanel";
    private static readonly StringName LabelType = "TooltipLabel";

    /// <summary>The widest plain tooltip text runs before it wraps, in pixels.</summary>
    public const float MaxTextWidth = 420f;

    private readonly SceneTree _tree;
    private readonly Theme _theme = new();

    public GodotTooltipTheme(Node root)
    {
        ArgumentNullException.ThrowIfNull(root);
        _tree = root.GetTree();
        Apply();
        _tree.NodeAdded += OnNodeAdded;
    }

    /// <summary>Restyles tooltips in the current <see cref="WpfColors"/>; call after each color theme change.</summary>
    public void Apply()
    {
        _theme.SetBlockSignals(true);
        try
        {
            _theme.SetStylebox("panel", PanelType, GodotStyleFactory.CreateBox(WpfColors.PanelBackground, WpfColors.BorderMuted, 4, 10, 7));
            _theme.SetColor("font_color", LabelType, WpfColors.TextPrimary);
            _theme.SetColor("font_shadow_color", LabelType, new Color(0, 0, 0, 0));
        }
        finally
        {
            _theme.SetBlockSignals(false);
        }
        _theme.EmitChanged();
    }

    public void Dispose()
    {
        _tree.NodeAdded -= OnNodeAdded;
        _theme.Dispose();
    }

    // Godot builds a tooltip as a PopupPanel ("TooltipPanel") holding a Label ("TooltipLabel") or a control's custom
    // tooltip, sets the text, then adds it to the tree and sizes it: both are seen here before it is sized.
    private void OnNodeAdded(Node node)
    {
        if (node is PopupPanel panel && panel.ThemeTypeVariation == PanelType)
        {
            if (panel.Theme == null) panel.Theme = _theme;
        }
        else if (node is Label label && label.ThemeTypeVariation == LabelType)
        {
            var font = label.GetThemeFont("font");
            int size = label.GetThemeFontSize("font_size");
            if (font != null) label.Text = Wrap(label.Text, font, size, MaxTextWidth);
        }
    }

    /// <summary>
    /// The text with line breaks put in so that no line is wider than <paramref name="maxWidth"/> (breaking between words;
    /// a single word wider than that stays whole). Existing line breaks are kept. Wrapped by hand: an autowrapping Label
    /// has no width yet when a tooltip is sized, so it would come out one word wide or one line tall.
    /// </summary>
    public static string Wrap(string? text, Font font, int fontSize, float maxWidth)
    {
        if (string.IsNullOrEmpty(text)) return text ?? string.Empty;
        var result = new StringBuilder(text.Length + 16);
        string[] paragraphs = text.Replace("\r\n", "\n").Split('\n');
        for (int p = 0; p < paragraphs.Length; p++)
        {
            if (p > 0) result.Append('\n');
            var line = new StringBuilder();
            foreach (string word in paragraphs[p].Split(' '))
            {
                string candidate = line.Length == 0 ? word : $"{line} {word}";
                if (line.Length > 0 && font.GetStringSize(candidate, HorizontalAlignment.Left, -1, fontSize).X > maxWidth)
                {
                    result.Append(line).Append('\n');
                    line.Clear().Append(word);
                }
                else
                {
                    line.Clear().Append(candidate);
                }
            }
            result.Append(line);
        }
        return result.ToString();
    }

    /// <summary>The width of the widest line of <paramref name="text"/>.</summary>
    public static float WidestLine(string? text, Font font, int fontSize)
    {
        float widest = 0;
        foreach (string line in (text ?? string.Empty).Split('\n'))
        {
            widest = Math.Max(widest, font.GetStringSize(line, HorizontalAlignment.Left, -1, fontSize).X);
        }
        return widest;
    }
}
