using WonderBuild.Brain.Godot.Views.Components;
using System.Collections.Generic;
using System.ComponentModel;
using System.Windows.Input;
using Godot;
using WonderBuild.Brain.Godot.Common;
using WonderBuild.Brain.Godot.Themes;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.Staging.ViewModels.Graph;

namespace WonderBuild.Brain.Godot.Views;

/// <summary>Small manuscript widgets: section headers, banners, prose segments, mutation pills and challenge cards.</summary>
public partial class LinearManuscriptViewNode
{
    private static Control WithBottomGap(Control content, int gap)
    {
        int extra = gap - SectionChildSpacing;
        if (extra <= 0) return content;

        var wrapper = new MarginContainer();
        wrapper.AddThemeConstantOverride("margin_bottom", extra);
        wrapper.AddChild(content);
        return wrapper;
    }

    private static Label CreateLabel(string? text, Color color, int fontSize, Font? font = null)
    {
        var label = new Label { Text = text ?? string.Empty, VerticalAlignment = VerticalAlignment.Center };
        label.AddThemeColorOverride("font_color", color);
        label.SetAppFontSize(fontSize);
        if (font != null)
        {
            label.AddThemeFontOverride("font", font);
        }
        return label;
    }

    private Control CreateSectionHeader(string title, Color titleColor, string subtitle, Color borderColor, int bottomGap)
    {
        var panel = new PanelContainer();
        panel.AddThemeStyleboxOverride("panel", new StyleBoxFlat
        {
            DrawCenter = false,
            BorderColor = borderColor,
            BorderWidthBottom = 1,
            ContentMarginBottom = 6
        });

        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", 12);
        row.AddChild(CreateLabel(title, titleColor, 14, GodotFonts.Bold));

        var subtitleLabel = CreateLabel(subtitle, MutedText(), 11);
        subtitleLabel.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        subtitleLabel.HorizontalAlignment = HorizontalAlignment.Right;
        subtitleLabel.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        row.AddChild(subtitleLabel);

        panel.AddChild(row);
        return WithBottomGap(panel, bottomGap);
    }

    private Control CreateQuestionBanner(string? userPrompt)
    {
        var panel = new PanelContainer();
        panel.AddThemeStyleboxOverride(
            "panel",
            GodotStyleFactory.CreateBadgeStyle(
                GodotStyleFactory.ParseHex(_palette.CardBackgroundHex),
                GodotStyleFactory.ParseHex(_palette.CardBorderColorHex).Darkened(0.2f),
                cornerRadius: 5,
                padX: 12,
                padY: 10));

        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", 8);

        var quote = CreateLabel("“", GodotStyleFactory.ParseHex(AccentLightHex), 18, GodotFonts.Bold);
        quote.VerticalAlignment = VerticalAlignment.Top;
        quote.SizeFlagsVertical = SizeFlags.ShrinkBegin;
        row.AddChild(quote);

        var prompt = CreateLabel(userPrompt, GodotStyleFactory.ParseHex(_palette.SecondaryTextHex), 13, GodotFonts.Italic);
        prompt.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        prompt.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        prompt.VerticalAlignment = VerticalAlignment.Top;
        prompt.EnableTextContextMenu();
        row.AddChild(prompt);

        panel.AddChild(row);
        return panel;
    }

    private Control CreateProseSegment(IResponseSegment seg, bool isError)
    {
        var color = GodotStyleFactory.ParseHex(isError ? AccentDangerHex : _palette.PrimaryTextHex);
        var label = CreateLabel(seg.Content, color, 13, isError ? GodotFonts.SemiBold : null);
        label.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        label.VerticalAlignment = VerticalAlignment.Top;
        label.AddThemeConstantOverride("line_spacing", 4);
        label.EnableTextContextMenu();

        if (seg is INotifyPropertyChanged inpc)
        {
            void OnSegmentPropertyChanged(object? sender, PropertyChangedEventArgs e)
            {
                if (!GodotObject.IsInstanceValid(label)) return;
                if (e.PropertyName is nameof(ITextResponseSegment.Markdown) or nameof(IResponseSegment.Content))
                {
                    label.Text = seg.Content;
                }
            }

            inpc.PropertyChanged += OnSegmentPropertyChanged;
            _contentTeardowns.Add(() => inpc.PropertyChanged -= OnSegmentPropertyChanged);
        }

        return label;
    }

