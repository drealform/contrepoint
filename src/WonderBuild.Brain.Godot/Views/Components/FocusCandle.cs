using System;
using Godot;
using WonderBuild.Brain.Godot.Themes;

namespace WonderBuild.Brain.Godot.Views.Components;

/// <summary>
/// Small candle for the Focus Spotlight header: a flickering flame while the app has OS focus,
/// snuffed out (with a short smoke wisp) when the app loses it. Mirrors the WPF FocusSpotlightHeaderView candle.
/// Point buffers are reused so <see cref="_Draw"/> stays allocation-free; it only processes while animating.
/// </summary>
public partial class FocusCandle : Control
{
    private const float Width = 16.0f;
    private const float Height = 28.0f;
    private const float CenterX = Width * 0.5f;
    private const float WickTopY = 12.0f;
    private const float BodyTopY = 14.0f;
    private const float FlameMidY = 8.0f;
    private const float FlameHalfHeight = 5.5f;
    private const float FlameHalfWidth = 3.4f;
    private const int FlamePoints = 24;
    private const int SmokePoints = 9;
    private const int GlowRings = 8;
    private const float UnlitWaxDarkening = 0.42f;
    private const float SmokeSeconds = 1.6f;

    private static readonly Color WaxShade = GodotStyleFactory.ParseHex("#B9AB8C");
    private static readonly Color WaxLight = GodotStyleFactory.ParseHex("#F3EBD8");
    private static readonly Color WaxLip = GodotStyleFactory.ParseHex("#FFF8E8");
    private static readonly Color HolderColor = GodotStyleFactory.ParseHex("#5A4A32");
    private static readonly Color WickColor = GodotStyleFactory.ParseHex("#2A2A2A");
    private static readonly Color EmberColor = GodotStyleFactory.ParseHex("#FF5A1F");
    private static readonly Color FlameOuter = GodotStyleFactory.ParseHex("#FF8A1F");
    private static readonly Color FlameMid = GodotStyleFactory.ParseHex("#FFD15C");
    private static readonly Color FlameCore = GodotStyleFactory.ParseHex("#FFF8E0");
    private static readonly Color GlowColor = GodotStyleFactory.ParseHex("#FFB347");
    private static readonly Color SmokeColor = GodotStyleFactory.ParseHex("#8090A0");

    private readonly Vector2[] _outer = new Vector2[FlamePoints];
    private readonly Vector2[] _mid = new Vector2[FlamePoints];
    private readonly Vector2[] _core = new Vector2[FlamePoints];
    private readonly Vector2[] _smoke = new Vector2[SmokePoints];

    private bool _lit = true;
    private double _time;
    private float _smokeLeft;

    public FocusCandle()
    {
        CustomMinimumSize = new Vector2(Width, Height);
        SizeFlagsVertical = SizeFlags.ShrinkCenter;
        UpdateTooltip();
    }

    public override void _Ready()
    {
        Window? window = GetWindow();
        SetLit(window == null || window.HasFocus(), animate: false);
    }

    public override void _Notification(int what)
    {
        if (what == NotificationApplicationFocusIn) SetLit(true, animate: true);
        else if (what == NotificationApplicationFocusOut) SetLit(false, animate: true);
        else if (what == NotificationVisibilityChanged) UpdateProcessing();
    }

    public override void _Process(double delta)
    {
        _time += delta;
        if (!_lit)
        {
            _smokeLeft = Math.Max(0.0f, _smokeLeft - (float)(delta / SmokeSeconds));
            UpdateProcessing();
        }
        QueueRedraw();
    }

    private void SetLit(bool lit, bool animate)
    {
        if (lit == _lit && animate) return;
        _lit = lit;
        _smokeLeft = !lit && animate ? 1.0f : 0.0f;
        UpdateTooltip();
        UpdateProcessing();
        QueueRedraw();
    }

    private void UpdateTooltip() => TooltipText = _lit
        ? "The app is focused: the candle is lit"
        : "The app is not focused: the candle is out";

    private void UpdateProcessing() => SetProcess(IsVisibleInTree() && (_lit || _smokeLeft > 0.0f));

