using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using Godot;
using WonderBuild.Brain.Godot.Effects;
using WonderBuild.Brain.Godot.Themes;
using WonderBuild.Brain.Godot.Views.Components;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.Llm;
using WonderBuild.Presentation.Common;
using WonderBuild.Presentation.ViewModels.Components;

namespace WonderBuild.Brain.Godot.Views;

public partial class TaskStripViewNode
{
    /// <summary>
    /// System font set for the WPF TaskStrip glyph typography (Segoe UI); monospace faces come from GodotFonts.
    /// </summary>
    private static class TaskStripFonts
    {
        public static Font UiBold => GodotFonts.Bold;
        public static Font Ui => GodotFonts.Ui;
    }

    /// <summary>
    /// Custom vector control for a single 160px task column in either Expanded (172px alternating)
    /// or Collapsed (58px compact single-line) mode. All text is shaped and measured in
    /// <see cref="RefreshVisuals"/>; <see cref="_Draw"/> only mutates cached styles and issues draw calls.
    /// </summary>
    private sealed partial class TaskTimelineItemNode : Control
    {
        private const float Cx = TaskItemWidth * 0.5f;
        private const float TitleMaxWidth = 155.0f;
        private const float CircleRadius = 27.0f;
        private const float StatusRowHeight = 20.0f;
        private const float CompactPillHeight = 22.0f;
        private const float CompactPillTop = 3.0f;
        private const float DecoratorStrokeWidth = 1.2f;
        private const float DecoratorDash = 6.0f;
        private const float DecoratorGap = 2.4f;

        private const int SequenceFontSize = 14;
        private const int StatusGlyphFontSize = 15;
        private const int ProgressFontSize = 14;
        private const int TitleFontSize = 11;
        private const int CompactTitleFontSize = 10;
        private const int RectSequenceFontSize = 12;
        private const int RectGlyphFontSize = 11;
        private const int RectBadgeFontSize = 9;
        private const int CompactSeqFontSize = 12;
        private const int CompactBulletFontSize = 10;
        private const int CompactGlyphFontSize = 13;
        private const int CompactProgressFontSize = 12;
        private const int CompactTypeGlyphFontSize = 11;
        private const int CompactTypeBadgeFontSize = 10;
        private const int CompactStatusFontSize = 12;

        private const string BookGlyph = "🕮";
        private const string BulletGlyph = "•";

        private static Color AxisMaskColor => WpfColors.SurfaceBackground;
        private static Color NodeBgColor => WpfColors.PanelBackground;
        private static Color NodeHoverBgColor => WpfColors.SecondaryButtonHover;
        private static Color NodeSelectedBgColor => WpfColors.SecondaryButtonPressed;
        private static Color SeqBackdropColor => new(WpfColors.SurfaceBackground, 0.8f);
        private static Color SeqShadowColor => new(WpfColors.SurfaceBackground, 0.85f);
        private static Color ProgressBadgeBgColor => WpfColors.PanelBackground;
        private static Color SpineColor => new(StagingGraphBrushSet.Get(WpfColors.CurrentTheme).TaskStripAccent, 0.55f);
        private static Color RectShadowColor => new(StagingGraphBrushSet.Get(WpfColors.CurrentTheme).TaskStripGlow, 0.25f);
        private static Color TitleColor => StagingGraphBrushSet.Get(WpfColors.CurrentTheme).TaskStripLabel;
        private static Color TitleSelectedColor => StagingGraphBrushSet.Get(WpfColors.CurrentTheme).TaskStripLabelSelected;
        private static Color CompactTitleSelectedColor => StagingGraphBrushSet.Get(WpfColors.CurrentTheme).TaskStripLabelSelected;
        private static Color CompactTitleHoverColor => StagingGraphBrushSet.Get(WpfColors.CurrentTheme).TaskStripLabelHover;
        private static Color PillBgColor => WpfColors.PanelBackground;
        private static Color PillHoverBgColor => WpfColors.SecondaryButtonHover;
        private static Color PillSelectedBgColor => WpfColors.SecondaryButtonPressed;
        private static Color PillBorderColor => WpfColors.BorderMuted;
        private static Color PillHoverBorderColor => WpfColors.AccentPrimary;
        private static Color BulletColor => StagingGraphBrushSet.Get(WpfColors.CurrentTheme).TaskStripLabelSeparator;

        private readonly TaskTabViewModel _tab;
        private readonly bool _isCollapsed;
        private readonly Vector2[] _polygonCache = new Vector2[160];
        private readonly TextParagraph _titleParagraph = new();
        private readonly TextLine _compactTitleLine = new();
        private readonly TextLine _compactTitleLineBold = new();
        private readonly StyleBoxFlat _seqBackdropStyle;
        private readonly StyleBoxFlat _progressBadgeStyle;
        private readonly StyleBoxFlat _rectStyle;
        private readonly StyleBoxFlat _pillStyle;

