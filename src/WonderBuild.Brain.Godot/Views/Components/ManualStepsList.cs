using System;
using System.Collections.Generic;
using Godot;
using WonderBuild.Brain.Godot.Common;
using WonderBuild.Brain.Godot.Themes;
using WonderBuild.Presentation.Segments;
using WonderBuild.Presentation.Staging.ViewModels.Graph;

namespace WonderBuild.Brain.Godot.Views.Components;

/// <summary>
/// A Manual change's numbered steps in place of code (WPF's ManualStepsTemplate.xaml): the marked step has a pointer and a
/// band, the ones before it a tick, a line sets the last one (the check) apart, and a click marks a step to continue from.
/// Built anew when the steps or the mark change.
/// </summary>
public static class ManualStepsList
{
    private const string ToolTip = "Continue from here: click to mark this step, again to remove the mark";

    /// <param name="teardowns">Hears how to detach the lines' handlers, run when the list is freed.</param>
    public static VBoxContainer Create(IReadOnlyList<ManualStepLine> lines, int fontSize, Action<Action> teardowns)
    {
        ArgumentNullException.ThrowIfNull(lines);
        ArgumentNullException.ThrowIfNull(teardowns);

        var list = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, MouseFilter = Control.MouseFilterEnum.Pass };
        list.SetMeta("automation_id", "Change.ManualSteps");
        list.AddThemeConstantOverride("separation", 4);
        foreach (var line in lines)
        {
            // Two pixels: one vanishes on a zoomed out graph.
            if (line.IsLast) list.AddChild(new ColorRect { Color = WpfColors.BorderMuted, CustomMinimumSize = new Vector2(0, 2), MouseFilter = Control.MouseFilterEnum.Ignore });
            list.AddChild(CreateLine(line, fontSize, teardowns));
        }
        return list;
    }

    private static PanelContainer CreateLine(ManualStepLine line, int fontSize, Action<Action> teardowns)
    {
        var band = new PanelContainer
        {
            MouseFilter = Control.MouseFilterEnum.Stop,
            MouseDefaultCursorShape = Control.CursorShape.PointingHand,
            TooltipText = ToolTip,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill
        };
        band.SetMeta("automation_id", "Change.ManualStep");
        var fill = new StyleBoxFlat { BgColor = new Color(WpfColors.AccentWarning, line.IsResumeStep ? 0.16f : 0f), ContentMarginLeft = 4, ContentMarginRight = 4, ContentMarginTop = 2, ContentMarginBottom = 2 };
        fill.SetCornerRadiusAll(3);
        band.AddThemeStyleboxOverride("panel", fill);

        var row = new HBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore, Modulate = new Color(1, 1, 1, line.IsPassed ? 0.6f : 1.0f) };
        row.AddThemeConstantOverride("separation", 4);
        band.AddChild(row);

        var marker = line.IsPassed
            ? CreateCell("✓", WpfColors.AccentSuccess, fontSize, GodotFonts.Bold)
            : CreateCell(line.IsResumeStep ? "▶" : string.Empty, WpfColors.AccentWarning, fontSize, GodotFonts.Bold);
        marker.CustomMinimumSize = new Vector2(16, 0);
        row.AddChild(marker);
        var number = CreateCell($"{line.Number}.", WpfColors.TextMuted, fontSize, GodotFonts.SemiBold);
        number.CustomMinimumSize = new Vector2(fontSize * 1.7f, 0); // two digits: the texts stand under each other
        row.AddChild(number);

        row.AddChild(CreateText(line, fontSize));

        void OnInput(InputEvent input)
        {
            if (input is not InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left }) return;
            band.AcceptEvent();
            line.ToggleResumeStepCommand.Execute(null);
        }

        band.GuiInput += OnInput;
        teardowns(() =>
        {
            if (GodotObject.IsInstanceValid(band)) band.GuiInput -= OnInput;
        });
        return band;
    }

    // The names in a step are drawn as code in an answer is.
    private static RichTextLabel CreateText(ManualStepLine line, int fontSize)
    {
        var text = new RichTextLabel
        {
            BbcodeEnabled = false,
            FitContent = true,
            ScrollActive = false,
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        if (line.IsResumeStep) text.AddThemeFontOverride("normal_font", GodotFonts.SemiBold);
        text.AddThemeFontOverride("bold_font", GodotFonts.Bold);
        text.AddThemeFontOverride("italics_font", GodotFonts.Italic);
        text.AddThemeFontOverride("bold_italics_font", GodotFonts.BoldItalic);
        text.AddThemeFontOverride("mono_font", line.IsResumeStep ? GodotFonts.MonoBold : GodotFonts.Mono);
        foreach (var item in MarkdownTextNode.SizeItems) text.SetAppFontSize(item, fontSize);
        text.AddThemeColorOverride("default_color", WpfColors.TextPrimary);
        foreach (MarkdownRun run in line.Runs) MarkdownTextNode.AddRun(text, run);
        return text;
    }

    private static Label CreateCell(string text, Color color, int fontSize, Font? font)
    {
        var label = new Label { Text = text, MouseFilter = Control.MouseFilterEnum.Ignore, SizeFlagsVertical = Control.SizeFlags.ShrinkBegin };
        label.AddThemeColorOverride("font_color", color);
        label.SetAppFontSize(fontSize);
        if (font != null) label.AddThemeFontOverride("font", font);
        return label;
    }
}
