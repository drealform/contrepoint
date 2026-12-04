using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using WonderBuild.Brain.Godot.Themes;
using WonderBuild.Presentation.Architecture.Graph;

namespace WonderBuild.Brain.Godot.Views;

/// <summary>
/// An Architecture card's plate that shows its <see cref="ArchCardToolTip"/> as a structured tooltip (Godot asks the
/// control under the mouse for a custom tooltip; its TooltipText must be non-empty for Godot to ask).
/// </summary>
internal sealed partial class ArchTipPanel : PanelContainer
{
    /// <summary>Read each time the tooltip opens; null shows the plain text.</summary>
    public Func<ArchCardToolTip>? TipSource { get; set; }

    public override GodotObject _MakeCustomTooltip(string forText) => TipSource?.Invoke() is { } tip ? ArchCardTip.Build(tip) : null!;
}

/// <summary>
/// The structured card tooltip as WPF draws it (ArchNodeTemplates.xaml, ArchCardToolTip's template): the title with
/// its kind on the right, what it is, a rule, label / value rows and an italic hint, on the app's tooltip plate
/// (<see cref="GodotTooltipTheme"/>). Text is wrapped by hand to the measured width: an autowrapping Label has no width
/// yet when Godot sizes a tooltip.
/// </summary>
internal static class ArchCardTip
{
    private const float MinWidth = 160f;
    private const float KindGap = 14f;
    private const float FactGap = 12f;

    public static Control Build(ArchCardToolTip tip)
    {
        ArgumentNullException.ThrowIfNull(tip);
        // Base sizes: the font size setting is added when a label is made and when text is measured.
        const int titleSize = 13, bodySize = 12, smallSize = 11;
        float W(string? text, Font font, int size) => GodotTooltipTheme.WidestLine(text, font, GodotFontSizes.Size(size));

        float kindWidth = tip.HasKind ? W(tip.Kind, GodotFonts.Ui, smallSize) + KindGap : 0;
        var facts = tip.SafeFacts;
        float labelColumn = facts.Count == 0 ? 0 : facts.Max(f => W(f.Label, GodotFonts.Ui, smallSize));
        var natural = new List<float> { W(tip.Title, GodotFonts.SemiBold, titleSize) + kindWidth };
        if (tip.HasSummary) natural.Add(W(tip.Summary, GodotFonts.Ui, bodySize));
        natural.AddRange(facts.Select(f => labelColumn + FactGap + W(f.Value, GodotFonts.Ui, bodySize)));
        if (tip.HasHint) natural.Add(W(tip.Hint, GodotFonts.Italic, smallSize));
        float width = Math.Clamp(natural.Max(), MinWidth, (float)ArchCardToolTip.MaxWidth);

        var stack = new VBoxContainer { CustomMinimumSize = new Vector2(width, 0), MouseFilter = Control.MouseFilterEnum.Ignore };
        stack.AddThemeConstantOverride("separation", 4);

        var head = new HBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        head.AddThemeConstantOverride("separation", 0);
        head.AddChild(Text(tip.Title, width - kindWidth, WpfColors.TextBright, titleSize, GodotFonts.SemiBold));
        if (tip.HasKind)
        {
            head.AddChild(ArchUi.Spacer());
            var kind = Text(tip.Kind!, width, WpfColors.TextMuted, smallSize, GodotFonts.Ui);
            kind.SizeFlagsVertical = Control.SizeFlags.ShrinkBegin;
            head.AddChild(kind);
        }
        stack.AddChild(head);

        if (tip.HasSummary) stack.AddChild(Text(tip.Summary!, width, WpfColors.TextPrimary, bodySize, GodotFonts.Ui));

        if (facts.Count > 0)
        {
            stack.AddChild(Rule());
            var grid = new GridContainer { Columns = 2, MouseFilter = Control.MouseFilterEnum.Ignore };
            grid.AddThemeConstantOverride("h_separation", (int)FactGap);
            grid.AddThemeConstantOverride("v_separation", 2);
            foreach (var fact in facts)
            {
                var label = Text(fact.Label, labelColumn + 1, WpfColors.TextMuted, smallSize, GodotFonts.Ui);
                label.SizeFlagsVertical = Control.SizeFlags.ShrinkBegin;
                grid.AddChild(label);
                grid.AddChild(Text(fact.Value, width - labelColumn - FactGap, WpfColors.TextPrimary, bodySize, GodotFonts.Ui));
            }
            stack.AddChild(grid);
        }

        if (tip.HasHint)
        {
            var hint = Text(tip.Hint!, width, WpfColors.TextMuted, smallSize, GodotFonts.Italic);
            hint.AddThemeConstantOverride("line_spacing", 1);
            stack.AddChild(Spacing(3));
            stack.AddChild(hint);
        }
        return stack;
    }

    private static Label Text(string text, float maxWidth, Color color, int baseSize, Font font)
    {
        // Wrapped at the size it is drawn at (the base size plus the font size setting, as CreateLabel applies it).
        string wrapped = GodotTooltipTheme.Wrap(text, font, GodotFontSizes.Size(baseSize), Math.Max(40f, maxWidth));
        var label = GodotStyleFactory.CreateLabel(wrapped, color, baseSize, font);
        label.VerticalAlignment = VerticalAlignment.Top;
        return label;
    }

    private static Control Rule()
    {
        var rule = new ColorRect { Color = WpfColors.BorderMuted, CustomMinimumSize = new Vector2(0, 1), MouseFilter = Control.MouseFilterEnum.Ignore };
        var holder = new MarginContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        holder.AddThemeConstantOverride("margin_top", 3);
        holder.AddThemeConstantOverride("margin_bottom", 1);
        holder.AddChild(rule);
        return holder;
    }

    private static Control Spacing(int height) =>
        new Control { CustomMinimumSize = new Vector2(0, height), MouseFilter = Control.MouseFilterEnum.Ignore };
}
