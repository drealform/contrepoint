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
using WonderBuild.Core.Models;
using WonderBuild.Presentation.Common;

namespace WonderBuild.Brain.Godot.Views;

/// <summary>Drawing of the bug butterfly, the collapsed pill and the decorator primitives.</summary>
public partial class TaskStripViewNode
{
    /// <summary>Drawing of the bug butterfly, the collapsed pill and the decorator primitives.</summary>
    private sealed partial class TaskTimelineItemNode
    {
        // --- Bug butterfly (the same figure as WPF's TaskBugButterflyNodeStyle, both from ButterflyGeometry) ---

        private const int ButterflyArcSegments = 40;
        private static readonly ButterflyFigure Butterfly = ButterflyGeometry.Create(0, 0, 1);
        private static readonly ButterflyFigure MiniButterfly = ButterflyGeometry.Create(0, 0, ButterflyGeometry.MiniScale);
        private static readonly float MiniButterflyWidth =
            (float)((ButterflyGeometry.Right - ButterflyGeometry.Left) * ButterflyGeometry.MiniScale);
        private static Color ButterflyTearColor => StagingGraphBrushSet.Get(WpfColors.CurrentTheme).TaskStripFailed;

        private static Vector2 At(Vector2 offset, CirclePrimitive c) => offset + new Vector2((float)c.CenterX, (float)c.CenterY);

        private static Vector2 From(Vector2 offset, LinePrimitive l) => offset + new Vector2((float)l.X1, (float)l.Y1);

        private static Vector2 To(Vector2 offset, LinePrimitive l) => offset + new Vector2((float)l.X2, (float)l.Y2);

        private static Vector2[] Points(Vector2 offset, PolygonPrimitive polygon)
        {
            var points = new Vector2[polygon.Points.Count];
            for (int i = 0; i < points.Length; i++)
            {
                points[i] = offset + new Vector2((float)polygon.Points[i].X, (float)polygon.Points[i].Y);
            }

            return points;
        }

        /// <summary>
        /// A bug's tab: a butterfly with the task circle's fills, hover and selection and a soft glow in the decorator
        /// colour. Its wings show the run: eyespot rings while running, filled when done, a tear when it failed.
        /// </summary>
        private void DrawButterflyNode(Vector2 center)
        {
            bool selected = _tab.IsSelected;
            Color bg = selected ? NodeSelectedBgColor : (_isHovered ? NodeHoverBgColor : NodeBgColor);
            float stroke = selected ? 2.0f : (_isHovered ? 1.5f : 0.9f);
            var glow = new Color(_decoratorColor.R, _decoratorColor.G, _decoratorColor.B, selected ? 0.3f : 0.15f);

            foreach (var wing in Butterfly.LowerWings.Concat(Butterfly.UpperWings))
            {
                DrawCircle(At(center, wing), (float)wing.Radius + 3.0f, glow);
            }

            DrawButterflyWings(Butterfly.LowerWings, center, bg, stroke);
            DrawButterflyWings(Butterfly.UpperWings, center, bg, stroke);

            switch (_tab.Status)
            {
                case TaskRunStatus.Completed:
                    var fill = new Color(_statusColor.R, _statusColor.G, _statusColor.B, 0.35f);
                    foreach (var inner in Butterfly.InnerWings) DrawCircle(At(center, inner), (float)inner.Radius, fill);
                    break;
                case TaskRunStatus.Running:
                    foreach (var spot in Butterfly.Eyespots)
                    {
                        DrawArc(At(center, spot), (float)spot.Radius, 0f, Mathf.Tau, 24, _statusColor, 1.6f, true);
                    }
                    break;
                case TaskRunStatus.Failed:
                    DrawLine(From(center, Butterfly.Tear), To(center, Butterfly.Tear), ButterflyTearColor, 1.6f, true);
                    break;
            }

            // Body and antennae, solid.
            DrawColoredPolygon(Points(center, Butterfly.Body), _complexityColor);
            foreach (var antenna in Butterfly.Antennae) DrawLine(From(center, antenna), To(center, antenna), _complexityColor, 1.3f, true);

            // The sequence number over the body, as on the task circle.
            var font = GodotFonts.MonoBold;
            int sequenceSize = GodotFontSizes.Size(SequenceFontSize);
            var pos = new Vector2(center.X - 20.0f, Baseline(font, sequenceSize, center.Y - 8.0f, 16.0f));
            DrawStringOutline(font, pos, _sequenceText, HorizontalAlignment.Center, 40.0f, sequenceSize, 3, SeqShadowColor);
            DrawString(font, pos, _sequenceText, HorizontalAlignment.Center, 40.0f, sequenceSize, WpfColors.TextBright);
        }