        private DecoratorCanvasModel _decoratorModel;
        private DecoratorCanvasModel _coronaModel;
        private IReadOnlyList<PlanCornerMark> _planCornerMarks = Array.Empty<PlanCornerMark>();
        private Color[] _planBeadColors = Array.Empty<Color>();
        private bool _isDecoratorDashed;
        private bool _isHovered;
        private NodeShape _shape;

        private Color _complexityColor;
        private Color _statusColor;
        private Color _decoratorColor;
        private Color _coronaColor;

        private string _sequenceText = string.Empty;
        private string _statusGlyph = "◈";
        private string _progressText = "—";
        private string _stateBadgeText = "ASK";
        private string _promptTypeGlyph = string.Empty;
        private string _promptTypeBadge = string.Empty;

        private float _statusGlyphWidth;
        private float _progressWidth;
        private float _titleParagraphHeight;
        private float _rectGlyphWidth;
        private float _rectSeqWidth;
        private float _hexBadgeWidth;
        private float _compactSeqWidth;
        private float _compactBulletWidth;
        private float _compactGlyphWidth;
        private float _compactProgressWidth;
        private float _compactTypeGlyphWidth;
        private float _compactTypeBadgeWidth;
        private float _compactStatusWidth;

        public TaskTimelineItemNode(TaskTabViewModel tab, bool isCollapsed)
        {
            _tab = tab ?? throw new ArgumentNullException(nameof(tab));
            _isCollapsed = isCollapsed;

            float height = isCollapsed ? CollapsedViewportHeight : ExpandedViewportHeight;
            CustomMinimumSize = new Vector2(TaskItemWidth, height);
            Size = new Vector2(TaskItemWidth, height);
            MouseDefaultCursorShape = CursorShape.PointingHand;

            _seqBackdropStyle = CreateRoundedStyle(3);
            _progressBadgeStyle = CreateRoundedStyle(3);
            _rectStyle = CreateRoundedStyle(6);
            _pillStyle = CreateRoundedStyle(4);

            _titleParagraph.Width = TitleMaxWidth;
            _titleParagraph.Alignment = HorizontalAlignment.Center;
            _titleParagraph.MaxLinesVisible = 2;
            _titleParagraph.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;

            ConfigureCompactLine(_compactTitleLine);
            ConfigureCompactLine(_compactTitleLineBold);

            RefreshVisualState();

            MouseEntered += OnMouseEntered;
            MouseExited += OnMouseExited;
        }

        public override void _ExitTree()
        {
            MouseEntered -= OnMouseEntered;
            MouseExited -= OnMouseExited;
            base._ExitTree();
        }

        public void RefreshVisuals()
        {
            RefreshVisualState();
            QueueRedraw();
        }

        private static StyleBoxFlat CreateRoundedStyle(int radius)
        {
            return new StyleBoxFlat
            {
                CornerRadiusTopLeft = radius,
                CornerRadiusTopRight = radius,
                CornerRadiusBottomLeft = radius,
                CornerRadiusBottomRight = radius,
                AntiAliasing = true
            };
        }

        private static void ConfigureCompactLine(TextLine line)
        {
            line.Width = TitleMaxWidth;
            line.Alignment = HorizontalAlignment.Center;
            line.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        }

        [MemberNotNull(nameof(_decoratorModel), nameof(_coronaModel))]
        private void RefreshVisualState()
        {
            var settings = UserSettingsManager.Instance.Current;
            _decoratorModel = TaskCircleDecoratorEngine.CalculateDecorator(_tab, settings.TaskCircleDecorator);
            _coronaModel = TaskCircleDecoratorEngine.CalculateCorona(_tab, settings.EnableTelemetryCorona);
            _planCornerMarks = _tab.IsPlanHead ? _tab.PlanCornerMarks : Array.Empty<PlanCornerMark>();
            _planBeadColors = _planCornerMarks.Select(m => GodotStyleFactory.ParseHex(m.BeadColorHex)).ToArray();
            _isDecoratorDashed = TaskCircleDecoratorEngine.IsDashedStyle(settings.TaskCircleDecorator);
            Modulate = _tab.IsReplacedRun ? new Color(1f, 1f, 1f, 0.55f) : Colors.White; // a replaced plan task run is muted

            _seqBackdropStyle.BgColor = SeqBackdropColor;
            _progressBadgeStyle.BgColor = ProgressBadgeBgColor;
            _complexityColor = GodotStyleFactory.ParseHex(_tab.ComplexityColorHex);
            _statusColor = GodotStyleFactory.ParseHex(_tab.StatusColorHex);
            _decoratorColor = GodotStyleFactory.WithAlpha(_tab.DecoratorColorHex, 0.85f);
            _coronaColor = GodotStyleFactory.WithAlpha(_tab.CoronaColorHex, 0.65f);
            _shape = _tab.PromptType switch
            {
                PromptType.Plan => NodeShape.Hexagon,
                PromptType.Bug => NodeShape.Butterfly,
                PromptType.Ask => NodeShape.Rect,
                _ => NodeShape.Circle
            };

            _sequenceText = _tab.Sequence.ToString("D2");
            _statusGlyph = string.IsNullOrEmpty(_tab.StatusGlyph) ? "◈" : _tab.StatusGlyph;
            _progressText = string.IsNullOrWhiteSpace(_tab.ProgressText) ? "—" : _tab.ProgressText;
            _stateBadgeText = string.IsNullOrEmpty(_tab.StateBadgeText) ? "ASK" : _tab.StateBadgeText;
            _promptTypeGlyph = _tab.PromptTypeGlyph ?? string.Empty;
            _promptTypeBadge = _tab.PromptTypeBadge ?? string.Empty;

            TooltipText = $"#{_sequenceText} {_tab.Title}\nStatus: {_tab.StateBadgeText} ({_tab.MutationProgressText})"
                + (_tab.IsPlanMember ? "\nPart of a plan: ⬢ opens the plan" : string.Empty)
                + (_tab.IsStale ? "\nStale: a task it depends on changed after it ran\n" + _tab.StaleReason : string.Empty)
                + (_tab.IsReplacedRun ? "\nReplaced: no longer its plan task's current run; its changes were dropped" : string.Empty)
                + (_tab.IsCommitReverted ? $"\nReverted: the commit holding its changes was undone by {_tab.RevertedByCommit}" : string.Empty);

            ShapeTitles();
            MeasureGlyphs();
        }

