using System;
using System.Collections.Generic;
using Godot;
using WonderBuild.Brain.Godot.Themes;

namespace WonderBuild.Brain.Godot.Views;

/// <summary>
/// The "spell" drawn around a subsystem card while its Map flow call runs: a pulsing arcane aura, three sparks with
/// trails circling the card's edge, and runes that rise off it and fade. Draws around its parent card (outside its own
/// rect), ignores the mouse, and only animates while visible.
/// </summary>
internal sealed partial class ArchMappingSpellNode : Control
{
    private const float Outset = 9f;
    private const int Sparks = 3;
    private const int TrailSteps = 14;
    private const float SparkSpeed = 0.22f;   // perimeter laps per second
    private const float RuneInterval = 0.28f;
    private const float RuneLife = 1.4f;
    private static readonly string[] RuneGlyphs = { "ᚠ", "ᚱ", "ᛟ", "ᚨ", "ᛉ", "✦", "ᛗ", "ᚦ" };

    private readonly StyleBoxFlat _aura = new() { DrawCenter = false, AntiAliasing = true };
    private readonly List<(Vector2 Origin, string Glyph, float Age, float Drift)> _runes = new();
    private readonly Random _random = new(7);
    private float _time;
    private float _nextRune;

    public ArchMappingSpellNode()
    {
        MouseFilter = MouseFilterEnum.Ignore;
        _aura.SetCornerRadiusAll(10);
        _aura.SetBorderWidthAll(2);
    }

    public override void _Ready() => SetProcess(IsVisibleInTree());

    public override void _Notification(int what)
    {
        if (what == NotificationVisibilityChanged)
        {
            SetProcess(IsVisibleInTree());
            _runes.Clear();
            QueueRedraw();
        }
    }

    public override void _Process(double delta)
    {
        float dt = (float)delta;
        _time += dt;

        for (int i = _runes.Count - 1; i >= 0; i--)
        {
            var r = _runes[i];
            r.Age += dt;
            if (r.Age >= RuneLife) _runes.RemoveAt(i);
            else _runes[i] = r;
        }

        _nextRune -= dt;
        if (_nextRune <= 0f)
        {
            _nextRune = RuneInterval;
            var rect = CardRect();
            float t = (float)_random.NextDouble();
            _runes.Add((PointOnPerimeter(rect.Grow(Outset), t), RuneGlyphs[_random.Next(RuneGlyphs.Length)], 0f, (float)(_random.NextDouble() - 0.5) * 18f));
        }

        QueueRedraw();
    }

    public override void _Draw()
    {
        var card = CardRect();
        var violet = WpfColors.PlanAccent;
        var gold = WpfColors.AccentWarning;
        float pulse = 0.5f + (0.5f * Mathf.Sin(_time * 3.2f));

        // Aura: an outer glow ring that breathes, and an inner, steadier one.
        _aura.BorderColor = new Color(violet, 0.35f + (0.45f * pulse));
        _aura.ShadowColor = new Color(violet, 0.25f + (0.35f * pulse));
        _aura.ShadowSize = (int)(8 + (10 * pulse));
        DrawStyleBox(_aura, card.Grow(Outset));
        _aura.BorderColor = new Color(gold, 0.25f + (0.25f * (1f - pulse)));
        _aura.ShadowSize = 0;
        DrawStyleBox(_aura, card.Grow(Outset * 0.45f));

        // Sparks with fading trails, evenly spaced around the edge.
        var orbit = card.Grow(Outset);
        for (int s = 0; s < Sparks; s++)
        {
            float head = (_time * SparkSpeed) + (s / (float)Sparks);
            for (int k = TrailSteps; k >= 0; k--)
            {
                float t = head - (k * 0.006f);
                float fade = 1f - (k / (float)(TrailSteps + 1));
                var color = s % 2 == 0 ? violet : gold;
                DrawCircle(PointOnPerimeter(orbit, t), 1.2f + (2.6f * fade), new Color(color, 0.85f * fade));
            }
            DrawCircle(PointOnPerimeter(orbit, head), 4.5f, new Color(Colors.White, 0.9f));
        }

        // Runes rising off the edge.
        var font = GodotFonts.Ui;
        int size = GodotFontSizes.Size(12);
        foreach (var (origin, glyph, age, drift) in _runes)
        {
            float life = age / RuneLife;
            var pos = origin + new Vector2(drift * life, -26f * life);
            float alpha = life < 0.2f ? life / 0.2f : 1f - ((life - 0.2f) / 0.8f);
            DrawString(font, pos, glyph, HorizontalAlignment.Center, -1, size, new Color(violet.Lightened(0.35f), alpha * 0.9f));
        }
    }

    /// <summary>The card's rectangle in this node's coordinates (the node sits in the card's content area).</summary>
    private Rect2 CardRect() =>
        GetParent() is Control card ? new Rect2(-Position, card.Size) : new Rect2(Vector2.Zero, Size);

    /// <summary>A point on the rectangle's edge, <paramref name="t"/> laps from the top-left corner, clockwise.</summary>
    private static Vector2 PointOnPerimeter(Rect2 r, float t)
    {
        float w = r.Size.X, h = r.Size.Y;
        float d = (t - Mathf.Floor(t)) * 2f * (w + h);
        if (d < w) return r.Position + new Vector2(d, 0);
        d -= w;
        if (d < h) return r.Position + new Vector2(w, d);
        d -= h;
        if (d < w) return r.Position + new Vector2(w - d, h);
        d -= w;
        return r.Position + new Vector2(0, h - d);
    }
}
