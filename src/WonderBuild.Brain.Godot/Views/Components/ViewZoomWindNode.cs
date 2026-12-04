using System;
using Godot;

namespace WonderBuild.Brain.Godot.Views.Components;

/// <summary>
/// The wind of a view transition: streaks over the whole graph for one zoom, drawn in perspective. Going in, they are
/// born near the middle and rush outward, speeding up and growing longer, thicker and brighter towards the edges (the
/// camera flies forward). Going out, they rush in from the edges and slow down, shrinking and fading as they converge
/// on the middle (the camera pulls back). They swell and fade with the zoom, then the node frees itself. Takes no clicks.
/// The streaks swirl: each runs along a spiral arm that turns tighter near the middle (a vortex), and the whole wind
/// turns slowly, so going in it unwinds outward from the middle and going out it winds in like water down a drain.
/// The radial motion, taper and brightening towards the edges still say which way the camera goes.
/// </summary>
internal sealed partial class ViewZoomWindNode : Control
{
    private const int StreakCount = 90;

    // How many times a streak runs its course over the transition (its own speed varies around this).
    private const float Laps = 1.6f;

    // The vortex: how far a streak's arm turns between the edge and the middle (radians, tighter near the middle), and
    // how far the whole wind turns over the transition. Moderate, so the in or out rush still reads first.
    private const float Twist = 1.5f, Spin = 0.7f;

    private readonly bool _inward;
    private readonly Color _color;
    private readonly double _duration;
    private readonly (float Angle, float Offset, float Speed, float Length, float Width)[] _streaks;
    private readonly Vector2[] _piece = new Vector2[2];
    private double _time;

    /// <param name="inward">Going into a node (streaks rush outward) or out of it (they rush in).</param>
    public ViewZoomWindNode(bool inward, Color color, double duration)
    {
        _inward = inward;
        _color = color;
        _duration = Math.Max(0.1, duration);
        MouseFilter = MouseFilterEnum.Ignore;
        SetAnchorsPreset(LayoutPreset.FullRect);
        var random = new Random();
        _streaks = new (float, float, float, float, float)[StreakCount];
        for (int i = 0; i < StreakCount; i++)
        {
            _streaks[i] = (
                (float)(random.NextDouble() * Math.Tau),
                (float)random.NextDouble(),
                (float)(0.7 + random.NextDouble() * 0.6),
                (float)(0.22 + random.NextDouble() * 0.2),
                (float)(0.8 + random.NextDouble() * 0.9));
        }
    }

    public override void _Process(double delta)
    {
        _time += delta;
        if (_time >= _duration)
        {
            QueueFree();
            return;
        }
        QueueRedraw();
    }

    public override void _Draw()
    {
        var size = Size;
        if (size.X < 10 || size.Y < 10) return;
        var centre = size / 2f;
        float reach = centre.Length();
        float p = (float)(_time / _duration);
        // In fast, out slow: the gust is strongest early in the zoom.
        float envelope = Mathf.Sin(Mathf.Pi * Mathf.Pow(p, 0.7f));
        // One turning sense for both ways: going out, the streaks follow the same arms back in, as a drain.
        float spin = Spin * p;
        foreach (var s in _streaks)
        {
            float q = (s.Offset + p * Laps * s.Speed) % 1f;
            // Going in: from the middle outward, accelerating. Going out: from the edge inward, decelerating.
            float r = _inward ? Mathf.Pow(q, 2f) * 1.1f : Mathf.Pow(1f - q, 2f) * 1.1f;
            if (r < 0.04f) continue;
            // Perspective: long near the edges, short near the middle. The leading end points the way it moves.
            float length = s.Length * r;
            float inner = _inward ? r - length : r;
            float outer = _inward ? r : r + length;
            float alpha = envelope * Mathf.Clamp(0.1f + 0.85f * r, 0f, 0.8f);
            // Tapered: thin at the middle's end, thick at the edge's, drawn as three pieces.
            const int pieces = 3;
            for (int k = 0; k < pieces; k++)
            {
                float a = Mathf.Lerp(inner, outer, k / (float)pieces);
                float b = Mathf.Lerp(inner, outer, (k + 1) / (float)pieces);
                _piece[0] = Point(centre, reach, Swirl(s.Angle, spin, a), a);
                _piece[1] = Point(centre, reach, Swirl(s.Angle, spin, b), b);
                float width = s.Width * (0.4f + 2.2f * b);
                DrawLine(_piece[0], _piece[1], new Color(_color, alpha * (0.5f + 0.5f * (k + 1) / pieces)), width, antialiased: true);
            }
        }
    }

    /// <summary>The angle of a streak's arm at radius <paramref name="r"/>: turned more the nearer the middle.</summary>
    private static float Swirl(float angle, float spin, float r) => angle + spin + Twist / (1f + 3f * r);

    private static Vector2 Point(Vector2 centre, float reach, float angle, float r) =>
        centre + new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) * (r * reach);
}
