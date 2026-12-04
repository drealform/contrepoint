using System;
using System.Collections.Generic;
using System.Linq;
using WonderBuild.Presentation.Staging.Common;
using WonderBuild.Presentation.Staging.ViewModels.Graph;

namespace WonderBuild.Presentation.Staging.Services;

public sealed class OrbitPhysicsSimulator
{
    private readonly List<LoadingNodeVertex> _activeNodes = new(32);
    private readonly List<LoadingNodeVertex> _subOrbiters = new(16);
    private double _coreCenterX = -1;
    private double _coreCenterY = -1;
    private TimeSpan _elapsedTime;
    private TimeSpan _lastCoreLineChange;
    private LoadingNodeVertex? _draggedNode;
    private bool _isDragging;
    private bool _hasCoreAnchored;

    /// <summary>
    /// When true (Disable Visual Effects), nodes stay on their orbits but do not revolve; dragging still works.
    /// </summary>
    public bool IsMotionFrozen { get; set; }

    public bool IsDragging => _isDragging;
    public LoadingNodeVertex? DraggedNode => _draggedNode;
    public (double X, double Y) CoreCenter => (_coreCenterX, _coreCenterY);
    public IReadOnlyList<LoadingNodeVertex> ActiveNodes => _activeNodes;
    public IReadOnlyList<LoadingNodeVertex> SubOrbiters => _subOrbiters;

    public void Reset()
    {
        _coreCenterX = -1;
        _coreCenterY = -1;
        _elapsedTime = TimeSpan.Zero;
        _lastCoreLineChange = TimeSpan.Zero;
        _hasCoreAnchored = false;
        _draggedNode = null;
        _isDragging = false;
        _activeNodes.Clear();
        _subOrbiters.Clear();
    }

    public void Tick(
        StagingGraph graph,
        double deltaSeconds,
        double viewportWidth,
        double viewportHeight)
    {
        ArgumentNullException.ThrowIfNull(graph);
        if (deltaSeconds <= 0.0) return;
        if (deltaSeconds > 0.1) deltaSeconds = 0.1;

        _elapsedTime += TimeSpan.FromSeconds(deltaSeconds);
        if (_lastCoreLineChange == TimeSpan.Zero)
        {
            _lastCoreLineChange = _elapsedTime;
        }

        ExtractActiveNodes(graph, out var coreNode);
        if (_activeNodes.Count == 0 && coreNode == null) return;

        EnsureCenterAnchor(viewportWidth, viewportHeight);
        UpdateCorePosition(coreNode);
        UpdateDynamicRays(graph, coreNode);
        UpdateSatellites(deltaSeconds);
        UpdateSubOrbiters(deltaSeconds);
    }

    public bool StartDrag(LoadingNodeVertex node)
    {
        ArgumentNullException.ThrowIfNull(node);
        _draggedNode = node;
        _isDragging = true;
        return true;
    }

    public void UpdateDrag(double pointerX, double pointerY)
    {
        if (!_isDragging || _draggedNode == null) return;

        if (_draggedNode.IsCenterCore)
        {
            _coreCenterX = pointerX;
            _coreCenterY = pointerY;
            _hasCoreAnchored = false;
        }
        else if (!_draggedNode.IsSubOrbiter)
        {
            double dx = pointerX - _coreCenterX;
            double dy = (pointerY - _coreCenterY) / SolarOrbitGeometryHelper.OrbitVerticalScale;
            _draggedNode.CurrentAngleRad = Math.Atan2(dy, dx);
            _draggedNode.OrbitRadius = Math.Clamp(Math.Sqrt((dx * dx) + (dy * dy)), 80.0, 500.0);
        }
    }

    public void EndDrag()
    {
        _isDragging = false;
        _draggedNode = null;
    }

    private void ExtractActiveNodes(StagingGraph graph, out LoadingNodeVertex? coreNode)
    {
        _activeNodes.Clear();
        _subOrbiters.Clear();
        coreNode = null;

        foreach (var v in graph.Vertices)
        {
            if (v is LoadingNodeVertex node)
            {
                if (node.IsCenterCore)
                {
                    coreNode = node;
                }
                else if (node.IsSubOrbiter)
                {
                    _subOrbiters.Add(node);
                }
                else
                {
                    _activeNodes.Add(node);
                }
            }
        }
    }

    private void EnsureCenterAnchor(double viewportWidth, double viewportHeight)
    {
        if (_coreCenterX <= 0 && _coreCenterY <= 0)
        {
            double viewW = viewportWidth > 0 ? viewportWidth : 800.0;
            double viewH = viewportHeight > 0 ? viewportHeight : 600.0;
            _coreCenterX = Math.Floor(viewW / 2.0);
            _coreCenterY = Math.Floor(viewH / 2.0);
        }
    }

