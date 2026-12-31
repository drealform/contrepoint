using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using WonderBuild.Brain.Godot.Common;
using WonderBuild.Brain.Godot.Themes;
using WonderBuild.Presentation.Segments;

namespace WonderBuild.Brain.Godot.Views.Components;

/// <summary>
/// An answer's or a design's text with its Markdown drawn (<see cref="MarkdownReader"/>), one control per block. While an answer streams
/// only the blocks that changed are made again. The text comes from a model, so it is added piece by piece and never
/// read as BBCode. Copy gives the Markdown, Read the words.
/// </summary>
public partial class MarkdownTextNode : VBoxContainer
{
    private const int LevelIndent = 18;
    internal static readonly StringName[] SizeItems =
        ["normal_font_size", "bold_font_size", "italics_font_size", "bold_italics_font_size", "mono_font_size"];

    // Both task boxes from one font: Windows draws the ticked one as an emoji otherwise.
    private static Font? _signFont;

    private readonly List<MarkdownBlock> _shown = [];
    private int _fontSize;
    private int _lineSpacing;
    private Color _color;
    private bool _isPlain;
    private bool _isOnGraph;
    private Func<string>? _wholeText;
    private Func<int, bool, Font>? _fontOf;
    private string _text = string.Empty;

    /// <param name="isPlain">Shown as it is, in a heavier font: an error message.</param>
    /// <param name="isOnGraph">On the zoomed canvas, which has fonts of its own.</param>
    /// <param name="wholeText">What Copy and Read act on when it is more than this text: the whole answer it is a part of.</param>
    /// <param name="fontOf">The font of a weight, upright or italic; null for the app's own.</param>
    public static MarkdownTextNode Create(
        string text, Color color, int fontSize, int lineSpacing, bool isPlain = false, bool isOnGraph = false, Func<string>? wholeText = null,
        Func<int, bool, Font>? fontOf = null)
    {
        var node = new MarkdownTextNode
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            MouseFilter = MouseFilterEnum.Pass,
            _color = color,
            _fontSize = fontSize,
            _lineSpacing = lineSpacing,
            _isPlain = isPlain,
            _isOnGraph = isOnGraph,
            _wholeText = wholeText,
            _fontOf = fontOf
        };
        node.AddThemeConstantOverride("separation", 0);
        node.ShowText(text);
        return node;
    }

    private static Font SignFont => _signFont ??= GodotFonts.CreateSystemFont(["Segoe UI Symbol", "Apple Symbols", "Noto Sans Symbols 2", "DejaVu Sans"]);

    private Font TextFont => _fontOf?.Invoke(400, false) ?? GodotFonts.Ui;

    private Font BoldFont => _fontOf?.Invoke(700, false) ?? GodotFonts.Bold;

    public void ShowText(string text)
    {
        _text = text;
        IReadOnlyList<MarkdownBlock> blocks = _isPlain
            ? [new MarkdownBlock(MarkdownBlockKind.Text, [new MarkdownRun(text)])]
            : MarkdownReader.ReadAll(text).Where(block => block.Kind != MarkdownBlockKind.Fence).ToList();
        int same = 0;
        while (same < _shown.Count && same < blocks.Count && _shown[same].IsSameAs(blocks[same])) same++;
        for (int i = GetChildCount() - 1; i >= same; i--)
        {
            var old = GetChild(i);
            RemoveChild(old);
            old.QueueFree();
        }
        _shown.RemoveRange(same, _shown.Count - same);
        foreach (var block in blocks.Skip(same))
        {
            bool hasGap = block.HasGapBefore || block.Kind == MarkdownBlockKind.Heading;
            var spaced = new MarginContainer { MouseFilter = MouseFilterEnum.Pass };
            spaced.AddThemeConstantOverride("margin_top", _shown.Count == 0 ? 0 : hasGap ? _fontSize * 3 / 4 : _lineSpacing);
            if (block.Kind is MarkdownBlockKind.Item or MarkdownBlockKind.Quote) spaced.AddThemeConstantOverride("margin_left", block.Level * LevelIndent);
            spaced.AddChild(Build(block));
            AddChild(spaced);
            if (_isOnGraph) GodotFonts.ApplyGraphFonts(spaced);
            GodotFontSizes.ApplyZoomOf(this, spaced);
            _shown.Add(block);
        }
    }

    private Control Build(MarkdownBlock block)
    {
        switch (block.Kind)
        {
            case MarkdownBlockKind.Heading:
                int larger = block.Level switch { 1 => 4, 2 => 2, 3 => 1, _ => 0 };
                return BuildText(block.Runs, WpfColors.TextBright, _fontSize + larger, BoldFont);
            case MarkdownBlockKind.Item:
                var row = new HBoxContainer { MouseFilter = MouseFilterEnum.Pass };
                row.AddThemeConstantOverride("separation", 6);
                var marker = BuildText([new MarkdownRun(block.Marker)], _color, _fontSize, block.Marker is [.., '☐' or '☑'] ? SignFont : TextFont);
                marker.AutowrapMode = TextServer.AutowrapMode.Off;
                marker.SizeFlagsHorizontal = SizeFlags.ShrinkBegin;
                marker.CustomMinimumSize = new Vector2(LevelIndent - 6, 0);
                row.AddChild(marker);
                row.AddChild(BuildText(block.Runs, _color, _fontSize, TextFont));
                return row;
            case MarkdownBlockKind.Quote:
                var quote = new PanelContainer { MouseFilter = MouseFilterEnum.Pass };
                var bar = new StyleBoxFlat { DrawCenter = false, BorderColor = WpfColors.BorderMuted, BorderWidthLeft = 2, ContentMarginLeft = 12 };
                quote.AddThemeStyleboxOverride("panel", bar);
                quote.AddChild(BuildText(block.Runs, WpfColors.TextSecondary, _fontSize, TextFont));
                return quote;
            case MarkdownBlockKind.Divider:
                var line = new MarginContainer { MouseFilter = MouseFilterEnum.Pass };
                line.AddThemeConstantOverride("margin_top", 6);
                line.AddThemeConstantOverride("margin_bottom", 6);
                // Two pixels: one vanishes on a zoomed out graph.
                line.AddChild(new ColorRect { Color = WpfColors.BorderMuted, CustomMinimumSize = new Vector2(0, 2), MouseFilter = MouseFilterEnum.Pass });
                return line;
            case MarkdownBlockKind.Table:
                return BuildBox(block.Table!.ToText());
            case MarkdownBlockKind.Code:
                return BuildBox(block.Text);
            default:
                return BuildText(block.Runs, _color, _fontSize, _isPlain ? GodotFonts.SemiBold : TextFont);
        }
    }

    private RichTextLabel BuildText(IReadOnlyList<MarkdownRun> runs, Color color, int fontSize, Font font)
    {
        var label = new RichTextLabel
        {
            BbcodeEnabled = false,
            FitContent = true,
            ScrollActive = false,
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            SizeFlagsHorizontal = SizeFlags.ExpandFill
        };
        label.AddThemeFontOverride("normal_font", font);
        label.AddThemeFontOverride("bold_font", BoldFont);
        label.AddThemeFontOverride("italics_font", _fontOf?.Invoke(400, true) ?? GodotFonts.Italic);
        label.AddThemeFontOverride("bold_italics_font", _fontOf?.Invoke(700, true) ?? GodotFonts.BoldItalic);
        label.AddThemeFontOverride("mono_font", GodotFonts.Mono);
        foreach (var item in SizeItems) label.SetAppFontSize(item, fontSize);
        label.AddThemeColorOverride("default_color", color);
        label.AddThemeConstantOverride("line_separation", _lineSpacing);
        foreach (var run in runs) AddRun(label, run);
        label.EnableTextContextMenu(TextToCopy, () => _isPlain ? TextToCopy() : MarkdownReader.ToSpokenText(TextToCopy()));
        // Dragging and opening a card go on through its text.
        label.MouseFilter = MouseFilterEnum.Pass;
        return label;
    }

    private string TextToCopy() => _wholeText?.Invoke() ?? _text;

    internal static void AddRun(RichTextLabel label, MarkdownRun run)
    {
        int pushed = 0;
        if (run.Style.HasFlag(MarkdownStyle.Code))
        {
            label.PushMono();
            label.PushColor(StagingGraphBrushSet.Get(WpfColors.CurrentTheme).CodeIdentifier);
            pushed = 2;
        }
        else if ((run.Style & (MarkdownStyle.Bold | MarkdownStyle.Italic)) != 0)
        {
            if (!run.Style.HasFlag(MarkdownStyle.Italic)) label.PushBold();
            else if (!run.Style.HasFlag(MarkdownStyle.Bold)) label.PushItalics();
            else label.PushBoldItalics();
            pushed = 1;
        }
        if (run.Style.HasFlag(MarkdownStyle.Address))
        {
            label.PushColor(WpfColors.TextMuted);
            pushed++;
        }
        label.AddText(run.Text);
        for (; pushed > 0; pushed--) label.Pop();
    }

    /// <summary>Text in the code font that can be selected and scrolls sideways: a table, or code still streaming.</summary>
    private CodeEdit BuildBox(string text)
    {
        var box = new CodeEdit { Text = text, Editable = false, ScrollFitContentHeight = true, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        box.SetAppFontSize(_fontSize - 1);
        GodotStyleFactory.ApplyCodeEditTheme(box);
        box.AddThemeFontOverride("font", GodotFonts.Mono);
        return box;
    }
}
