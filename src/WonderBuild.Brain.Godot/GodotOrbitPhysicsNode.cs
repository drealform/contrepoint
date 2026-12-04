using System;
using System.Collections.Generic;
using Godot;
using WonderBuild.Brain.Godot.Effects;
using WonderBuild.Brain.Godot.Themes;
using WonderBuild.Brain.Godot.Views.Components;
using WonderBuild.Core.Configuration;
using WonderBuild.Presentation.Staging.Common;
using WonderBuild.Presentation.Staging.Services;
using WonderBuild.Presentation.Staging.ViewModels.Graph;

namespace WonderBuild.Brain.Godot;

/// <summary>
/// Interactive Heliocentric Solar System physics &amp; custom 2D vector renderer node for Godot 4.7.
/// Executes <see cref="OrbitPhysicsSimulator"/> in zero-allocation per-frame hot paths and draws
/// concentric orbital tracks, moon tethers, and solar energy rays.
/// </summary>
public partial class GodotOrbitPhysicsNode : Node2D
{
    private const float MinBadgeSize = 28.0f;
    private const float RingDashLength = 6.0f;
    private const float RingGapLength = 4.0f;
    private const float RingRevolutionsPerSecond = 0.5f;
    private const float GlowPulsesPerSecond = 0.8f;
    private const int PlanetOrbitSegments = 64;
    private const int MoonOrbitSegments = 36;

    private readonly OrbitPhysicsSimulator _simulator = new();
    private readonly Dictionary<string, Control> _nodeVisuals = new(StringComparer.Ordinal);
    private readonly HashSet<string> _drawnMoonParents = new(StringComparer.Ordinal);
    private readonly List<SolarRayTarget> _rayBuffer = new(16);
    private readonly Vector2[] _planetOrbitPoints = new Vector2[PlanetOrbitSegments + 1];
    private readonly Vector2[] _moonOrbitPoints = new Vector2[MoonOrbitSegments + 1];

    private StagingGraph? _stagingGraph;
    private Control? _planRootVisual;
    private ChangeSetRootVertex? _planRootVertex;
    private LoadingNodeVertex? _coreNode;
    private CpuParticles2D? _solarParticles;
    private ColorRect? _solarShaderDisc;
    private float _viewportWidth = 1280.0f;
    private float _viewportHeight = 760.0f;
    private bool _isActive;
    private bool _visualEffectsEnabled = true;
    private float _ringPhase;
    private float _glowPhase;
    private StagingGraphBrushSet _brushes = StagingGraphBrushSet.Get(CelestialGraphTheme.CopernicanHeliocentric);

    public OrbitPhysicsSimulator Simulator => _simulator;
    public bool IsRunning => _isActive;

    public void ApplyBrushes(StagingGraphBrushSet brushes)
    {
        ArgumentNullException.ThrowIfNull(brushes);
        _brushes = brushes;
    }

    internal void ApplyVisualEffects(bool enabled)
    {
        _visualEffectsEnabled = enabled;
        _simulator.IsMotionFrozen = !enabled;
        if (_solarShaderDisc != null)
        {
            _solarShaderDisc.Visible = enabled;
        }

        if (_solarParticles != null)
        {
            _solarParticles.Emitting = enabled;
            _solarParticles.Visible = enabled;
        }

        QueueRedraw();
    }

    public void ConfigureViewportSize(float width, float height)
    {
        if (width > 0) _viewportWidth = width;
        if (height > 0) _viewportHeight = height;
    }

    public void SetGraph(StagingGraph? graph, bool isGenerating = true)
    {
        _stagingGraph = graph;
        _simulator.Reset();
        ClearVisuals();

        if (!isGenerating || graph == null || graph.VertexCount == 0)
        {
            _isActive = false;
            Visible = false;
            SetProcess(false);
            QueueRedraw();
            return;
        }

        bool hasLoadingNodes = false;
        foreach (var v in graph.Vertices)
        {
            if (v is LoadingNodeVertex)
            {
                hasLoadingNodes = true;
                break;
            }
        }

        if (!hasLoadingNodes)
        {
            _isActive = false;
            Visible = false;
            SetProcess(false);
            QueueRedraw();
            return;
        }

        _isActive = true;
        Visible = true;
        BuildOrbitalVisuals(graph);
        SetProcess(true);
        QueueRedraw();
    }

