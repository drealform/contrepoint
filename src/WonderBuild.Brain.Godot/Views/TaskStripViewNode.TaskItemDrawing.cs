using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using Godot;
using WonderBuild.Brain.Godot.Effects;
using WonderBuild.Brain.Godot.Themes;
using WonderBuild.Core.Audio;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Models;
using WonderBuild.Presentation.Common;

namespace WonderBuild.Brain.Godot.Views;

/// <summary>Drawing of the expanded task node: plan group, plan hexagon, task circle and consultation rectangle.</summary>
public partial class TaskStripViewNode
{
    /// <summary>Drawing of the expanded task node: plan group, plan hexagon, task circle and consultation rectangle.</summary>
    private sealed partial class TaskTimelineItemNode
    {
        // --- Plan group (docs/plan-feature.md, step 1.9f) ---

        // Read on every draw, so a theme change shows (a static readonly field would keep the first theme's colour).
        private static Color PlanAccent => WpfColors.PlanAccent;
        private const float PlanGroupInset = 10f;
        private const float PlanGroupTickHeight = 9f;
        private static readonly Rect2 PlanLinkArea = new(TaskItemWidth - 22f, 0f, 22f, 20f);

        /// <summary>A plan task's link back to its plan, at the item's top right.</summary>
        public bool IsOnPlanLink(Vector2 position) => _tab.IsPlanMember && PlanLinkArea.HasPoint(position);

        /// <summary>
        /// A plan's tab and its tasks share one continuous purple band along the bottom: it reaches across the row's gap to
        /// the next tab of the group, and a short upright tick closes it at the group's first tab (left) and last tab
        /// (right). A plan task also shows a ⬢ link back to its plan: a small filled hexagon,
        /// the shape of the plan's own node.
        /// </summary>
        private void DrawPlanGroup()
        {
            if (!_tab.IsInPlan) return;
            var color = new Color(PlanAccent, 0.85f);
            float start = _tab.ContinuesPlanGroup ? 0f : PlanGroupInset;
            float end = _tab.EndsPlanGroup ? Size.X - PlanGroupInset : Size.X + PlanGroupGap; // across the gap to the next tab
            DrawRect(new Rect2(start, Size.Y - 3f, end - start, 3f), color);
            if (!_tab.ContinuesPlanGroup) DrawRect(new Rect2(start - 1f, Size.Y - PlanGroupTickHeight, 2f, PlanGroupTickHeight), color);
            if (_tab.EndsPlanGroup) DrawRect(new Rect2(end - 1f, Size.Y - PlanGroupTickHeight, 2f, PlanGroupTickHeight), color);
            if (!_tab.IsPlanMember) return;

            var font = GodotFonts.MonoSemiBold;
            int fontSize = GodotFontSizes.Size(15);
            DrawString(font, new Vector2(PlanLinkArea.Position.X + 3f, Baseline(font, fontSize, 1f, 18f)), "⬢",
                HorizontalAlignment.Left, -1, fontSize, HexRingColor);
        }

        private void DrawExpandedAlternatingNode()
        {
            DrawExpandedIntersectionDot(new Vector2(Cx, ExpandedAxisY));

            if (_tab.IsTop)
            {
                DrawStem(64.0f, 76.0f, _complexityColor, 0.8f);
                DrawTaskNode(new Vector2(Cx, 37.0f), new Rect2(Cx - 28.0f, 22.0f, 56.0f, 42.0f), new Vector2(Cx, 32.0f));

                DrawStem(96.0f, 106.0f, _statusColor, 0.5f);
                DrawStatusAndProgressRow(107.0f);
                DrawTelemetryTitle(130.0f);
            }
            else
            {
                const float statusTop = 66.0f - StatusRowHeight;
                DrawTelemetryTitle(statusTop - 3.0f - _titleParagraphHeight);
                DrawStatusAndProgressRow(statusTop);
                DrawStem(66.0f, 76.0f, _statusColor, 0.5f);

                DrawStem(96.0f, 108.0f, _complexityColor, 0.8f);
                DrawTaskNode(new Vector2(Cx, 135.0f), new Rect2(Cx - 28.0f, 108.0f, 56.0f, 42.0f), new Vector2(Cx, 140.0f));
            }
        }

