using System;
using System.Collections.Generic;
using Godot;
using WonderBuild.Brain.Godot.Themes;
using WonderBuild.Core.Configuration;
using WonderBuild.Presentation.Common;

namespace WonderBuild.Brain.Godot.Effects;

/// <summary>
/// Procedural Godot 4.7 canvas_item shader library for the Celestial Graph, Solar Core,
/// Alchemical Glass Phial, Armed HUD, and Spotlight Vignette.
/// </summary>
public static class GodotShaderLibrary
{
    private static readonly StringName _conatusLatticeParameter = new("conatus_lattice");
    private static readonly StringName _ruledGridParameter = new("ruled_grid");
    private static readonly StringName _showRingsParameter = new("show_rings");

    private static Shader? _celestialGridShader;
    private static Shader? _solarCoreShader;
    private static Shader? _alchemicalFluidShader;
    private static Shader? _spotlightBackdropShader;
    private static Shader? _armedPulseShader;

    // The shaders read anim_time, not Godot's TIME: while a visible shader reads TIME, Godot draws every frame, which
    // keeps an idle window busy. GodotFrameBudget advances anim_time only while effects may animate.
    private static readonly StringName _animTimeParameter = new("anim_time");
    private static readonly List<WeakReference<ShaderMaterial>> _animatedMaterials = new();
    private static float _animationTime;

    /// <summary>
    /// Moves the clock of every live effect material on by <paramref name="delta"/> seconds; false when none is alive,
    /// so the caller need not ask for a frame.
    /// </summary>
    public static bool AdvanceAnimationTime(double delta)
    {
        _animationTime = (float)((_animationTime + delta) % 3600.0);
        bool any = false;
        for (int i = _animatedMaterials.Count - 1; i >= 0; i--)
        {
            if (_animatedMaterials[i].TryGetTarget(out var material) && GodotObject.IsInstanceValid(material))
            {
                material.SetShaderParameter(_animTimeParameter, _animationTime);
                any = true;
            }
            else
            {
                _animatedMaterials.RemoveAt(i);
            }
        }
        return any;
    }

    private static ShaderMaterial Animated(ShaderMaterial material)
    {
        material.SetShaderParameter(_animTimeParameter, _animationTime);
        _animatedMaterials.Add(new WeakReference<ShaderMaterial>(material));
        return material;
    }

    private const string CelestialGridShaderCode = @"
shader_type canvas_item;
uniform float anim_time = 0.0;

uniform vec4 bg_color : source_color = vec4(0.043, 0.055, 0.078, 1.0);
uniform vec4 grid_color : source_color = vec4(0.094, 0.133, 0.196, 1.0);
uniform vec4 accent_color : source_color = vec4(0.831, 0.686, 0.216, 0.22);
uniform vec2 camera_offset = vec2(0.0, 0.0);
uniform float zoom = 1.0;
uniform bool conatus_lattice = false;
uniform bool ruled_grid = false;
// The two astrolabe rings round the viewport centre; off on Tabula Rasa (plain white tablet).
uniform bool show_rings = true;

const float ring_opacity = 0.5;

float hash21(vec2 p) {
    p = fract(p * vec2(123.34, 456.21));
    p += dot(p, p + 45.32);
    return fract(p.x * p.y);
}

// INVARIANT: no 'return' in fragment(): Godot rejects it there and the whole shader fails to compile.
void fragment() {
    vec2 world_uv = (UV * vec2(1600.0, 960.0) / max(zoom, 0.15)) + camera_offset;
    if (conatus_lattice) {
        vec2 cell = abs(mod(world_uv, 192.0) - vec2(96.0));
        float diamond_distance = cell.x + cell.y;
        float pixel = fwidth(world_uv.x) + fwidth(world_uv.y);
        float lattice = 1.0 - smoothstep(0.0, pixel, abs(diamond_distance - 96.0));
        float lozenge = 1.0 - smoothstep(0.0, pixel, abs(diamond_distance - 18.0));
        vec3 lozenge_color = mix(grid_color.rgb, accent_color.rgb, 0.08);
        vec3 col = mix(bg_color.rgb, grid_color.rgb, lattice);
        COLOR = vec4(mix(col, lozenge_color, lozenge), bg_color.a);
    } else {
        vec2 minor_grid = abs(fract(world_uv / 48.0 - 0.5) - 0.5) / fwidth(world_uv / 48.0);
        float minor_line = 1.0 - min(min(minor_grid.x, minor_grid.y), 1.0);

        vec2 major_grid = abs(fract(world_uv / 240.0 - 0.5) - 0.5) / fwidth(world_uv / 240.0);
        float major_line = 1.0 - min(min(major_grid.x, major_grid.y), 1.0);

        if (ruled_grid) {
            vec3 rules = mix(bg_color.rgb, grid_color.rgb, minor_line);
            vec3 major_rule_color = mix(grid_color.rgb, accent_color.rgb, 0.08);
            COLOR = vec4(mix(rules, major_rule_color, major_line), bg_color.a);
        } else {
            // Subtle astrolabe meridian rings around viewport center
            vec2 centered = (UV - vec2(0.5)) * vec2(1.6, 1.0);
            float dist = length(centered);
            float ring1 = smoothstep(0.004, 0.0, abs(dist - 0.32));
            float ring2 = smoothstep(0.004, 0.0, abs(dist - 0.58));
            float rings = show_rings ? (ring1 + ring2) * 0.35 * ring_opacity : 0.0;

            // Subtle starlight twinkle in celestial grid cells
            vec2 star_cell = floor(world_uv / 96.0);
            vec2 star_local = fract(world_uv / 96.0) - vec2(0.5);
            float seed = hash21(star_cell);
            float star = 0.0;
            if (seed > 0.82) {
                float twinkle = 0.5 + 0.5 * sin(anim_time * (1.5 + seed * 3.0) + seed * 6.28);
                star = smoothstep(0.06, 0.0, length(star_local)) * twinkle * 0.45;
            }

            vec3 col = bg_color.rgb;
            col = mix(col, grid_color.rgb, clamp(minor_line * 0.35 + major_line * 0.75, 0.0, 1.0));
            col += accent_color.rgb * (rings + star);

            COLOR = vec4(col, bg_color.a);
        }
    }
}
";