    private Control CreateMutationPill(MutationVertex mut)
    {
        var pill = new PanelContainer
        {
            MouseFilter = MouseFilterEnum.Stop,
            MouseDefaultCursorShape = CursorShape.PointingHand,
            SizeFlagsVertical = SizeFlags.ShrinkCenter,
            TooltipText = BuildPillTooltip(mut)
        };

        var complexity = GodotStyleFactory.ParseHex(mut.ComplexityColorHex);
        pill.AddThemeStyleboxOverride(
            "panel",
            GodotStyleFactory.CreateBadgeStyle(WpfColors.ControlDarkBackground, complexity, cornerRadius: 3, padX: 6, padY: 2));

        var row = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        row.AddThemeConstantOverride("separation", 4);

        row.AddChild(CreatePillLabel(mut.ComplexityGlyph, complexity, 9, null));
        row.AddChild(CreatePillLabel(mut.SequenceDisplay, WpfColors.TextSecondary, 10, GodotFonts.MonoBold));

        var symbol = CreatePillLabel(mut.TargetSymbol, WpfColors.TextBright, 10, GodotFonts.Mono);
        GodotStyleFactory.FitLabelWidth(symbol, PillSymbolMaxWidth, padding: 1.0f);
        row.AddChild(symbol);

        var status = CreatePillLabel(mut.StatusGlyph, GodotStyleFactory.ParseHex(mut.StatusGlyphColorHex), 11, GodotFonts.Bold);
        row.AddChild(status);
        pill.AddChild(row);

        void OnPillGuiInput(InputEvent @event)
        {
            if (@event is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left })
            {
                pill.AcceptEvent();
                if (_mutationCards.TryGetValue(mut, out var card))
                {
                    SmoothScrollToControl(card);
                }
            }
        }