    public override void _Draw()
    {
        float originX = (Size.X - Width) * 0.5f;
        float originY = (Size.Y - Height) * 0.5f;
        var origin = new Vector2(originX, originY);

        DrawBody(origin);

        if (_lit)
        {
            DrawFlame(origin);
        }
        else if (_smokeLeft > 0.0f)
        {
            DrawCircle(origin + new Vector2(CenterX, WickTopY), 0.9f, new Color(EmberColor, _smokeLeft), true, -1.0f, true);
            DrawSmoke(origin);
        }
    }

    private void DrawBody(Vector2 origin)
    {
        const float bodyWidth = 7.0f;
        float bodyLeft = CenterX - (bodyWidth * 0.5f);
        float bodyHeight = Height - 2.0f - BodyTopY;

        // The wax is darker while the candle is out.
        float dim = _lit ? 0.0f : UnlitWaxDarkening;
        DrawRect(new Rect2(origin + new Vector2(bodyLeft, BodyTopY), new Vector2(bodyWidth, bodyHeight)), WaxShade.Darkened(dim));
        DrawRect(new Rect2(origin + new Vector2(bodyLeft + 1.5f, BodyTopY), new Vector2(3.0f, bodyHeight)), WaxLight.Darkened(dim));
        DrawRect(new Rect2(origin + new Vector2(bodyLeft, BodyTopY), new Vector2(bodyWidth, 1.0f)), WaxLip.Darkened(dim));
        DrawRect(new Rect2(origin + new Vector2(2.0f, Height - 2.0f), new Vector2(Width - 4.0f, 2.0f)), HolderColor);
        DrawLine(origin + new Vector2(CenterX, BodyTopY), origin + new Vector2(CenterX, WickTopY), WickColor, 1.0f, true);
    }

    private void DrawFlame(Vector2 origin)
    {
        float t = (float)_time;
        float flicker = 1.0f + (0.07f * Mathf.Sin(t * 11.0f)) + (0.04f * Mathf.Sin(t * 23.0f + 1.3f));
        float sway = 0.55f * Mathf.Sin(t * 6.5f) + (0.25f * Mathf.Sin(t * 15.0f));
        var center = origin + new Vector2(CenterX, FlameMidY);

        for (int ring = GlowRings; ring >= 1; ring--)
        {
            float alpha = 0.075f * flicker * (GlowRings - ring + 1) / GlowRings;
            DrawCircle(center + new Vector2(0.0f, 1.5f), 3.0f + (ring * 2.0f), new Color(GlowColor, alpha), true, -1.0f, true);
        }

        FillTeardrop(_outer, center, FlameHalfWidth, FlameHalfHeight * flicker, sway);
        FillTeardrop(_mid, center + new Vector2(0.0f, 1.4f), FlameHalfWidth * 0.68f, FlameHalfHeight * 0.68f * flicker, sway * 0.7f);
        FillTeardrop(_core, center + new Vector2(0.0f, 2.8f), FlameHalfWidth * 0.36f, FlameHalfHeight * 0.38f, sway * 0.3f);
        DrawColoredPolygon(_outer, FlameOuter);
        DrawColoredPolygon(_mid, FlameMid);
        DrawColoredPolygon(_core, FlameCore);
    }

    // Classic teardrop curve (x = sin t * sin^1.5(t/2), y = cos t), tip up; the sway leans the tip more than the base.
    private static void FillTeardrop(Vector2[] points, Vector2 center, float halfWidth, float halfHeight, float sway)
    {
        for (int i = 0; i < points.Length; i++)
        {
            float a = Mathf.Tau * i / points.Length;
            float lean = (1.0f + Mathf.Cos(a)) * 0.5f;
            float x = Mathf.Sin(a) * Mathf.Pow(Mathf.Sin(a * 0.5f), 1.5f) * halfWidth * 1.3f;
            float y = -Mathf.Cos(a) * halfHeight;
            points[i] = center + new Vector2(x + (sway * lean), y);
        }
    }

    private void DrawSmoke(Vector2 origin)
    {
        float rise = (1.0f - _smokeLeft) * 6.0f;
        for (int i = 0; i < _smoke.Length; i++)
        {
            float k = (float)i / (_smoke.Length - 1);
            float x = CenterX + (1.6f * Mathf.Sin((k * 7.0f) + (float)_time * 3.0f) * k);
            float y = WickTopY - 0.5f - (k * 11.0f) - rise;
            _smoke[i] = origin + new Vector2(x, y);
        }
        DrawPolyline(_smoke, new Color(SmokeColor, 0.7f * _smokeLeft), 1.0f, true);
    }
}