        /// <summary>A task is a circle, an Ask a rounded rectangle, a bug a butterfly, a plan a hexagon (each placed by the caller).</summary>
        private void DrawTaskNode(Vector2 circleCenter, Rect2 rect, Vector2 hexCenter)
        {
            switch (_shape)
            {
                case NodeShape.Hexagon:
                    DrawPlanHexNode(hexCenter);
                    break;
                case NodeShape.Rect:
                    DrawConsultationRectNode(rect);
                    break;
                case NodeShape.Butterfly:
                    DrawButterflyNode(rect.GetCenter());
                    break;
                default:
                    DrawTaskCircleNode(circleCenter);
                    break;
            }
        }

        private enum NodeShape { Circle, Rect, Hexagon, Butterfly }

        // --- Plan hexagon (the same figure as WPF's TaskPlanHexNodeStyle, both from PlanNodeDecorators) ---

        private const int HexBadgeFontSize = 8;
        private static Color HexGlowColor => WpfColors.PlanAccent;
        private static Color HexRingColor => WpfColors.PlanAccentSoft;
        private static Color HexStarColor => WpfColors.TextBright;
        private static readonly Vector2 HexOrigin = new((float)PlanNodeDecorators.Center, (float)PlanNodeDecorators.Center);

        /// <summary>The hexagon's corners in the node's 64x64 space.</summary>
        private static readonly Vector2[] HexOutline = PlanNodeDecorators.Outline()
            .Select(p => new Vector2((float)p.X, (float)p.Y))
            .ToArray();

        /// <summary>
        /// A plan's tab: the hexagon with the task circle's fills, hover and selection, the user's decorator style and
        /// corona fitted to it, and a ring on each corner holding a progress bead per planned task (a star where none).
        /// </summary>
        private void DrawPlanHexNode(Vector2 center)
        {
            bool selected = _tab.IsSelected;
            var offset = center - HexOrigin;
            var corners = HexOutline.Select(p => offset + p).ToArray();
            var outline = corners.Append(corners[0]).ToArray();

            DrawPrimitives(_coronaModel.Primitives, offset, _coronaColor, dashed: false);

            // The body: glow, fill and border.
            DrawPolyline(outline, new Color(HexGlowColor.R, HexGlowColor.G, HexGlowColor.B, selected ? 0.3f : 0.15f), 7.0f, true);
            DrawColoredPolygon(corners, selected ? NodeSelectedBgColor : (_isHovered ? NodeHoverBgColor : NodeBgColor));
            DrawPolyline(outline, _complexityColor, selected ? 3.2f : (_isHovered ? 2.5f : 1.9f), true);

            DrawPrimitives(_decoratorModel.Primitives, offset, _decoratorColor, _isDecoratorDashed);

            float ringAlpha = selected ? 0.9f : (_isHovered ? 0.75f : 0.55f);
            float glowAlpha = selected ? 0.22f : 0.1f;
            for (int i = 0; i < _planCornerMarks.Count; i++)
            {
                DrawPlanCornerMark(_planCornerMarks[i], _planBeadColors[i], offset, ringAlpha, glowAlpha);
            }

            // Sequence number and state badge on dark pills that mask the lines behind.
            DrawStyleBox(_seqBackdropStyle, new Rect2(center.X - 10.5f, center.Y - 11.0f, 21.0f, 15.0f));
            var font = GodotFonts.MonoBold;
            int sequenceSize = GodotFontSizes.Size(RectSequenceFontSize);
            var pos = new Vector2(center.X - 20.0f, Baseline(font, sequenceSize, center.Y - 11.0f, 15.0f));
            DrawStringOutline(font, pos, _sequenceText, HorizontalAlignment.Center, 40.0f, sequenceSize, 3, SeqShadowColor);
            DrawString(font, pos, _sequenceText, HorizontalAlignment.Center, 40.0f, sequenceSize, WpfColors.TextBright);

            var badgeFont = TaskStripFonts.UiBold;
            int badgeSize = GodotFontSizes.Size(HexBadgeFontSize);
            DrawStyleBox(_seqBackdropStyle, new Rect2(center.X - _hexBadgeWidth * 0.5f, center.Y + 5.0f, _hexBadgeWidth, 11.0f));
            DrawString(badgeFont, new Vector2(center.X - 30.0f, Baseline(badgeFont, badgeSize, center.Y + 5.0f, 11.0f)),
                _stateBadgeText, HorizontalAlignment.Center, 60.0f, badgeSize, _statusColor);
        }