    private const string SolarCoreShaderCode = @"
shader_type canvas_item;
uniform float anim_time = 0.0;

uniform vec4 core_color : source_color = vec4(1.0, 0.725, 0.0, 1.0);
uniform vec4 corona_color : source_color = vec4(0.306, 0.788, 0.690, 1.0);
uniform vec4 highlight_color : source_color = vec4(1.0, 0.96, 0.82, 1.0);

void fragment() {
    vec2 uv = (UV - vec2(0.5)) * 2.0;
    float r = length(uv);
    float angle = atan(uv.y, uv.x);

    float flare = 0.06 * sin(angle * 8.0 + anim_time * 2.4) + 0.04 * cos(angle * 13.0 - anim_time * 3.1);
    float core = smoothstep(0.55 + flare, 0.12, r);
    float corona = smoothstep(1.0, 0.35, r) * (0.65 + 0.35 * sin(anim_time * 3.0 - r * 6.0));
    float ring = smoothstep(0.05, 0.0, abs(r - (0.68 + 0.03 * sin(anim_time * 2.0))));

    vec3 col = mix(corona_color.rgb, core_color.rgb, clamp(core * 1.3, 0.0, 1.0));
    col += highlight_color.rgb * smoothstep(0.28, 0.0, r) * 0.85;
    float alpha = clamp(core + corona * 0.65 + ring * 0.5, 0.0, 1.0);

    COLOR = vec4(col, alpha);
}
";

    private const string AlchemicalFluidShaderCode = @"
shader_type canvas_item;
uniform float anim_time = 0.0;

uniform vec4 fluid_color : source_color = vec4(0.306, 0.788, 0.690, 0.85);
uniform float wave_speed = 2.2;
uniform float fill_ratio = 1.0;

void fragment() {
    float wave = sin(UV.x * 12.0 + anim_time * wave_speed) * 0.035 + cos(UV.x * 7.0 - anim_time * 1.6) * 0.02;
    float meniscus = smoothstep(0.08, 0.0, abs(UV.y - (0.06 + wave)));

    // Rising alchemical micro-bubbles
    vec2 bubble_uv = vec2(UV.x * 6.0, UV.y * 3.0 + anim_time * 0.65);
    vec2 cell = fract(bubble_uv) - vec2(0.5);
    float bubble = smoothstep(0.12, 0.04, length(cell)) * 0.18;

    vec3 col = fluid_color.rgb * (0.82 + 0.25 * (1.0 - UV.y));
    col += vec3(meniscus * 0.32 + bubble);

    // Glass phial cylindrical specular highlight along left & right edges
    float edge_glow = smoothstep(0.18, 0.0, UV.x) * 0.22 + smoothstep(0.85, 1.0, UV.x) * 0.14;
    col += vec3(edge_glow);

    COLOR = vec4(col, fluid_color.a);
}
";

    private const string SpotlightBackdropShaderCode = @"
shader_type canvas_item;
uniform float anim_time = 0.0;

uniform vec4 tint_color : source_color = vec4(0.02, 0.03, 0.06, 0.84);
uniform vec4 glow_color : source_color = vec4(0.831, 0.686, 0.216, 0.14);

void fragment() {
    vec2 centered = UV - vec2(0.5);
    float dist = length(centered * vec2(1.35, 1.0));
    float vignette = smoothstep(0.18, 0.85, dist);
    float scanline = 0.025 * sin(UV.y * 420.0 + anim_time * 4.0);

    vec3 col = mix(tint_color.rgb + glow_color.rgb * (1.0 - vignette), tint_color.rgb * 0.65, vignette);
    col += vec3(scanline);
    float alpha = clamp(tint_color.a + vignette * 0.12, 0.0, 0.95);

    COLOR = vec4(col, alpha);
}
";

