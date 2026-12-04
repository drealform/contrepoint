using WonderBuild.Presentation.Architecture.Graph;
using WonderBuild.Brain.Godot.Views.Components;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using Godot;
using QuikGraph;
using WonderBuild.Brain.Godot.Common;
using WonderBuild.Brain.Godot.Effects;
using WonderBuild.Brain.Godot.Themes;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.Models;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.Common;
using WonderBuild.Presentation.Staging.Common;
using WonderBuild.Presentation.Staging.ViewModels.Components;
using WonderBuild.Presentation.Staging.ViewModels.Graph;

namespace WonderBuild.Brain.Godot.Views;

/// <summary>
/// Card builders for ask-response vertices.
/// </summary>
public partial class StagingGraphViewNode
{
    private Control BuildAskCard(AskResponseVertex ask, CelestialThemeDescriptor palette, StagingGraphBrushSet brushes, float minWidth)
    {
        var border = ask.IsError ? brushes.AccentDanger : (ask.IsRead ? brushes.AccentSuccess : brushes.AccentPrimary);
        float thickness = !ask.IsError && ask.IsRead ? 3.5f : 2.0f;
        var card = CreatePlateCard(palette, brushes, Math.Max(minWidth, 560f), brushes.SurfaceBackground, border, thickness, 14, 14, ask.IsRead);
        var vbox = CreateCardVBox(card);

        vbox.AddChild(BuildAskHeader(ask, brushes));

        if (!string.IsNullOrWhiteSpace(ask.UserPrompt))
        {
            var callout = CreateInsetPanel(brushes, brushes.CanvasBackground, brushes.BorderDark, 10, 8);
            var calloutRow = new HBoxContainer { MouseFilter = MouseFilterEnum.Pass };
            calloutRow.AddThemeConstantOverride("separation", 6);
            var quote = StagingGraphStyleKit.CreateLabel("“", brushes.AccentLight, 16, GodotFonts.Bold);
            quote.VerticalAlignment = VerticalAlignment.Top;
            calloutRow.AddChild(quote);
            var prompt = CreateWrappedLabel(ask.UserPrompt, brushes.TextSecondary, 11, GodotFonts.Italic);
            prompt.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            prompt.AddThemeConstantOverride("line_spacing", 3);
            calloutRow.AddChild(prompt);
            callout.AddChild(calloutRow);
            vbox.AddChild(callout);
        }

        foreach (var seg in ask.Segments)
        {
            if (seg is ICodeResponseSegment codeSeg)
            {
                AddAskCodeSegment(vbox, codeSeg, palette, brushes, minWidth);
            }
            else
            {
                AddAskTextSegment(vbox, seg, ask, brushes);
            }
        }

        SubscribeVertexRefresh(ask);
        return card;
    }

    private PanelContainer BuildAskHeader(AskResponseVertex ask, StagingGraphBrushSet brushes)
    {
        var accent = ask.IsError ? brushes.AccentDanger : brushes.AccentLight;
        var (cartouche, row) = CreateCartoucheRow(brushes);
        row.AddChild(StagingGraphStyleKit.CreateLabel(ask.IsError ? "⚠" : "🕮", accent, 13));
        row.AddChild(StagingGraphStyleKit.CreateLabel(ask.QueryTitle, accent, 12, GodotFonts.Bold));
        if (!string.IsNullOrWhiteSpace(ask.ModelName))
        {
            row.AddChild(StagingGraphStyleKit.CreateLabel($"({ask.ModelName})", brushes.TextMuted, 11));
        }

        row.AddChild(new Control { SizeFlagsHorizontal = SizeFlags.ExpandFill, MouseFilter = MouseFilterEnum.Pass });

        if (ask.HasAttachedFiles)
        {
            row.AddChild(StagingGraphStyleKit.CreateMetaChipLabel(ask.AttachedFilesSummary, brushes.AskAttachmentChipBorder, brushes.AccentLight, 10, GodotFonts.Mono));
        }

        if (!string.IsNullOrWhiteSpace(ask.LatencyDisplay))
        {
            row.AddChild(StagingGraphStyleKit.CreateLabel(ask.LatencyDisplay, brushes.TextMuted, 10, GodotFonts.Mono));
        }

        if (!string.IsNullOrWhiteSpace(ask.TokensDisplay))
        {
            row.AddChild(StagingGraphStyleKit.CreateLabel(ask.TokensDisplay, brushes.Starlight, 10, GodotFonts.Mono));
        }

        var copyAll = CreateCommandButton("Copy All", ask.CopyFullResponseCommand, null, HeaderButtonHeight, 10).WithAutomationId("Graph.Ask.CopyResponse");
        copyAll.TooltipText = "Copy entire consultation text to clipboard";
        StagingGraphStyleKit.ApplySecondaryButton(copyAll, brushes, 8, 1);
        LineIconTextures.SetButtonIcon(copyAll, LineIcons.Folios, 11);
        row.AddChild(copyAll);
        return cartouche;
    }