        /// <summary>One corner: its ring, then a star (no task there) or the task's bead with its white core.</summary>
        private void DrawPlanCornerMark(PlanCornerMark mark, Color beadColor, Vector2 offset, float ringAlpha, float glowAlpha)
        {
            var at = offset + new Vector2((float)mark.X, (float)mark.Y);
            float ring = (float)mark.RingRadius;
            DrawArc(at, ring, 0f, Mathf.Tau, 24, new Color(HexRingColor.R, HexRingColor.G, HexRingColor.B, glowAlpha), 4.0f, true);
            DrawArc(at, ring, 0f, Mathf.Tau, 24, new Color(HexRingColor.R, HexRingColor.G, HexRingColor.B, ringAlpha), 1.0f, true);

            if (mark.HasStar)
            {
                DrawCircle(at, 2.4f, new Color(HexRingColor.R, HexRingColor.G, HexRingColor.B, 0.35f));
                DrawCircle(at, 1.2f, HexStarColor);
                return;
            }

            float bead = (float)mark.BeadSize * 0.5f;
            DrawCircle(at, bead + 2.0f, new Color(beadColor.R, beadColor.G, beadColor.B, 0.25f));
            DrawCircle(at, bead, mark.IsHollow ? NodeBgColor : beadColor);
            DrawArc(at, bead - 0.7f, 0f, Mathf.Tau, 24, beadColor, mark.IsMerged ? 1.8f : 1.4f, true);
            if (mark.HasCore)
            {
                float core = (float)mark.CoreSize * 0.5f;
                DrawCircle(at, core, Colors.Black);
                DrawCircle(at, core - 1.0f, Colors.White);
            }
        }

        private void DrawStem(float y0, float y1, Color color, float alpha)
        {
            DrawLine(new Vector2(Cx, y0), new Vector2(Cx, y1), new Color(color.R, color.G, color.B, alpha), 1.5f);
        }

        private void DrawExpandedIntersectionDot(Vector2 center)
        {
            var c = _complexityColor;
            if (_tab.IsSelected)
            {
                DrawArc(center, 12.0f, 0f, Mathf.Tau, 32, new Color(c.R, c.G, c.B, 0.12f), 6.0f, true);
                DrawArc(center, 11.0f, 0f, Mathf.Tau, 32, new Color(c.R, c.G, c.B, 0.4f), 2.0f, true);

                const int segments = 12;
                float step = Mathf.Tau / segments;
                var ringColor = new Color(c.R, c.G, c.B, 0.85f);
                for (int i = 0; i < segments; i++)
                {
                    float a0 = i * step;
                    DrawArc(center, 8.25f, a0, a0 + step * 0.66f, 4, ringColor, 1.5f, true);
                }
            }

            DrawCircle(center, 7.0f, new Color(c.R, c.G, c.B, 0.18f));
            DrawCircle(center, 5.5f, new Color(c.R, c.G, c.B, 0.3f));
            DrawCircle(center, 4.0f, AxisMaskColor);
            DrawCircle(center, 2.6f, c);
        }