        void OnMutationPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (!GodotObject.IsInstanceValid(status)) return;
            status.Text = mut.StatusGlyph;
            status.AddThemeColorOverride("font_color", GodotStyleFactory.ParseHex(mut.StatusGlyphColorHex));
            pill.TooltipText = BuildPillTooltip(mut);
        }

        pill.GuiInput += OnPillGuiInput;
        mut.PropertyChanged += OnMutationPropertyChanged;
        _contentTeardowns.Add(() =>
        {
            mut.PropertyChanged -= OnMutationPropertyChanged;
            if (GodotObject.IsInstanceValid(pill))
            {
                pill.GuiInput -= OnPillGuiInput;
            }
        });

        var margin = new MarginContainer { MouseFilter = MouseFilterEnum.Ignore };
        margin.AddThemeConstantOverride("margin_left", 2);
        margin.AddThemeConstantOverride("margin_right", 2);
        margin.AddChild(pill);
        return margin;
    }

    private static Label CreatePillLabel(string? text, Color color, int fontSize, Font? font)
    {
        var label = CreateLabel(text, color, fontSize, font);
        label.MouseFilter = MouseFilterEnum.Ignore;
        return label;
    }

    private static string BuildPillTooltip(MutationVertex mut) =>
        $"{mut.SequenceDisplay} {mut.TargetSymbol} ({mut.Action})\nStatus: {mut.StatusDisplay} • Complexity: {mut.ChallengeLevel}" +
        (mut.HasKind ? $" • {mut.KindLabel}" : string.Empty);

    private Control CreateProseCard(string text, string borderHex)
    {
        var panel = new PanelContainer();
        panel.AddThemeStyleboxOverride(
            "panel",
            GodotStyleFactory.CreateBadgeStyle(
                GodotStyleFactory.ParseHex(_palette.CardBackgroundHex),
                GodotStyleFactory.ParseHex(borderHex),
                cornerRadius: 5,
                padX: 14,
                padY: 10));

        var lbl = CreateLabel(text, GodotStyleFactory.ParseHex(_palette.PrimaryTextHex), 12);
        lbl.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        lbl.EnableTextContextMenu();
        panel.AddChild(lbl);
        return panel;
    }

    private Control CreateChallengeRowCard(ChallengeVertex ch)
    {
        var panel = new PanelContainer();
        panel.AddThemeStyleboxOverride(
            "panel",
            GodotStyleFactory.CreateBadgeStyle(
                GodotStyleFactory.ParseHex("#1E1418"),
                GodotStyleFactory.ParseHex(DefenseHubBorderHex),
                cornerRadius: 5,
                padX: 12,
                padY: 8));

        var vbox = new VBoxContainer();
        vbox.AddThemeConstantOverride("separation", 4);

        var header = new HBoxContainer();
        header.AddThemeConstantOverride("separation", 6);

        var title = CreateLabel($"[{ch.Severity}] {ch.DisplayTitle}", GodotStyleFactory.ParseHex(DefenseHubHeaderHex), 12, GodotFonts.Bold);
        title.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        title.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        title.EnableTextContextMenu();
        header.AddChild(title);

        if (ch.ShowsPassToTasks && ch.TogglePassToTasksCommand != null)
        {
            header.AddChild(CreateChallengePassToTasksPill(ch));
        }

        if (ch.SparCommand != null)
        {
            var spar = CreatePlanTaskButton(ch.SparLabel, () =>
            {
                if (ch.SparCommand.CanExecute(null)) ch.SparCommand.Execute(null);
            }).WithAutomationId("LinearCodex.Challenge.PushBack", ch.SparLabel);
            spar.SizeFlagsVertical = SizeFlags.ShrinkCenter;
            _contentTeardowns.Add(new HealthCommandBinding(spar, ch.SparCommand, null).Dispose);
            header.AddChild(spar);
        }

        var desc = CreateLabel(ch.Description, GodotStyleFactory.ParseHex("#CBD5E1"), 11);
        desc.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        desc.EnableTextContextMenu();

        vbox.AddChild(header);
        vbox.AddChild(desc);
        panel.AddChild(vbox);
        return panel;
    }

    private Button CreateChallengePassToTasksPill(ChallengeVertex ch)
    {
        var pill = new Button
        {
            Text = ch.PassToTasksLabel,
            TooltipText = ch.PassToTasksTooltip,
            FocusMode = FocusModeEnum.None,
            CustomMinimumSize = new Vector2(0, 22),
            SizeFlagsVertical = SizeFlags.ShrinkCenter,
            Visible = ch.ShowsPassToTasks
        }.WithAutomationId("LinearCodex.Challenge.PassToTasks");
        pill.SetAppFontSize(10);
        ApplyPassToTasksPillStyle(pill, ch.IsPassedToTasks);

        void OnPressed()
        {
            if (ch.TogglePassToTasksCommand?.CanExecute(null) == true) ch.TogglePassToTasksCommand.Execute(null);
        }

        void OnChallengeChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (!GodotObject.IsInstanceValid(pill)) return;
            if (e.PropertyName is not (nameof(ChallengeVertex.IsPassedToTasks)
                or nameof(ChallengeVertex.PassToTasksLabel)
                or nameof(ChallengeVertex.PassToTasksTooltip)
                or nameof(ChallengeVertex.ShowsPassToTasks)))
            {
                return;
            }

            pill.Text = ch.PassToTasksLabel;
            pill.TooltipText = ch.PassToTasksTooltip;
            pill.Visible = ch.ShowsPassToTasks;
            ApplyPassToTasksPillStyle(pill, ch.IsPassedToTasks);
        }

        pill.Pressed += OnPressed;
        ch.PropertyChanged += OnChallengeChanged;
        _contentTeardowns.Add(new HealthCommandBinding(pill, ch.TogglePassToTasksCommand!, null).Dispose);
        _contentTeardowns.Add(() =>
        {
            ch.PropertyChanged -= OnChallengeChanged;
            if (GodotObject.IsInstanceValid(pill)) pill.Pressed -= OnPressed;
        });
        return pill;
    }

    private static void ApplyPassToTasksPillStyle(Button pill, bool on)
    {
        const int radius = 11;
        var background = on ? WpfColors.AccentSuccess : new Color(0, 0, 0, 0);
        var border = on ? WpfColors.AccentSuccess : WpfColors.BorderMuted;
        var foreground = on ? WpfColors.CanvasBackground : WpfColors.TextPrimary;
        GodotStyleFactory.ApplyButtonStates(
            pill,
            GodotStyleFactory.CreateBox(background, border, radius, 10, 1, 1),
            GodotStyleFactory.CreateBox(on ? background.Lightened(0.08f) : background, WpfColors.AccentSuccess, radius, 10, 1, 1),
            GodotStyleFactory.CreateBox(on ? background.Darkened(0.12f) : WpfColors.AccentSuccess.Darkened(0.6f), WpfColors.AccentSuccess, radius, 10, 1, 1),
            GodotStyleFactory.CreateBox(background, border, radius, 10, 1, 1),
            foreground,
            on ? foreground : WpfColors.TextBright,
            foreground,
            on ? GodotFonts.Bold : GodotFonts.SemiBold);
    }

    private Control CreateAlternativeBanner(AlternativeVertex alt)
    {
        var panel = new PanelContainer();
        panel.AddThemeStyleboxOverride(
            "panel",
            GodotStyleFactory.CreateBadgeStyle(
                GodotStyleFactory.ParseHex("#0F172A"),
                GodotStyleFactory.ParseHex(alt.IsSelected ? _palette.SecondaryAccentHex : AlternativesHubBorderHex),
                cornerRadius: 6,
                padX: 14,
                padY: 10));

        var vbox = new VBoxContainer();
        vbox.AddThemeConstantOverride("separation", 4);

        var title = CreateLabel(
            $"{(alt.IsRecommended ? "★ RECOMMENDED • " : string.Empty)}{alt.Title}",
            GodotStyleFactory.ParseHex(_palette.PrimaryTextHex),
            13,
            GodotFonts.Bold);
        title.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        title.EnableTextContextMenu();
        vbox.AddChild(title);

        if (!string.IsNullOrWhiteSpace(alt.Description))
        {
            var desc = CreateLabel(alt.Description, GodotStyleFactory.ParseHex(_palette.SecondaryTextHex), 11);
            desc.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            desc.EnableTextContextMenu();
            vbox.AddChild(desc);
        }

        panel.AddChild(vbox);
        return panel;
    }
}