    private void BuildOrbitalVisuals(StagingGraph graph)
    {
        foreach (var v in graph.Vertices)
        {
            if (v is LoadingNodeVertex loadingNode)
            {
                var badge = CreatePlanetBadge(loadingNode);
                AddChild(badge);
                _nodeVisuals[loadingNode.Id] = badge;

                if (loadingNode.IsCenterCore)
                {
                    _coreNode = loadingNode;
                }
            }
            else if (v is ChangeSetRootVertex planRoot)
            {
                _planRootVertex = planRoot;
                _planRootVisual = CreatePlanRootPreviewBadge(planRoot);
                AddChild(_planRootVisual);
            }
        }
    }

    private Control CreatePlanetBadge(LoadingNodeVertex node)
    {
        float size = Math.Max(MinBadgeSize, (float)node.NodeSize);
        var accent = GodotStyleFactory.ParseHex(node.AccentColor);

        var container = new Control
        {
            CustomMinimumSize = new Vector2(size, size),
            Size = new Vector2(size, size),
            MouseFilter = Control.MouseFilterEnum.Pass
        };

        if (node.IsCenterCore)
        {
            bool monochrome = WpfColors.CurrentTheme == CelestialGraphTheme.AquinasNaturalLaw;
            var corona = monochrome ? _brushes.Starlight : new Color(1.0f, 0.85f, 0.35f);
            var particles = monochrome ? _brushes.BrassBright : new Color(1.0f, 0.9f, 0.4f);
            _solarShaderDisc = new ColorRect
            {
                CustomMinimumSize = new Vector2(size * 1.45f, size * 1.45f),
                Size = new Vector2(size * 1.45f, size * 1.45f),
                Position = new Vector2(-size * 0.225f, -size * 0.225f),
                Material = GodotShaderLibrary.CreateSolarCoreMaterial(accent, corona, monochrome ? Colors.White : null),
                Visible = _visualEffectsEnabled,
                MouseFilter = Control.MouseFilterEnum.Ignore
            };
            container.AddChild(_solarShaderDisc);

            _solarParticles = GodotVfxHelper.CreateSolarCoronaEmitter(accent, particles);
            _solarParticles.Position = new Vector2(size / 2.0f, size / 2.0f);
            _solarParticles.Emitting = _visualEffectsEnabled;
            _solarParticles.Visible = _visualEffectsEnabled;
            container.AddChild(_solarParticles);
        }

        float coreInset = Math.Min(8.0f, size * 0.15f);
        float coreSize = size - (coreInset * 2.0f);
        int radius = (int)Math.Ceiling(coreSize / 2.0f);
        var panel = new PanelContainer
        {
            CustomMinimumSize = new Vector2(coreSize, coreSize),
            Size = new Vector2(coreSize, coreSize),
            Position = new Vector2(coreInset, coreInset),
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        var coreStyle = GodotStyleFactory.CreateBadgeStyle(
            new Color(_brushes.OrbitalCoreBackground, 0.95f),
            accent,
            cornerRadius: radius,
            padX: 2,
            padY: 2);
        coreStyle.BorderWidthLeft = 2;
        coreStyle.BorderWidthTop = 2;
        coreStyle.BorderWidthRight = 2;
        coreStyle.BorderWidthBottom = 2;
        coreStyle.AntiAliasing = true;
        panel.AddThemeStyleboxOverride("panel", coreStyle);

        var glyphLabel = new Label
        {
            Text = node.IsCenterCore ? "☉" : (node.IsSubOrbiter ? "•" : "◈"),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        glyphLabel.AddThemeColorOverride("font_color", accent.Lightened(0.2f));
        glyphLabel.SetAppFontSize(node.IsCenterCore ? 20 : (node.IsSubOrbiter ? 10 : 13));
        panel.AddChild(glyphLabel);
        container.AddChild(panel);

        if (!node.IsSubOrbiter && !string.IsNullOrWhiteSpace(node.Label))
        {
            var titleLabel = new Label
            {
                Text = node.Label,
                Position = new Vector2(-24.0f, size + 3.0f),
                CustomMinimumSize = new Vector2(size + 48.0f, 18.0f),
                HorizontalAlignment = HorizontalAlignment.Center
            };
            titleLabel.AddThemeColorOverride("font_color", accent);
            titleLabel.SetAppFontSize(10);
            titleLabel.AddThemeFontOverride("font", GodotFonts.GraphBold);
            container.AddChild(titleLabel);
        }

        return container;
    }

    private Control CreatePlanRootPreviewBadge(ChangeSetRootVertex root)
    {
        var accent = _brushes.GoldSolar;
        var panel = new PanelContainer
        {
            CustomMinimumSize = new Vector2(280, 96),
            Size = new Vector2(280, 96)
        };
        panel.AddThemeStyleboxOverride(
            "panel",
            GodotStyleFactory.CreateBadgeStyle(
                new Color(_brushes.SurfaceBackground, 0.95f),
                accent,
                cornerRadius: _brushes.NodeCornerRadius,
                padX: 12,
                padY: 8));

        var vbox = new VBoxContainer();
        var header = new Label
        {
            Text = "☉ ARCHITECTURAL STRATEGY LOCKED",
            AutowrapMode = TextServer.AutowrapMode.WordSmart
        };
        header.AddThemeColorOverride("font_color", accent);
        header.SetAppFontSize(11);
        header.AddThemeFontOverride("font", GodotFonts.GraphBold);

        var summary = new Label
        {
            Text = string.IsNullOrWhiteSpace(root.ArchitecturalNotes) ? root.DisplayTitle : root.ArchitecturalNotes,
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            MaxLinesVisible = 3
        };
        summary.AddThemeColorOverride("font_color", _brushes.TextPrimary);
        summary.SetAppFontSize(12);

        vbox.AddChild(header);
        vbox.AddChild(summary);
        panel.AddChild(vbox);
        return panel;
    }

    public override void _Process(double delta)
    {
        if (!_isActive || _stagingGraph == null)
        {
            return;
        }

        _simulator.Tick(_stagingGraph, delta, _viewportWidth, _viewportHeight);
        if (_visualEffectsEnabled)
        {
            _ringPhase = (_ringPhase + ((float)delta * Mathf.Tau * RingRevolutionsPerSecond)) % Mathf.Tau;
            _glowPhase = (_glowPhase + ((float)delta * Mathf.Tau * GlowPulsesPerSecond)) % Mathf.Tau;
        }

        if (_simulator.ActiveNodes.Count == 0 && _simulator.SubOrbiters.Count == 0)
        {
            _isActive = false;
            SetProcess(false);
            return;
        }

        var activeNodes = _simulator.ActiveNodes;
        for (int i = 0; i < activeNodes.Count; i++)
        {
            var node = activeNodes[i];
            if (_nodeVisuals.TryGetValue(node.Id, out var visualNode))
            {
                visualNode.Position = new Vector2((float)node.X, (float)node.Y);
            }
        }

        var subOrbiters = _simulator.SubOrbiters;
        for (int i = 0; i < subOrbiters.Count; i++)
        {
            var subNode = subOrbiters[i];
            if (_nodeVisuals.TryGetValue(subNode.Id, out var visualNode))
            {
                visualNode.Position = new Vector2((float)subNode.X, (float)subNode.Y);
            }
        }

        if (_coreNode != null && _nodeVisuals.TryGetValue(_coreNode.Id, out var coreVisual))
        {
            coreVisual.Position = new Vector2((float)_coreNode.X, (float)_coreNode.Y);
        }

        if (_planRootVisual != null && _planRootVertex != null)
        {
            var (coreCenterX, coreCenterY) = SolarOrbitGeometryHelper.ResolveCoreCenter(_simulator.CoreCenter);
            var (planX, planY) = SolarOrbitGeometryHelper.CalculatePlanRootPosition(coreCenterX, coreCenterY);
            _planRootVisual.Position = new Vector2((float)planX, (float)planY);
        }

        QueueRedraw();
    }

    public override void _Draw()
    {
        if (!_isActive || _stagingGraph == null || _coreNode == null)
        {
            return;
        }

        float coreCenterX = (float)(_coreNode.X + (_coreNode.NodeSize / 2.0));
        float coreCenterY = (float)(_coreNode.Y + (_coreNode.NodeSize / 2.0));
        var centerPoint = new Vector2(coreCenterX, coreCenterY);

        // 1. Concentric planetary orbits around the Sun
        var activeNodes = _simulator.ActiveNodes;
        for (int i = 0; i < activeNodes.Count; i++)
        {
            var planet = activeNodes[i];
            if (!planet.IsCenterCore && !planet.IsSubOrbiter && planet.OrbitRadius > 0)
            {
                var orbitColor = GodotStyleFactory.WithAlpha(planet.AccentColor, 0.24f);
                float radiusX = (float)planet.OrbitRadius;
                float radiusY = (float)(planet.OrbitRadius * SolarOrbitGeometryHelper.OrbitVerticalScale);
                DrawOrbitEllipse(centerPoint, radiusX, radiusY, _planetOrbitPoints, orbitColor, 1.3f);
            }
        }

        // 2. Satellite mini-orbits and radial gravitational tethers
        _drawnMoonParents.Clear();
        var subOrbiters = _simulator.SubOrbiters;
        for (int i = 0; i < subOrbiters.Count; i++)
        {
            var moon = subOrbiters[i];
            if (string.IsNullOrEmpty(moon.ParentSatelliteId))
            {
                continue;
            }

            LoadingNodeVertex? parent = FindActivePlanetById(moon.ParentSatelliteId);
            if (parent == null)
            {
                continue;
            }

            double parentCenterX = parent.X + (parent.NodeSize / 2.0);
            double parentCenterY = parent.Y + (parent.NodeSize / 2.0);

            if (_drawnMoonParents.Add(moon.ParentSatelliteId))
            {
                var moonOrbitColor = GodotStyleFactory.WithAlpha(parent.AccentColor, 0.18f);
                float moonRadiusX = (float)moon.OrbitRadius;
                float moonRadiusY = (float)(moon.OrbitRadius * SolarOrbitGeometryHelper.OrbitVerticalScale);
                DrawOrbitEllipse(
                    new Vector2((float)parentCenterX, (float)parentCenterY),
                    moonRadiusX,
                    moonRadiusY,
                    _moonOrbitPoints,
                    moonOrbitColor,
                    1.0f);
            }

            double moonCenterX = moon.X + (moon.NodeSize / 2.0);
            double moonCenterY = moon.Y + (moon.NodeSize / 2.0);

            if (SolarOrbitGeometryHelper.TryCalculatePerimeterTether(
                    parentCenterX,
                    parentCenterY,
                    parent.NodeSize / 2.0,
                    moonCenterX,
                    moonCenterY,
                    moon.NodeSize / 2.0,
                    out var seg))
            {
                var start = new Vector2((float)seg.StartX, (float)seg.StartY);
                var end = new Vector2((float)seg.EndX, (float)seg.EndY);
                DrawLine(start, end, GodotStyleFactory.WithAlpha(moon.AccentColor, 0.42f), 1.1f, true);
                DrawCircle(end, 2.0f, GodotStyleFactory.WithAlpha(moon.AccentColor, 0.85f));
            }
        }

        if (_visualEffectsEnabled)
        {
            DrawLoadingNodeHalos(activeNodes);
            DrawLoadingNodeHalos(subOrbiters);
        }

        // 3. Dynamic solar rays connecting the Sun to targeted planets
        if (_stagingGraph.ActiveRays is { Count: > 0 })
        {
            _rayBuffer.Clear();
            lock (_stagingGraph.ActiveRays)
            {
                for (int i = 0; i < _stagingGraph.ActiveRays.Count; i++)
                {
                    _rayBuffer.Add(_stagingGraph.ActiveRays[i]);
                }
            }

            for (int i = 0; i < _rayBuffer.Count; i++)
            {
                var ray = _rayBuffer[i];
                var targetPlanet = FindActivePlanetById(ray.PlanetId);
                if (targetPlanet == null)
                {
                    continue;
                }

                double targetCenterX = targetPlanet.X + (targetPlanet.NodeSize / 2.0);
                double targetCenterY = targetPlanet.Y + (targetPlanet.NodeSize / 2.0);

                if (SolarOrbitGeometryHelper.TryCalculatePerimeterTether(
                        coreCenterX,
                        coreCenterY,
                        _coreNode.NodeSize / 2.0,
                        targetCenterX,
                        targetCenterY,
                        targetPlanet.NodeSize / 2.0,
                        out var seg))
                {
                    var start = new Vector2((float)seg.StartX, (float)seg.StartY);
                    var end = new Vector2((float)seg.EndX, (float)seg.EndY);
                    string hex = ray.RayColor ?? "#4EC9B0";

                    if (_visualEffectsEnabled)
                    {
                        DrawLine(start, end, GodotStyleFactory.WithAlpha(hex, 0.22f), 4.0f, true);
                    }
                    DrawLine(start, end, GodotStyleFactory.WithAlpha(hex, 0.86f), 1.5f, true);
                    DrawCircle(start, 2.5f, GodotStyleFactory.WithAlpha(hex, 0.92f));
                    DrawCircle(end, 3.0f, GodotStyleFactory.WithAlpha(hex, 0.92f));
                }
            }
        }
    }

    private void DrawOrbitEllipse(Vector2 center, float radiusX, float radiusY, Vector2[] points, Color color, float width)
    {
        int segments = points.Length - 1;
        for (int i = 0; i < segments; i++)
        {
            float angle = (Mathf.Tau * i) / segments;
            points[i] = new Vector2(center.X + (radiusX * Mathf.Cos(angle)), center.Y + (radiusY * Mathf.Sin(angle)));
        }

        points[segments] = points[0];
        DrawPolyline(points, color, width, antialiased: true);
    }

    private void DrawLoadingNodeHalos(IReadOnlyList<LoadingNodeVertex> nodes)
    {
        float pulse = 0.5f + (0.5f * Mathf.Sin(_glowPhase));
        for (int i = 0; i < nodes.Count; i++)
        {
            var node = nodes[i];
            float size = Math.Max(MinBadgeSize, (float)node.NodeSize);
            var center = new Vector2((float)node.X + (size * 0.5f), (float)node.Y + (size * 0.5f));
            var accent = GodotStyleFactory.ParseHex(node.AccentColor);
            float radius = size * 0.5f;

            DrawCircle(center, radius * (1.0f + (0.08f * pulse)), new Color(accent, 0.18f + (0.12f * pulse)));
            DrawDashedRing(center, radius - 4.0f, new Color(accent, 0.9f));
        }
    }

    private void DrawDashedRing(Vector2 center, float radius, Color color)
    {
        if (radius <= 2.0f) return;
        float dashAngle = RingDashLength / radius;
        float periodAngle = (RingDashLength + RingGapLength) / radius;
        int dashCount = Math.Max(4, (int)(Mathf.Tau / periodAngle));
        float step = Mathf.Tau / dashCount;
        for (int d = 0; d < dashCount; d++)
        {
            float start = _ringPhase + (d * step);
            DrawArc(center, radius, start, start + Math.Min(dashAngle, step * 0.7f), 4, color, 2.0f, true);
        }
    }

    public bool TryBeginDragAt(Vector2 localPos)
    {
        if (!_isActive) return false;

        var activeNodes = _simulator.ActiveNodes;
        for (int i = 0; i < activeNodes.Count; i++)
        {
            var node = activeNodes[i];
            var rect = new Rect2((float)node.X, (float)node.Y, (float)node.NodeSize, (float)node.NodeSize);
            if (rect.HasPoint(localPos))
            {
                _simulator.StartDrag(node);
                return true;
            }
        }

        return false;
    }

    public bool UpdateDrag(Vector2 localPos)
    {
        if (!_simulator.IsDragging) return false;
        _simulator.UpdateDrag(localPos.X, localPos.Y);
        return true;
    }

    public bool EndDrag()
    {
        if (!_simulator.IsDragging) return false;
        _simulator.EndDrag();
        return true;
    }

    private LoadingNodeVertex? FindActivePlanetById(string id)
    {
        var activeNodes = _simulator.ActiveNodes;
        for (int i = 0; i < activeNodes.Count; i++)
        {
            if (string.Equals(activeNodes[i].Id, id, StringComparison.Ordinal))
            {
                return activeNodes[i];
            }
        }

        return null;
    }

    private void ClearVisuals()
    {
        _coreNode = null;
        _planRootVertex = null;
        _planRootVisual = null;
        _solarParticles = null;
        _solarShaderDisc = null;
        _nodeVisuals.Clear();

        foreach (Node child in GetChildren())
        {
            child.QueueFree();
        }
    }
}