        private void DrawButterflyWings(IReadOnlyList<CirclePrimitive> wings, Vector2 offset, Color bg, float stroke)
        {
            foreach (var wing in wings)
            {
                var at = At(offset, wing);
                DrawCircle(at, (float)wing.Radius, bg);
                DrawArc(at, (float)wing.Radius, 0f, Mathf.Tau, ButterflyArcSegments, _complexityColor, stroke, true);
            }
        }

        /// <summary>The small butterfly in a collapsed pill: stroked wings, the body as a line. Returns the x after it.</summary>
        private float DrawMiniButterfly(float x, float top, float height)
        {
            float centerY = top + height * 0.5f
                - (float)((ButterflyGeometry.Top + ButterflyGeometry.Bottom) * 0.5 * ButterflyGeometry.MiniScale);
            var offset = new Vector2(x + MiniButterflyWidth * 0.5f, centerY);
            foreach (var wing in MiniButterfly.LowerWings.Concat(MiniButterfly.UpperWings))
            {
                DrawArc(At(offset, wing), (float)wing.Radius, 0f, Mathf.Tau, 20, _complexityColor, 1.2f, true);
            }

            DrawLine(From(offset, MiniButterfly.Spine), To(offset, MiniButterfly.Spine), _complexityColor, 1.5f, true);
            foreach (var antenna in MiniButterfly.Antennae) DrawLine(From(offset, antenna), To(offset, antenna), _complexityColor, 1.0f, true);
            return x + MiniButterflyWidth;
        }

        // A task's type mark in a collapsed pill: a small circle in its complexity colour, as the expanded task node
        // (WPF's CompactTaskCircle).
        private const float CompactTaskCircleWidth = 10.0f;

        /// <summary>The small circle that marks a task in a collapsed pill. Returns the x after it.</summary>
        private float DrawCompactTaskCircle(float x, float top, float height)
        {
            var center = new Vector2(x + CompactTaskCircleWidth * 0.5f, top + height * 0.5f);
            DrawArc(center, CompactTaskCircleWidth * 0.5f - 0.6f, 0f, Mathf.Tau, 24, _complexityColor, 1.2f, true);
            return x + CompactTaskCircleWidth;
        }

        private void DrawStatusAndProgressRow(float top)
        {
            float badgeW = Math.Max(24.0f, _progressWidth + 12.0f);
            const float gap = 6.0f;
            float totalW = _statusGlyphWidth + gap + badgeW;
            float startX = Cx - totalW * 0.5f;

            int glyphSize = GodotFontSizes.Size(StatusGlyphFontSize);
            DrawString(
                TaskStripFonts.UiBold,
                new Vector2(startX, Baseline(TaskStripFonts.UiBold, glyphSize, top, StatusRowHeight)),
                _statusGlyph,
                HorizontalAlignment.Left,
                -1,
                glyphSize,
                _statusColor);

            var badgeRect = new Rect2(startX + _statusGlyphWidth + gap, top, badgeW, StatusRowHeight);
            _progressBadgeStyle.BorderColor = _statusColor;
            _progressBadgeStyle.BorderWidthLeft = 1;
            _progressBadgeStyle.BorderWidthTop = 1;
            _progressBadgeStyle.BorderWidthRight = 1;
            _progressBadgeStyle.BorderWidthBottom = 1;
            DrawStyleBox(_progressBadgeStyle, badgeRect);

            int progressSize = GodotFontSizes.Size(ProgressFontSize);
            DrawString(
                TaskStripFonts.UiBold,
                new Vector2(badgeRect.Position.X, Baseline(TaskStripFonts.UiBold, progressSize, top, StatusRowHeight)),
                _progressText,
                HorizontalAlignment.Center,
                badgeW,
                progressSize,
                WpfColors.TextBright);
        }

        private void DrawTelemetryTitle(float top)
        {
            Color textColor = _tab.IsSelected ? TitleSelectedColor : TitleColor;
            _titleParagraph.Draw(GetCanvasItem(), new Vector2(Cx - TitleMaxWidth * 0.5f, top), textColor);
        }