        private void ShapeTitles()
        {
            string title = _tab.TelemetryTitle ?? string.Empty;

            _titleParagraph.Clear();
            _titleParagraph.AddString(title, GodotFonts.MonoSemiBold, GodotFontSizes.Size(TitleFontSize));
            _titleParagraphHeight = 0f;
            int visibleLines = Math.Min(_titleParagraph.GetLineCount(), _titleParagraph.MaxLinesVisible);
            for (int i = 0; i < visibleLines; i++)
            {
                _titleParagraphHeight += _titleParagraph.GetLineSize(i).Y;
            }

            _compactTitleLine.Clear();
            _compactTitleLine.AddString(title, GodotFonts.MonoSemiBold, GodotFontSizes.Size(CompactTitleFontSize));
            _compactTitleLineBold.Clear();
            _compactTitleLineBold.AddString(title, GodotFonts.MonoBold, GodotFontSizes.Size(CompactTitleFontSize));
        }

        private void MeasureGlyphs()
        {
            _statusGlyphWidth = Measure(TaskStripFonts.UiBold, _statusGlyph, GodotFontSizes.Size(StatusGlyphFontSize));
            _progressWidth = Measure(TaskStripFonts.UiBold, _progressText, GodotFontSizes.Size(ProgressFontSize));
            _rectGlyphWidth = Measure(TaskStripFonts.Ui, BookGlyph, GodotFontSizes.Size(RectGlyphFontSize));
            _rectSeqWidth = Measure(GodotFonts.MonoBold, _sequenceText, GodotFontSizes.Size(RectSequenceFontSize));
            _hexBadgeWidth = Measure(TaskStripFonts.UiBold, _stateBadgeText, GodotFontSizes.Size(HexBadgeFontSize)) + 4.0f;

            _compactSeqWidth = Measure(GodotFonts.MonoBold, _sequenceText, GodotFontSizes.Size(CompactSeqFontSize));
            _compactBulletWidth = Measure(TaskStripFonts.Ui, BulletGlyph, GodotFontSizes.Size(CompactBulletFontSize));
            _compactGlyphWidth = Measure(TaskStripFonts.UiBold, _statusGlyph, GodotFontSizes.Size(CompactGlyphFontSize));
            _compactProgressWidth = Measure(TaskStripFonts.UiBold, _progressText, GodotFontSizes.Size(CompactProgressFontSize));
            _compactTypeGlyphWidth = Measure(TaskStripFonts.Ui, _promptTypeGlyph, GodotFontSizes.Size(CompactTypeGlyphFontSize));
            _compactTypeBadgeWidth = Measure(TaskStripFonts.UiBold, _promptTypeBadge, GodotFontSizes.Size(CompactTypeBadgeFontSize));
            _compactStatusWidth = Measure(TaskStripFonts.UiBold, _statusGlyph, GodotFontSizes.Size(CompactStatusFontSize));
        }

        private static float Measure(Font font, string text, int size) =>
            string.IsNullOrEmpty(text) ? 0f : font.GetStringSize(text, HorizontalAlignment.Left, -1, size).X;

        private static float Baseline(Font font, int size, float top, float height) =>
            top + (height + font.GetAscent(size) - font.GetDescent(size)) * 0.5f;

        private void OnMouseEntered()
        {
            _isHovered = true;
            QueueRedraw();
        }

        private void OnMouseExited()
        {
            _isHovered = false;
            QueueRedraw();
        }

        public override void _Draw()
        {
            if (_isCollapsed)
            {
                DrawCollapsedCompactNode();
            }
            else
            {
                DrawExpandedAlternatingNode();
            }

            DrawPlanGroup();
        }
    }
}
