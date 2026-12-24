using System;
using Godot;
using WonderBuild.Brain.Godot.Themes;

namespace WonderBuild.Brain.Godot.Views.Components;

/// <summary>
/// Composes a WPF-style button whose content is a tinted lead segment followed by a main segment
/// (e.g. "[Space] " + "Arm &amp; Locate"), keeping the host button's chrome and juice intact.
/// </summary>
public sealed class GodotKeycapButton
{
    private const float DisabledContentAlpha = 0.45f;

    private readonly HBoxContainer _content;
    private readonly int _padX;
    private readonly float _minWidth;

    public Button Button { get; }
    public Label Lead { get; }
    public Label Main { get; }

    public GodotKeycapButton(
        Button button,
        string leadText,
        Color leadColor,
        int leadFontSize,
        Color mainColor,
        int mainFontSize,
        int padX,
        Font? leadFont = null,
        Font? mainFont = null,
        float minWidth = 0f)
    {
        Button = button ?? throw new ArgumentNullException(nameof(button));
        _padX = padX;
        _minWidth = minWidth;

        Button.Text = string.Empty;
        _content = new HBoxContainer
        {
            MouseFilter = Control.MouseFilterEnum.Ignore,
            Alignment = BoxContainer.AlignmentMode.Center
        };
        _content.AddThemeConstantOverride("separation", 0);
        _content.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);

        Lead = CreateSegment(leadText, leadColor, leadFontSize, leadFont);
        Main = CreateSegment(string.Empty, mainColor, mainFontSize, mainFont ?? GodotFonts.Bold);
        _content.AddChild(Lead);
        _content.AddChild(Main);
        Button.AddChild(_content);
        // The button is no container, so it does not follow its content: a new text or a zoomed font must widen it here.
        _content.MinimumSizeChanged += RecalculateMinimumWidth;
        RecalculateMinimumWidth();
    }

    public void SetText(string mainText)
    {
        if (Main.Text == mainText)
        {
            return;
        }

        Main.Text = mainText;
        RecalculateMinimumWidth();
    }

    public void SetLeadText(string leadText)
    {
        if (Lead.Text == leadText)
        {
            return;
        }

        Lead.Text = leadText;
        RecalculateMinimumWidth();
    }

    public void SetDisabled(bool disabled)
    {
        Button.Disabled = disabled;
        _content.Modulate = disabled ? new Color(1f, 1f, 1f, DisabledContentAlpha) : Colors.White;
    }

    private void RecalculateMinimumWidth()
    {
        float width = Math.Max(_minWidth, _content.GetCombinedMinimumSize().X + (_padX * 2.0f));
        Button.CustomMinimumSize = new Vector2(width, Button.CustomMinimumSize.Y);
    }

    private static Label CreateSegment(string text, Color color, int fontSize, Font? font)
    {
        var label = new Label
        {
            Text = text,
            MouseFilter = Control.MouseFilterEnum.Ignore,
            VerticalAlignment = VerticalAlignment.Center,
            SizeFlagsVertical = Control.SizeFlags.ShrinkCenter
        };
        label.AddThemeColorOverride("font_color", color);
        label.SetAppFontSize(fontSize);
        if (font != null)
        {
            label.AddThemeFontOverride("font", font);
        }

        return label;
    }
}