    private void UpdateCorePosition(LoadingNodeVertex? coreNode)
    {
        if (coreNode == null) return;

        if (_hasCoreAnchored && (!_isDragging || _draggedNode != coreNode))
        {
            return;
        }

        double size = coreNode.NodeSize > 0 ? coreNode.NodeSize : 80.0;
        coreNode.X = Math.Floor(_coreCenterX - (size / 2.0));
        coreNode.Y = Math.Floor(_coreCenterY - (size / 2.0));
        _hasCoreAnchored = true;
    }

    private void UpdateDynamicRays(StagingGraph graph, LoadingNodeVertex? coreNode)
    {
        // Frozen motion keeps the rays still too.
        if (IsMotionFrozen || coreNode == null || _activeNodes.Count == 0) return;

        TimeSpan timePassed = _elapsedTime - _lastCoreLineChange;
        int seconds = Math.Max(2, 4 - ((int)(graph.SpinnerIntensity * 3)));
        int maxRays = Math.Clamp(1 + ((int)(graph.SpinnerIntensity * 3)), 1, Math.Min(4, _activeNodes.Count));

        if (timePassed > TimeSpan.FromSeconds(seconds))
        {
            lock (graph.ActiveRays)
            {
                while (graph.ActiveRays.Count >= maxRays && graph.ActiveRays.Count > 0)
                {
                    graph.ActiveRays.RemoveAt(0);
                }

                int randomNodeIndex = Random.Shared.Next(_activeNodes.Count);
                LoadingNodeVertex targetNode = _activeNodes[randomNodeIndex];
                string mediumColor = LoadingGraphFactory.ComputeMediumColor(coreNode.AccentColor, targetNode.AccentColor);

                if (!graph.ActiveRays.Any(r => r.PlanetId == targetNode.Id))
                {
                    graph.ActiveRays.Add(new SolarRayTarget(targetNode.Id, mediumColor));
                }
            }

            _lastCoreLineChange = _elapsedTime;
        }
    }

    private void UpdateSatellites(double deltaSeconds)
    {
        for (int i = 0; i < _activeNodes.Count; i++)
        {
            var node = _activeNodes[i];

            if (!IsMotionFrozen && (!_isDragging || _draggedNode != node))
            {
                node.CurrentAngleRad += node.OrbitSpeedRadPerSec * deltaSeconds;
                if (node.CurrentAngleRad > Math.PI * 2) node.CurrentAngleRad -= Math.PI * 2;
                else if (node.CurrentAngleRad < -Math.PI * 2) node.CurrentAngleRad += Math.PI * 2;
            }

            double size = node.NodeSize > 0 ? node.NodeSize : 48.0;
            double radiusY = node.OrbitRadius * SolarOrbitGeometryHelper.OrbitVerticalScale;
            node.X = _coreCenterX + (node.OrbitRadius * Math.Cos(node.CurrentAngleRad)) - (size / 2.0);
            node.Y = _coreCenterY + (radiusY * Math.Sin(node.CurrentAngleRad)) - (size / 2.0);
        }
    }

    private void UpdateSubOrbiters(double deltaSeconds)
    {
        for (int i = 0; i < _subOrbiters.Count; i++)
        {
            var subNode = _subOrbiters[i];

            LoadingNodeVertex? parent = null;
            for (int p = 0; p < _activeNodes.Count; p++)
            {
                if (string.Equals(_activeNodes[p].Id, subNode.ParentSatelliteId, StringComparison.Ordinal))
                {
                    parent = _activeNodes[p];
                    break;
                }
            }

            if (parent == null) continue;

            if (!IsMotionFrozen)
            {
                subNode.CurrentAngleRad += subNode.OrbitSpeedRadPerSec * deltaSeconds;
                if (subNode.CurrentAngleRad > Math.PI * 2) subNode.CurrentAngleRad -= Math.PI * 2;
                else if (subNode.CurrentAngleRad < -Math.PI * 2) subNode.CurrentAngleRad += Math.PI * 2;
            }

            double parentRadiusY = parent.OrbitRadius * SolarOrbitGeometryHelper.OrbitVerticalScale;
            double parentCenterX = _coreCenterX + (parent.OrbitRadius * Math.Cos(parent.CurrentAngleRad));
            double parentCenterY = _coreCenterY + (parentRadiusY * Math.Sin(parent.CurrentAngleRad));

            double subRadiusY = subNode.OrbitRadius * SolarOrbitGeometryHelper.OrbitVerticalScale;
            double subSize = subNode.NodeSize > 0 ? subNode.NodeSize : 18.0;
            subNode.X = parentCenterX + (subNode.OrbitRadius * Math.Cos(subNode.CurrentAngleRad)) - (subSize / 2.0);
            subNode.Y = parentCenterY + (subRadiusY * Math.Sin(subNode.CurrentAngleRad)) - (subSize / 2.0);
        }
    }
}