        private void DrawCollapsedCompactNode()
        {
            bool isBug = _tab.PromptType == PromptType.Bug;
            bool isTask = _tab.IsTask && !isBug;
            bool isPlan = _tab.IsPlanHead;
            bool selected = _tab.IsSelected;

            // A task: a small circle, then status and changes; a plan's own tab: its hexagon, state glyph and done / total tasks (no label);
            // a bug: a small butterfly, then status and changes as a task; another consultation: its type glyph, badge and status.
            float contentW = isTask
                ? _compactSeqWidth + 10.0f + _compactBulletWidth + CompactTaskCircleWidth + 4.0f + _compactGlyphWidth + 5.0f + _compactProgressWidth
                : isBug
                    ? _compactSeqWidth + 10.0f + _compactBulletWidth + MiniButterflyWidth + 4.0f + _compactGlyphWidth + 5.0f + _compactProgressWidth
                : isPlan
                    ? _compactSeqWidth + 10.0f + _compactBulletWidth + _compactTypeGlyphWidth + 4.0f + _compactGlyphWidth + 5.0f + _compactProgressWidth
                    : _compactSeqWidth + 10.0f + _compactBulletWidth + _compactTypeGlyphWidth + 4.0f + _compactTypeBadgeWidth + 4.0f + _compactStatusWidth;

            float pillW = Math.Clamp(contentW + 14.0f, 48.0f, TitleMaxWidth);
            var pillRect = new Rect2(Cx - pillW * 0.5f, CompactPillTop, pillW, CompactPillHeight);

            Color defaultBorder = isTask ? PillBorderColor : _complexityColor;
            int borderW = selected ? 2 : 1;
            _pillStyle.BgColor = selected ? PillSelectedBgColor : (_isHovered ? PillHoverBgColor : PillBgColor);
            _pillStyle.BorderColor = selected ? _complexityColor : (_isHovered ? PillHoverBorderColor : defaultBorder);
            _pillStyle.BorderWidthLeft = borderW;
            _pillStyle.BorderWidthTop = borderW;
            _pillStyle.BorderWidthRight = borderW;
            _pillStyle.BorderWidthBottom = borderW;
            DrawStyleBox(_pillStyle, pillRect);

            float x = pillRect.Position.X + (pillW - contentW) * 0.5f;
            float top = pillRect.Position.Y;
            const float h = CompactPillHeight;

            x = DrawCompactSegment(GodotFonts.MonoBold, _sequenceText, GodotFontSizes.Size(CompactSeqFontSize), _compactSeqWidth, WpfColors.TextBright, x, top, h) + 5.0f;
            x = DrawCompactSegment(TaskStripFonts.Ui, BulletGlyph, GodotFontSizes.Size(CompactBulletFontSize), _compactBulletWidth, BulletColor, x, top, h) + 5.0f;

            if (isTask || isBug)
            {
                x = (isBug ? DrawMiniButterfly(x, top, h) : DrawCompactTaskCircle(x, top, h)) + 4.0f;
                x = DrawCompactSegment(TaskStripFonts.UiBold, _statusGlyph, GodotFontSizes.Size(CompactGlyphFontSize), _compactGlyphWidth, _statusColor, x, top, h) + 5.0f;
                DrawCompactSegment(TaskStripFonts.UiBold, _progressText, GodotFontSizes.Size(CompactProgressFontSize), _compactProgressWidth, WpfColors.TextBright, x, top, h);
            }
            else if (isPlan)
            {
                x = DrawCompactSegment(TaskStripFonts.Ui, _promptTypeGlyph, GodotFontSizes.Size(CompactTypeGlyphFontSize), _compactTypeGlyphWidth, _complexityColor, x, top, h) + 4.0f;
                x = DrawCompactSegment(TaskStripFonts.UiBold, _statusGlyph, GodotFontSizes.Size(CompactGlyphFontSize), _compactGlyphWidth, _statusColor, x, top, h) + 5.0f;
                DrawCompactSegment(TaskStripFonts.UiBold, _progressText, GodotFontSizes.Size(CompactProgressFontSize), _compactProgressWidth, WpfColors.TextBright, x, top, h);
            }
            else
            {
                x = DrawCompactSegment(TaskStripFonts.Ui, _promptTypeGlyph, GodotFontSizes.Size(CompactTypeGlyphFontSize), _compactTypeGlyphWidth, _complexityColor, x, top, h) + 4.0f;
                x = DrawCompactSegment(TaskStripFonts.UiBold, _promptTypeBadge, GodotFontSizes.Size(CompactTypeBadgeFontSize), _compactTypeBadgeWidth, _complexityColor, x, top, h) + 4.0f;
                DrawCompactSegment(TaskStripFonts.UiBold, _statusGlyph, GodotFontSizes.Size(CompactStatusFontSize), _compactStatusWidth, _statusColor, x, top, h);
            }

            Color titleColor = _isHovered
                ? CompactTitleHoverColor
                : (selected ? CompactTitleSelectedColor : TitleColor);
            var titleLine = selected ? _compactTitleLineBold : _compactTitleLine;
            titleLine.Draw(GetCanvasItem(), new Vector2(Cx - TitleMaxWidth * 0.5f, 27.0f), titleColor);

            DrawStem(42.0f, 47.0f, _complexityColor, 0.8f);

            var dotCenter = new Vector2(Cx, CollapsedAxisY);
            if (isBug)
            {
                DrawBugAxisMarker(dotCenter, selected);
                return;
            }

            if (selected)
            {
                DrawArc(dotCenter, 5.25f, 0f, Mathf.Tau, 24,
                    new Color(_complexityColor.R, _complexityColor.G, _complexityColor.B, 0.9f), 1.5f, true);
            }

            DrawCircle(dotCenter, 3.0f, AxisMaskColor);
            DrawCircle(dotCenter, 2.1f, _complexityColor);
        }

