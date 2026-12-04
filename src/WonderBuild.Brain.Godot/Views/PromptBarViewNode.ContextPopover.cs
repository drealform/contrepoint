using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using Godot;
using WonderBuild.Brain.Godot.Common;
using WonderBuild.Brain.Godot.Effects;
using WonderBuild.Brain.Godot.Themes;
using WonderBuild.Core.Llm;
using WonderBuild.Presentation.Services;
using WonderBuild.Presentation.ViewModels;
using WonderBuild.Presentation.ViewModels.Components;

namespace WonderBuild.Brain.Godot.Views;

/// <summary>Context-window popover of the prompt bar.</summary>
public partial class PromptBarViewNode
{
    private Control? BuildContextWindowPopover()
    {
        if (_tokenBudget == null || _viewModel == null) return null;

        var panel = new PanelContainer { CustomMinimumSize = new Vector2(234, 0) };
        panel.AddThemeStyleboxOverride("panel", GodotStyleFactory.CreateBox(PopoverBg, PopoverBorder, 8, 14, 12));
        var stack = new VBoxContainer();
        stack.AddThemeConstantOverride("separation", 6);

        stack.AddChild(CreateMetricRow("Context window", PopoverTitle, GodotFonts.SemiBold, 12, _tokenBudget.ContextUsageDisplay ?? string.Empty, PopoverMuted, GodotFonts.Mono));
        stack.AddChild(CreateUsageBar((float)_tokenBudget.ProgressBarFillWidth));
        AppendSegmentBreakdown(stack, _viewModel.Composition);
        stack.AddChild(GodotStyleFactory.CreateDivider(PopoverDivider, 2, 0));
        stack.AddChild(CreateMetricRow("Prefix cache ratio", PopoverMuted, null, 11, _viewModel.Composition.CacheHitRatioDisplay, PopoverTitle, GodotFonts.MonoBold));
        if (_tokenBudget.HasProviderUsage)
        {
            stack.AddChild(CreateMetricRow("Usage limits", PopoverMuted, null, 11, _tokenBudget.ProviderUsageDisplay, GodotStyleFactory.ParseHex(_tokenBudget.ProviderUsageColor), GodotFonts.MonoBold));
        }

        panel.AddChild(stack);
        return panel;
    }

    private static Control CreateUsageBar(float fillWidth)
    {
        var track = new Panel { CustomMinimumSize = new Vector2(0, 6), MouseFilter = MouseFilterEnum.Ignore };
        track.AddThemeStyleboxOverride("panel", GodotStyleFactory.CreateBox(PopoverTrack, PopoverTrack, 3, 0, 0, 0));
        if (fillWidth > 0.0f)
        {
            var fill = new Panel { Position = Vector2.Zero, Size = new Vector2(fillWidth, 6), MouseFilter = MouseFilterEnum.Ignore };
            fill.AddThemeStyleboxOverride("panel", GodotStyleFactory.CreateBox(PopoverFill, PopoverFill, 3, 0, 0, 0));
            track.AddChild(fill);
        }

        return track;
    }

    private static void AppendSegmentBreakdown(VBoxContainer stack, PromptCompositionViewModel composition)
    {
        var segments = composition.Segments;
        for (int i = 0; i < segments.Count; i++)
        {
            var segment = segments[i];
            var row = CreateMetricRow(segment.Name, PopoverMuted, null, 11, segment.PercentOfTotal.ToString("0.#", CultureInfo.CurrentCulture) + "%", PopoverValue, GodotFonts.MonoBold);
            var dot = new Panel { CustomMinimumSize = new Vector2(7, 7), SizeFlagsVertical = SizeFlags.ShrinkCenter, MouseFilter = MouseFilterEnum.Ignore };
            Color tierColor = GodotStyleFactory.ParseHex(segment.TierColorHex);
            dot.AddThemeStyleboxOverride("panel", GodotStyleFactory.CreateBox(tierColor, tierColor, 4, 0, 0, 0));
            row.AddChild(dot);
            row.MoveChild(dot, 0);
            stack.AddChild(row);
        }

        stack.AddChild(CreateMetricRow("AST Outline", PopoverMuted, null, 11, composition.AstPercentDisplay, AstPercentColor, GodotFonts.MonoBold));
        stack.AddChild(CreateMetricRow("Context Files", PopoverMuted, null, 11, composition.FilesPercentDisplay, FilesPercentColor, GodotFonts.MonoBold));

        if (segments.Count == 0)
        {
            stack.AddChild(GodotStyleFactory.CreateLabel("Execute a prompt to inspect tier breakdown.", PopoverEmpty, 10, GodotFonts.Italic));
        }
    }

    private static HBoxContainer CreateMetricRow(string caption, Color captionColor, Font? captionFont, int captionSize, string value, Color valueColor, Font valueFont)
    {
        var row = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        row.AddThemeConstantOverride("separation", 8);
        var captionLabel = GodotStyleFactory.CreateLabel(caption, captionColor, captionSize, captionFont);
        captionLabel.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        captionLabel.ClipText = true;
        captionLabel.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        row.AddChild(captionLabel);
        var valueLabel = GodotStyleFactory.CreateLabel(value, valueColor, 11, valueFont);
        valueLabel.HorizontalAlignment = HorizontalAlignment.Right;
        row.AddChild(valueLabel);
        return row;
    }
}