    private const string ArmedPulseShaderCode = @"
shader_type canvas_item;
uniform float anim_time = 0.0;

uniform vec4 base_color : source_color = vec4(0.08, 0.12, 0.18, 0.96);
uniform vec4 pulse_color : source_color = vec4(0.306, 0.788, 0.690, 0.35);

void fragment() {
    float wave = 0.5 + 0.5 * sin((UV.x * 4.0 - anim_time * 2.6) + UV.y * 2.0);
    float border_mask = max(
        max(smoothstep(0.06, 0.0, UV.x), smoothstep(0.94, 1.0, UV.x)),
        max(smoothstep(0.12, 0.0, UV.y), smoothstep(0.88, 1.0, UV.y))
    );

    vec3 col = mix(base_color.rgb, pulse_color.rgb, border_mask * wave * 0.65 + wave * 0.08);
    COLOR = vec4(col, base_color.a);
}
";

    public static ShaderMaterial CreateCelestialGridMaterial(CelestialThemeDescriptor palette)
    {
        ArgumentNullException.ThrowIfNull(palette);

        _celestialGridShader ??= new Shader { Code = CelestialGridShaderCode };
        var mat = Animated(new ShaderMaterial { Shader = _celestialGridShader });
        UpdateCelestialGridMaterial(mat, palette, Vector2.Zero, 1.0f);
        return mat;
    }

    public static void UpdateCelestialGridMaterial(
        ShaderMaterial material,
        CelestialThemeDescriptor palette,
        Vector2 cameraOffset,
        float zoom)
    {
        ArgumentNullException.ThrowIfNull(material);
        ArgumentNullException.ThrowIfNull(palette);

        material.SetShaderParameter("bg_color", GodotStyleFactory.ParseHex(palette.CanvasBackgroundHex));
        material.SetShaderParameter("grid_color", GodotStyleFactory.ParseHex(palette.GridLineColorHex));
        material.SetShaderParameter("accent_color", GodotStyleFactory.WithAlpha(palette.PrimaryAccentHex, 0.22f));
        material.SetShaderParameter(_conatusLatticeParameter, palette.Theme == CelestialGraphTheme.RenaissanceCodexDrafting);
        material.SetShaderParameter(_ruledGridParameter, palette.Theme == CelestialGraphTheme.AquinasNaturalLaw);
        material.SetShaderParameter(_showRingsParameter, palette.Theme != CelestialGraphTheme.TabulaRasa);
        material.SetShaderParameter("camera_offset", cameraOffset);
        material.SetShaderParameter("zoom", zoom);
    }

    public static ShaderMaterial CreateSolarCoreMaterial(Color coreColor, Color coronaColor, Color? highlightColor = null)
    {
        _solarCoreShader ??= new Shader { Code = SolarCoreShaderCode };
        var mat = Animated(new ShaderMaterial { Shader = _solarCoreShader });
        mat.SetShaderParameter("core_color", coreColor);
        mat.SetShaderParameter("corona_color", coronaColor);
        if (highlightColor is { } highlight)
        {
            mat.SetShaderParameter("highlight_color", highlight);
        }
        return mat;
    }

    public static ShaderMaterial CreateAlchemicalFluidMaterial(Color fluidColor, float waveSpeed = 2.2f)
    {
        _alchemicalFluidShader ??= new Shader { Code = AlchemicalFluidShaderCode };
        var mat = Animated(new ShaderMaterial { Shader = _alchemicalFluidShader });
        mat.SetShaderParameter("fluid_color", fluidColor);
        mat.SetShaderParameter("wave_speed", waveSpeed);
        return mat;
    }

    public static ShaderMaterial CreateSpotlightBackdropMaterial(Color? glowColor = null)
    {
        _spotlightBackdropShader ??= new Shader { Code = SpotlightBackdropShaderCode };
        var mat = Animated(new ShaderMaterial { Shader = _spotlightBackdropShader });
        if (glowColor.HasValue)
        {
            mat.SetShaderParameter("glow_color", glowColor.Value);
        }

        return mat;
    }

    public static ShaderMaterial CreateArmedPulseMaterial(Color pulseColor)
    {
        _armedPulseShader ??= new Shader { Code = ArmedPulseShaderCode };
        var mat = Animated(new ShaderMaterial { Shader = _armedPulseShader });
        mat.SetShaderParameter("pulse_color", pulseColor);
        return mat;
    }
}