    private void AddAskTextSegment(VBoxContainer vbox, IResponseSegment seg, AskResponseVertex ask, StagingGraphBrushSet brushes)
    {
        bool isError = ask.IsError || seg is ITextResponseSegment { IsError: true };
        string ResolveText() => seg is ITextResponseSegment textSeg ? textSeg.Markdown : seg.Content;

        var responseLabel = CreateWrappedLabel(
            ResolveText(),
            isError ? brushes.AccentDanger : brushes.TextPrimary,
            12,
            isError ? GodotFonts.SemiBold : null);
        responseLabel.AddThemeConstantOverride("line_spacing", 5);
        vbox.AddChild(responseLabel);

        if (seg is INotifyPropertyChanged inpc)
        {
            void OnSegmentChanged(object? sender, PropertyChangedEventArgs e)
            {
                if (GodotObject.IsInstanceValid(responseLabel) &&
                    (e.PropertyName == nameof(ITextResponseSegment.Markdown) || e.PropertyName == nameof(IResponseSegment.Content)))
                {
                    responseLabel.Text = ResolveText();
                }
            }

            inpc.PropertyChanged += OnSegmentChanged;
            _cardTeardowns.Add(() => inpc.PropertyChanged -= OnSegmentChanged);
        }
    }

    private void AddAskCodeSegment(VBoxContainer vbox, ICodeResponseSegment codeSeg, CelestialThemeDescriptor palette, StagingGraphBrushSet brushes, float minWidth)
    {
        var headerRow = new HBoxContainer { MouseFilter = MouseFilterEnum.Pass };
        var langLabel = StagingGraphStyleKit.CreateLabel($"{codeSeg.LanguageBadge} • {codeSeg.LineCountDisplay}", brushes.CodeIdentifier, 10, GodotFonts.Mono);
        langLabel.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        headerRow.AddChild(langLabel);

        var copyCodeBtn = new Button { Text = "Copy Code", CustomMinimumSize = new Vector2(0, HeaderButtonHeight) };
        copyCodeBtn.SetAppFontSize(10);
        StagingGraphStyleKit.ApplySecondaryButton(copyCodeBtn, brushes, 6, 1);
        LineIconTextures.SetButtonIcon(copyCodeBtn, LineIcons.Folios, 11);
        WirePressed(copyCodeBtn, () => _ = codeSeg.CopyToClipboardAsync());
        headerRow.AddChild(copyCodeBtn);
        vbox.AddChild(headerRow);

        var highlighter = new GodotColorCodeHighlighter();
        highlighter.ConfigureForTokens(codeSeg.Tokens, codeSeg.Code, codeSeg.Language, palette.Theme);

        var codeBox = new CodeEdit
        {
            Text = codeSeg.Code,
            Editable = false,
            CustomMinimumSize = new Vector2(Math.Max(minWidth, 560f) - 28, 120),
            GuttersDrawLineNumbers = true,
            SyntaxHighlighter = highlighter
        };
        codeBox.SetAppFontSize(11);
        GodotStyleFactory.ApplyCodeEditTheme(codeBox);
        var editorBox = StagingGraphStyleKit.CreateInset(brushes, brushes.CodeEditorBackground, brushes.CodeEditorBorder, 6, 6);
        codeBox.AddThemeStyleboxOverride("normal", editorBox);
        codeBox.AddThemeStyleboxOverride("read_only", editorBox);
        codeBox.AddThemeColorOverride("background_color", brushes.CodeEditorBackground);
        codeBox.AddThemeFontOverride("font", GodotFonts.Mono);
        codeBox.EnableTextContextMenu();
        vbox.AddChild(codeBox);
    }
}
