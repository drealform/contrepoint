using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using WonderBuild.Brain.Godot.Themes;
using WonderBuild.Presentation.Staging.ViewModels.Graph;

namespace WonderBuild.Brain.Godot.Views;

/// <summary>
/// A change card's plate that shows its <see cref="MutationCardToolTip"/> as a structured tooltip (Godot asks the control
/// under the mouse for a custom tooltip; its TooltipText must be non-empty for Godot to ask).
/// </summary>
internal sealed partial class MutationTipPanel : PanelContainer
{
    /// <summary>Read each time the tooltip opens; null shows the plain text.</summary>
    public Func<MutationCardToolTip>? TipSource { get; set; }

    public override GodotObject _MakeCustomTooltip(string forText) => TipSource?.Invoke() is { } tip ? MutationCardTip.Build(tip) : null!;
}

/// <summary>
/// The change card tooltip as WPF draws it (MutationNodeTemplates.xaml, MutationCardToolTip's template): the target with
/// its action on the right, label / value rows, the first lines of the anchor and the new code in the code font, and an
/// italic hint. Text is wrapped by hand to the measured width, as <see cref="ArchCardTip"/> does.
/// </summary>
internal static class MutationCardTip
{
    private const float MinWidth = 200f;
    private const float ActionGap = 14f;
    private const float FactGap = 12f;

    public static Control Build(MutationCardToolTip tip)
    {
        ArgumentNullException.ThrowIfNull(tip);
        const int titleSize = 13, bodySize = 12, smallSize = 11, codeSize = 11;
        float W(string? text, Font font, int size) => GodotTooltipTheme.WidestLine(text, font, GodotFontSizes.Size(size));

        float actionWidth = W(tip.Action, GodotFonts.Ui, smallSize) + ActionGap;
        float labelColumn = tip.HasFacts ? tip.Facts.Max(f => W(f.Label, GodotFonts.Ui, smallSize)) : 0;
        var natural = new List<float> { W(tip.Title, GodotFonts.SemiBold, titleSize) + actionWidth };
        natural.AddRange(tip.Facts.Select(f => labelColumn + FactGap + W(f.Value, GodotFonts.Ui, bodySize)));
        foreach (var code in new[] { tip.Anchor, tip.Code }.OfType<MutationToolTipCode>())
        {
            natural.Add(W(code.Lines, GodotFonts.Mono, codeSize) + 16);
        }
        float width = Math.Clamp(natural.Max(), MinWidth, (float)MutationCardToolTip.MaxWidth);

        var stack = new VBoxContainer { CustomMinimumSize = new Vector2(width, 0), MouseFilter = Control.MouseFilterEnum.Ignore };
        stack.AddThemeConstantOverride("separation", 4);

        var head = new HBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        head.AddThemeConstantOverride("separation", 0);
        head.AddChild(Text(tip.Title, width - actionWidth, WpfColors.TextBright, titleSize, GodotFonts.SemiBold));
        head.AddChild(ArchUi.Spacer());
        var action = Text(tip.Action, width, WpfColors.TextMuted, smallSize, GodotFonts.Ui);
        action.SizeFlagsVertical = Control.SizeFlags.ShrinkBegin;
        head.AddChild(action);
        stack.AddChild(head);

        if (tip.HasFacts)
        {
            stack.AddChild(Rule());
            var grid = new GridContainer { Columns = 2, MouseFilter = Control.MouseFilterEnum.Ignore };
            grid.AddThemeConstantOverride("h_separation", (int)FactGap);
            grid.AddThemeConstantOverride("v_separation", 2);
            foreach (var fact in tip.Facts)
            {
                var label = Text(fact.Label, labelColumn + 1, WpfColors.TextMuted, smallSize, GodotFonts.Ui);
                label.SizeFlagsVertical = Control.SizeFlags.ShrinkBegin;
                grid.AddChild(label);
                grid.AddChild(Text(fact.Value, width - labelColumn - FactGap, WpfColors.TextPrimary, bodySize, GodotFonts.Ui));
            }
            stack.AddChild(grid);
        }

        if (tip.Anchor is { } anchor) AddCode(stack, anchor, width, smallSize, codeSize);
        if (tip.Code is { } code2) AddCode(stack, code2, width, smallSize, codeSize);

        if (tip.HasHint)
        {
            stack.AddChild(Spacing(3));
            stack.AddChild(Text(tip.Hint!, width, WpfColors.TextMuted, smallSize, GodotFonts.Italic));
        }
        return stack;
    }

    private static void AddCode(VBoxContainer stack, MutationToolTipCode code, float width, int headingSize, int codeSize)
    {
        stack.AddChild(Spacing(2));
        stack.AddChild(Text(code.Heading, width, WpfColors.TextMuted, headingSize, GodotFonts.Ui));
        var box = new PanelContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        // A darkened border colour is a dark well on dark themes; on a light theme it was dark slate under dark text.
        var well = WpfColors.IsLightTheme ? WpfColors.SurfaceBackground : WpfColors.BorderMuted.Darkened(0.55f);
        box.AddThemeStyleboxOverride("panel", GodotStyleFactory.CreateBox(well, WpfColors.BorderMuted, 4, 8, 4, 1));
        var lines = new VBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        lines.AddThemeConstantOverride("separation", 1);
        // Code is not word-wrapped: the model already cut each line to a readable width.
        var text = GodotStyleFactory.CreateLabel(code.Lines, WpfColors.TextPrimary, codeSize, GodotFonts.Mono);
        text.VerticalAlignment = VerticalAlignment.Top;
        lines.AddChild(text);
        if (code.HasMore)
        {
            lines.AddChild(GodotStyleFactory.CreateLabel(code.More!, WpfColors.TextMuted, codeSize, GodotFonts.Italic));
        }
        box.AddChild(lines);
        stack.AddChild(box);
    }

    private static Label Text(string text, float maxWidth, Color color, int baseSize, Font font)
    {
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
