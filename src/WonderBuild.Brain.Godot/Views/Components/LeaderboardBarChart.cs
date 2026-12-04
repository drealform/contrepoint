using System;
using System.Collections.Generic;
using Godot;
using WonderBuild.Brain.Godot.Effects;
using WonderBuild.Brain.Godot.Themes;

namespace WonderBuild.Brain.Godot.Views.Components;

/// <summary>
/// A ranked horizontal bar chart on a 0–10 scale: one row per entry with its name and a second line on the left,
/// a solid bar for the value, a lighter bar inside it for the weakest run, the value after the bar and a note on the
/// right. Bars grow in when the data changes (instantly with visual effects off); the hovered row is highlighted and
/// its tooltip names the details. Its height follows the row count, so it sits in a scroll container.
/// </summary>
public partial class LeaderboardBarChart : Control
{
    public sealed record Row(string Name, string Detail, double Value, double? Low, string Note, string Tooltip, Color Color);

    private const float RowHeight = 40f;
    private const float BarHeight = 22f;
    private const float AxisHeight = 22f;
    private const float TopPad = 4f;
    private const float ScaleMax = 10f;

    private readonly List<Row> _rows = new();
    private readonly StyleBoxFlat _box = new() { AntiAliasing = true };
    private float _grow = 1f;
    private int _hoverRow = -1;

    public Color TextColor { get; set; } = new(0.9f, 0.92f, 0.95f);
    public Color MutedColor { get; set; } = new(0.6f, 0.64f, 0.7f);
    public Color GridColor { get; set; } = new(1f, 1f, 1f, 0.08f);
    public Color HoverColor { get; set; } = new(1f, 1f, 1f, 0.04f);

    public override void _Ready()
    {
        MouseFilter = MouseFilterEnum.Pass;
        // A non-empty tooltip makes Godot ask _GetTooltip for the row under the pointer.
        TooltipText = " ";
        SetProcess(false);
    }

    public void SetRows(IReadOnlyList<Row> rows)
    {
        _rows.Clear();
        _rows.AddRange(rows);
        _hoverRow = -1;
        CustomMinimumSize = new Vector2(CustomMinimumSize.X, TopPad + (_rows.Count * RowHeight) + AxisHeight);
        _grow = GodotVfxHelper.AreEffectsEnabled && _rows.Count > 0 ? 0f : 1f;
        SetProcess(_grow < 1f);
        QueueRedraw();
    }

    public override void _Process(double delta)
    {
        _grow = Math.Min(1f, _grow + ((float)delta / 0.55f));
        if (_grow >= 1f) SetProcess(false);
        QueueRedraw();
    }

    public override void _GuiInput(InputEvent @event)
    {
        if (@event is InputEventMouseMotion motion)
        {
            int row = RowAt(motion.Position);
            if (row != _hoverRow)
            {
                _hoverRow = row;
                QueueRedraw();
            }
        }
    }

    public override void _Notification(int what)
    {
        if (what == NotificationMouseExit && _hoverRow != -1)
        {
            _hoverRow = -1;
            QueueRedraw();
        }
    }

    public override string _GetTooltip(Vector2 atPosition)
    {
        int row = RowAt(atPosition);
        return row >= 0 ? _rows[row].Tooltip : string.Empty;
    }

    private int RowAt(Vector2 pos)
    {
        int row = (int)Math.Floor((pos.Y - TopPad) / RowHeight);
        return pos.Y >= TopPad && row >= 0 && row < _rows.Count ? row : -1;
    }