        private void DrawTaskCircleNode(Vector2 center)
        {
            var offset = center - new Vector2(CircleRadius, CircleRadius);

            Color bg = _tab.IsSelected ? NodeSelectedBgColor : (_isHovered ? NodeHoverBgColor : NodeBgColor);
            float borderWidth = _tab.IsSelected ? 4.0f : (_isHovered ? 2.5f : 1.9f);

            DrawCircle(center, CircleRadius, bg);
            DrawArc(center, CircleRadius - borderWidth * 0.5f, 0f, Mathf.Tau, 48, _complexityColor, borderWidth, true);

            DrawPrimitives(_decoratorModel.Primitives, offset, _decoratorColor, _isDecoratorDashed);
            DrawPrimitives(_coronaModel.Primitives, offset, _coronaColor, dashed: false);

            DrawStyleBox(_seqBackdropStyle, new Rect2(center.X - 9.5f, center.Y - 7.5f, 19.0f, 15.0f));

            var font = GodotFonts.MonoBold;
            int sequenceSize = GodotFontSizes.Size(SequenceFontSize);
            var pos = new Vector2(center.X - 20.0f, Baseline(font, sequenceSize, center.Y - 8.0f, 16.0f));
            DrawStringOutline(font, pos, _sequenceText, HorizontalAlignment.Center, 40.0f, sequenceSize, 3, SeqShadowColor);
            DrawString(font, pos, _sequenceText, HorizontalAlignment.Center, 40.0f, sequenceSize, WpfColors.TextBright);
        }

        private void DrawConsultationRectNode(Rect2 rect)
        {
            bool selected = _tab.IsSelected;
            int borderW = selected ? 3 : 2;

            _rectStyle.BgColor = selected ? NodeSelectedBgColor : (_isHovered ? NodeHoverBgColor : NodeBgColor);
            _rectStyle.BorderColor = _isHovered && !selected ? _complexityColor.Lightened(0.15f) : _complexityColor;
            _rectStyle.BorderWidthLeft = borderW;
            _rectStyle.BorderWidthTop = borderW;
            _rectStyle.BorderWidthRight = borderW;
            _rectStyle.BorderWidthBottom = borderW;
            _rectStyle.ShadowColor = selected
                ? new Color(_complexityColor.R, _complexityColor.G, _complexityColor.B, 0.32f)
                : RectShadowColor;
            _rectStyle.ShadowSize = selected ? 9 : 6;
            DrawStyleBox(_rectStyle, rect);

            float spineX = rect.Position.X + rect.Size.X * 0.5f;
            DrawLine(
                new Vector2(spineX, rect.Position.Y + borderW),
                new Vector2(spineX, rect.End.Y - borderW),
                SpineColor,
                1.5f);

            const float contentHeight = 28.0f;
            float top = rect.Position.Y + (rect.Size.Y - contentHeight) * 0.5f;
            float lineWidth = _rectGlyphWidth + 4.0f + _rectSeqWidth;
            float x = spineX - lineWidth * 0.5f;

            int glyphSize = GodotFontSizes.Size(RectGlyphFontSize);
            DrawString(TaskStripFonts.Ui, new Vector2(x, Baseline(TaskStripFonts.Ui, glyphSize, top, 15.0f)),
                BookGlyph, HorizontalAlignment.Left, -1, glyphSize, _complexityColor);

            int sequenceSize = GodotFontSizes.Size(RectSequenceFontSize);
            var seqPos = new Vector2(x + _rectGlyphWidth + 4.0f, Baseline(GodotFonts.MonoBold, sequenceSize, top, 15.0f));
            DrawStringOutline(GodotFonts.MonoBold, seqPos, _sequenceText, HorizontalAlignment.Left, -1, sequenceSize, 3, SeqShadowColor);
            DrawString(GodotFonts.MonoBold, seqPos, _sequenceText, HorizontalAlignment.Left, -1, sequenceSize, WpfColors.TextBright);

            int badgeSize = GodotFontSizes.Size(RectBadgeFontSize);
            DrawString(
                TaskStripFonts.UiBold,
                new Vector2(rect.Position.X, Baseline(TaskStripFonts.UiBold, badgeSize, top + 16.0f, 12.0f)),
                _stateBadgeText,
                HorizontalAlignment.Center,
                rect.Size.X,
                badgeSize,
                _statusColor);
        }
    }
}