        /// <summary>A bug's mark on the collapsed axis: two touching dots, like a pair of wings, with the selection ring.</summary>
        private void DrawBugAxisMarker(Vector2 center, bool selected)
        {
            if (selected)
            {
                DrawArc(center, 6.5f, 0f, Mathf.Tau, 24,
                    new Color(_complexityColor.R, _complexityColor.G, _complexityColor.B, 0.9f), 1.5f, true);
            }

            var left = center + new Vector2(-2.4f, 0f);
            var right = center + new Vector2(2.4f, 0f);
            DrawCircle(left, 3.3f, AxisMaskColor);
            DrawCircle(right, 3.3f, AxisMaskColor);
            DrawCircle(left, 2.4f, _complexityColor);
            DrawCircle(right, 2.4f, _complexityColor);
        }

        private float DrawCompactSegment(Font font, string text, int size, float width, Color color, float x, float top, float height)
        {
            if (string.IsNullOrEmpty(text)) return x;
            DrawString(font, new Vector2(x, Baseline(font, size, top, height)), text, HorizontalAlignment.Left, -1, size, color);
            return x + width;
        }

        private void DrawPrimitives(IReadOnlyList<DecoratorPrimitive> primitives, Vector2 offset, Color color, bool dashed)
        {
            for (int i = 0; i < primitives.Count; i++)
            {
                switch (primitives[i])
                {
                    case CirclePrimitive circle:
                        var center = offset + new Vector2((float)circle.CenterX, (float)circle.CenterY);
                        if (dashed)
                        {
                            DrawDashedCircle(center, (float)circle.Radius, color);
                        }
                        else
                        {
                            DrawArc(center, (float)circle.Radius, 0f, Mathf.Tau, 36, color, DecoratorStrokeWidth, true);
                        }
                        break;

                    case LinePrimitive line:
                        var from = offset + new Vector2((float)line.X1, (float)line.Y1);
                        var to = offset + new Vector2((float)line.X2, (float)line.Y2);
                        if (dashed)
                        {
                            DrawDashedLine(from, to, color, DecoratorStrokeWidth, DecoratorDash, true, true);
                        }
                        else
                        {
                            DrawLine(from, to, color, DecoratorStrokeWidth, true);
                        }
                        break;

                    case PolygonPrimitive poly when poly.Points.Count >= 2:
                        DrawPolygonPrimitive(poly, offset, color);
                        break;
                }
            }
        }

        private void DrawDashedCircle(Vector2 center, float radius, Color color)
        {
            float circumference = Mathf.Tau * radius;
            int segments = Math.Max(4, (int)(circumference / (DecoratorDash + DecoratorGap)));
            float step = Mathf.Tau / segments;
            float dashSweep = step * (DecoratorDash / (DecoratorDash + DecoratorGap));
            for (int s = 0; s < segments; s++)
            {
                float a0 = s * step;
                DrawArc(center, radius, a0, a0 + dashSweep, 4, color, DecoratorStrokeWidth, true);
            }
        }

        private void DrawPolygonPrimitive(PolygonPrimitive poly, Vector2 offset, Color color)
        {
            int count = Math.Min(poly.Points.Count, _polygonCache.Length - 1);
            for (int p = 0; p < count; p++)
            {
                var pt = poly.Points[p];
                _polygonCache[p] = offset + new Vector2((float)pt.X, (float)pt.Y);
            }

            for (int p = 0; p < count - 1; p++)
            {
                DrawLine(_polygonCache[p], _polygonCache[p + 1], color, DecoratorStrokeWidth, true);
            }

            if (poly.IsClosed && count > 2)
            {
                DrawLine(_polygonCache[count - 1], _polygonCache[0], color, DecoratorStrokeWidth, true);
            }
        }
    }
}