    public override void _Draw()
    {
        if (_rows.Count == 0) return;

        Font font = GetThemeFont("font");
        Font bold = GodotFonts.SemiBold;
        int size = GetThemeFontSize("font_size");
        int small = Math.Max(8, size - 1);

        // Columns: names (right-aligned against the bars), the bars, the value after each bar, the notes.
        float nameWidth = 0f, noteWidth = 0f;
        foreach (var r in _rows)
        {
            nameWidth = Math.Max(nameWidth, Math.Max(bold.GetStringSize(r.Name, fontSize: size).X, font.GetStringSize(r.Detail, fontSize: small).X));
            noteWidth = Math.Max(noteWidth, font.GetStringSize(r.Note, fontSize: small).X);
        }
        // Math.Clamp throws when max < min: before the first layout the chart is 0 wide.
        nameWidth = Math.Clamp(nameWidth, 90f, Math.Max(90f, Size.X * 0.3f));
        float valueWidth = bold.GetStringSize("10.0", fontSize: size).X + 8f;
        float x0 = nameWidth + 14f;
        float x1 = Math.Max(x0 + 40f, Size.X - noteWidth - valueWidth - 14f);
        float barSpan = x1 - x0;
        float chartBottom = TopPad + (_rows.Count * RowHeight);

        // Grid every 2 points, labelled under the chart.
        for (int tick = 0; tick <= (int)ScaleMax; tick += 2)
        {
            float x = x0 + (barSpan * tick / ScaleMax);
            DrawLine(new Vector2(x, TopPad), new Vector2(x, chartBottom), GridColor, 1f);
            string label = tick.ToString();
            float w = font.GetStringSize(label, fontSize: small).X;
            DrawString(font, new Vector2(x - (w / 2f), chartBottom + 4f + font.GetAscent(small)), label, fontSize: small, modulate: MutedColor);
        }

        float eased = 1f - MathF.Pow(1f - _grow, 3f);
        for (int i = 0; i < _rows.Count; i++)
        {
            var r = _rows[i];
            float top = TopPad + (i * RowHeight);
            if (i == _hoverRow)
            {
                DrawRect(new Rect2(0, top, Size.X, RowHeight), HoverColor);
            }

            // Name and detail, right-aligned to the bars.
            float nameY = top + (RowHeight / 2f) - 2f;
            string name = Fit(bold, r.Name, size, nameWidth);
            float nw = bold.GetStringSize(name, fontSize: size).X;
            DrawString(bold, new Vector2(x0 - 10f - nw, nameY), name, fontSize: size, modulate: TextColor);
            string detail = Fit(font, r.Detail, small, nameWidth);
            float dw = font.GetStringSize(detail, fontSize: small).X;
            DrawString(font, new Vector2(x0 - 10f - dw, nameY + font.GetAscent(small) + 2f), detail, fontSize: small, modulate: MutedColor);

            // Bars: the value solid, the weakest run lighter inside it.
            float barTop = top + ((RowHeight - BarHeight) / 2f);
            float value = (float)Math.Clamp(r.Value, 0, ScaleMax);
            float width = barSpan * (value / ScaleMax) * eased;
            if (width > 0.5f) DrawBar(new Rect2(x0, barTop, width, BarHeight), r.Color);
            if (r.Low is { } low && low < r.Value - 0.05)
            {
                float lowWidth = barSpan * ((float)Math.Clamp(low, 0, ScaleMax) / ScaleMax) * eased;
                if (lowWidth > 0.5f)
                {
                    DrawBar(new Rect2(x0, barTop, lowWidth, BarHeight), r.Color.Lerp(Colors.White, 0.3f));
                    string lowText = low.ToString("0.0");
                    float lw = font.GetStringSize(lowText, fontSize: small).X;
                    if (lowWidth > lw + 10f && _grow >= 1f)
                    {
                        DrawString(font, new Vector2(x0 + lowWidth - lw - 5f, barTop + (BarHeight / 2f) + (font.GetAscent(small) / 2f) - 1f),
                            lowText, fontSize: small, modulate: new Color(1f, 1f, 1f, 0.92f));
                    }
                }
            }

            string valueText = r.Value.ToString("0.0");
            DrawString(bold, new Vector2(x0 + width + 6f, barTop + (BarHeight / 2f) + (bold.GetAscent(size) / 2f) - 1f),
                valueText, fontSize: size, modulate: TextColor);

            float noteX = x1 + valueWidth + 8f;
            DrawString(font, new Vector2(noteX, barTop + (BarHeight / 2f) + (font.GetAscent(small) / 2f) - 1f),
                r.Note, fontSize: small, modulate: MutedColor);
        }
    }

    private void DrawBar(Rect2 rect, Color color)
    {
        int corner = (int)Math.Min(3f, rect.Size.X / 2f);
        _box.BgColor = color;
        _box.CornerRadiusTopLeft = 0;
        _box.CornerRadiusBottomLeft = 0;
        _box.CornerRadiusTopRight = corner;
        _box.CornerRadiusBottomRight = corner;
        DrawStyleBox(_box, rect);
    }

    private static string Fit(Font font, string text, int size, float width)
    {
        if (font.GetStringSize(text, fontSize: size).X <= width) return text;
        for (int len = text.Length - 1; len > 1; len--)
        {
            string cut = text[..len] + "…";
            if (font.GetStringSize(cut, fontSize: size).X <= width) return cut;
        }
        return "…";
    }
}
