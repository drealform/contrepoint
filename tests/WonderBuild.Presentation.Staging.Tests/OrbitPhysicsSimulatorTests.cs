using System;
using WonderBuild.Presentation.Services;
using WonderBuild.Presentation.Staging.ViewModels.Graph;
using Xunit;
using WonderBuild.Presentation.Staging.Services;

namespace WonderBuild.Presentation.Tests;

public sealed class OrbitPhysicsSimulatorTests
{
    [Fact]
    public void Tick_DeltaZeroOrNegative_DoesNotAdvanceTimeOrCrash()
    {
        var simulator = new OrbitPhysicsSimulator();
        var graph = new StagingGraph();
        var core = new LoadingNodeVertex { Id = "core", OrbitRadius = 0, NodeSize = 80 };
        graph.AddVertex(core);

        simulator.Tick(graph, 0.0, 800, 600);
        simulator.Tick(graph, -0.5, 800, 600);

        Assert.Equal(-1, simulator.CoreCenter.X);
        Assert.Equal(-1, simulator.CoreCenter.Y);
    }

    [Fact]
    public void Tick_PositionsCoreNodeAtViewportCenter()
    {
        var simulator = new OrbitPhysicsSimulator();
        var graph = new StagingGraph();
        var core = new LoadingNodeVertex { Id = "core", OrbitRadius = 0, NodeSize = 80 };
        graph.AddVertex(core);

        simulator.Tick(graph, 0.05, 800, 600);

        // Viewport 800x600 -> center is (400, 300)
        Assert.Equal(400, simulator.CoreCenter.X);
        Assert.Equal(300, simulator.CoreCenter.Y);
        // coreNode.X = 400 - (80 / 2) = 360
        // coreNode.Y = 300 - (80 / 2) = 260
        Assert.Equal(360, core.X);
        Assert.Equal(260, core.Y);
    }

    [Fact]
    public void Tick_OrbitsSatellitesAroundCenter()
    {
        var simulator = new OrbitPhysicsSimulator();
        var graph = new StagingGraph();
        var core = new LoadingNodeVertex { Id = "core", OrbitRadius = 0, NodeSize = 80 };
        var satellite = new LoadingNodeVertex
        {
            Id = "sat1",
            OrbitRadius = 100.0,
            OrbitSpeedRadPerSec = 2.0,
            CurrentAngleRad = 0.0,
            NodeSize = 40.0
        };
        graph.AddVertex(core);
        graph.AddVertex(satellite);

        // delta = 0.05s -> angle advances by 2.0 * 0.05 = 0.1 rad
        simulator.Tick(graph, 0.05, 800, 600);

        Assert.Equal(0.1, satellite.CurrentAngleRad, precision: 4);

        // The satellite sits on its orbit around the core: within the orbit radius of the core centre,
        // just past angle 0 (to the right of the core and slightly below it).
        AssertOrbits(satellite, simulator.CoreCenter.X, simulator.CoreCenter.Y, 100.0);
    }

    [Fact]
    public void Tick_MotionFrozen_PlacesNodesOnOrbitWithoutAdvancing()
    {
        var simulator = new OrbitPhysicsSimulator { IsMotionFrozen = true };
        var graph = new StagingGraph();
        var core = new LoadingNodeVertex { Id = "core", OrbitRadius = 0, NodeSize = 80 };
        var satellite = new LoadingNodeVertex
        {
            Id = "sat1",
            OrbitRadius = 100.0,
            OrbitSpeedRadPerSec = 2.0,
            CurrentAngleRad = 0.0,
            NodeSize = 40.0
        };
        var subOrbiter = new LoadingNodeVertex
        {
            Id = "sub1",
            ParentSatelliteId = "sat1",
            OrbitRadius = 30.0,
            OrbitSpeedRadPerSec = 2.0,
            CurrentAngleRad = 0.0,
            NodeSize = 10.0
        };
        graph.AddVertex(core);
        graph.AddVertex(satellite);
        graph.AddVertex(subOrbiter);

        simulator.Tick(graph, 0.05, 800, 600);
        simulator.Tick(graph, 0.05, 800, 600);

        Assert.Equal(0.0, satellite.CurrentAngleRad);
        Assert.Equal(0.0, subOrbiter.CurrentAngleRad);
        // Angle 0: the satellite sits exactly right of the core centre (400, 300).
        Assert.Equal((500.0, 300.0), Center(satellite));
        Assert.Equal((530.0, 300.0), Center(subOrbiter));

        // Unfreezing resumes the orbit.
        simulator.IsMotionFrozen = false;
        simulator.Tick(graph, 0.05, 800, 600);
        Assert.Equal(0.1, satellite.CurrentAngleRad, precision: 4);
    }

    [Fact]
    public void Tick_DeltaClampedToPointOneMax()
    {
        var simulator = new OrbitPhysicsSimulator();
        var graph = new StagingGraph();
        var core = new LoadingNodeVertex { Id = "core", OrbitRadius = 0, NodeSize = 80 };
        var satellite = new LoadingNodeVertex
        {
            Id = "sat1",
            OrbitRadius = 100.0,
            OrbitSpeedRadPerSec = 1.0,
            CurrentAngleRad = 0.0
        };
        graph.AddVertex(core);
        graph.AddVertex(satellite);

        // Passing 10.0 seconds: simulator clamps deltaSeconds to 0.1
        // Angle should advance by 1.0 * 0.1 = 0.1 rad, not 10.0 rad
        simulator.Tick(graph, 10.0, 800, 600);

        Assert.Equal(0.1, satellite.CurrentAngleRad, precision: 4);
    }

    [Fact]
    public void Tick_SubOrbiters_OrbitParentSatellite()
    {
        var simulator = new OrbitPhysicsSimulator();
        var graph = new StagingGraph();
        var core = new LoadingNodeVertex { Id = "core", OrbitRadius = 0, NodeSize = 80 };
        var parentSat = new LoadingNodeVertex
        {
            Id = "sat1",
            OrbitRadius = 100.0,
            OrbitSpeedRadPerSec = 0.0,
            CurrentAngleRad = 0.0,
            NodeSize = 40.0
        };
        var subOrbiter = new LoadingNodeVertex
        {
            Id = "sub1",
            ParentSatelliteId = "sat1",
            OrbitRadius = 30.0,
            OrbitSpeedRadPerSec = 2.0,
            CurrentAngleRad = 0.0,
            NodeSize = 10.0
        };
        graph.AddVertex(core);
        graph.AddVertex(parentSat);
        graph.AddVertex(subOrbiter);

        simulator.Tick(graph, 0.05, 800, 600);

        Assert.Equal(0.1, subOrbiter.CurrentAngleRad, precision: 4);

        // The sub-orbiter circles its parent satellite, not the core.
        AssertOrbits(subOrbiter, Center(parentSat).X, Center(parentSat).Y, 30.0);
    }

    [Fact]
    public void Drag_Lifecycle_UpdatesPositionAndRadiusCorrectly()
    {
        var simulator = new OrbitPhysicsSimulator();
        var graph = new StagingGraph();
        var core = new LoadingNodeVertex { Id = "core", OrbitRadius = 0, NodeSize = 80 };
        var satellite = new LoadingNodeVertex
        {
            Id = "sat1",
            OrbitRadius = 100.0,
            OrbitSpeedRadPerSec = 1.0,
            CurrentAngleRad = 0.0
        };
        graph.AddVertex(core);
        graph.AddVertex(satellite);

        simulator.Tick(graph, 0.016, 800, 600); // core center at (400, 300)

        // Start drag on satellite
        Assert.True(simulator.StartDrag(satellite));
        Assert.True(simulator.IsDragging);
        Assert.Same(satellite, simulator.DraggedNode);

        // Drag straight below the core: the satellite's orbit is re-aimed at the pointer
        simulator.UpdateDrag(400, 450);
        Assert.Equal(Math.PI / 2.0, satellite.CurrentAngleRad, precision: 4);
        Assert.True(satellite.OrbitRadius > 100.0);

        // While dragged it does not auto-rotate, and the next tick places it under the pointer
        simulator.Tick(graph, 0.05, 800, 600);
        Assert.Equal(Math.PI / 2.0, satellite.CurrentAngleRad, precision: 4);
        var (x, y) = Center(satellite);
        Assert.Equal(400.0, x, precision: 3);
        Assert.Equal(450.0, y, precision: 3);

        // End drag
        simulator.EndDrag();
        Assert.False(simulator.IsDragging);
        Assert.Null(simulator.DraggedNode);

        // Now ticks resume auto-orbiting
        simulator.Tick(graph, 0.05, 800, 600);
        Assert.True(satellite.CurrentAngleRad > Math.PI / 2.0);
    }

    [Fact]
    public void Drag_ClampsOrbitRadiusBetweenMinAndMax()
    {
        var simulator = new OrbitPhysicsSimulator();
        var graph = new StagingGraph();
        var core = new LoadingNodeVertex { Id = "core", OrbitRadius = 0, NodeSize = 80 };
        var satellite = new LoadingNodeVertex { Id = "sat1", OrbitRadius = 100.0 };
        graph.AddVertex(core);
        graph.AddVertex(satellite);

        simulator.Tick(graph, 0.016, 800, 600); // core at (400, 300)
        simulator.StartDrag(satellite);

        // Drag very close: distance = 10 (should clamp to min 80.0)
        simulator.UpdateDrag(410, 300);
        Assert.Equal(80.0, satellite.OrbitRadius);

        // Drag very far: distance = 1000 (should clamp to max 500.0)
        simulator.UpdateDrag(1400, 300);
        Assert.Equal(500.0, satellite.OrbitRadius);
    }

    [Fact]
    public void Drag_CoreNode_MovesCoreCenter()
    {
        var simulator = new OrbitPhysicsSimulator();
        var graph = new StagingGraph();
        var core = new LoadingNodeVertex { Id = "core", OrbitRadius = 0, NodeSize = 80 };
        graph.AddVertex(core);

        simulator.Tick(graph, 0.016, 800, 600);
        simulator.StartDrag(core);

        simulator.UpdateDrag(250, 150);

        Assert.Equal(250, simulator.CoreCenter.X);
        Assert.Equal(150, simulator.CoreCenter.Y);
    }

    [Fact]
    public void Reset_ClearsAllSimulationState()
    {
        var simulator = new OrbitPhysicsSimulator();
        var graph = new StagingGraph();
        var core = new LoadingNodeVertex { Id = "core", OrbitRadius = 0, NodeSize = 80 };
        var satellite = new LoadingNodeVertex { Id = "sat1", OrbitRadius = 100 };
        graph.AddVertex(core);
        graph.AddVertex(satellite);

        simulator.Tick(graph, 0.05, 800, 600);
        simulator.StartDrag(satellite);

        simulator.Reset();

        Assert.False(simulator.IsDragging);
        Assert.Null(simulator.DraggedNode);
        Assert.Equal((-1, -1), simulator.CoreCenter);
        Assert.Empty(simulator.ActiveNodes);
        Assert.Empty(simulator.SubOrbiters);
    }

    private static (double X, double Y) Center(LoadingNodeVertex node) => (node.X + node.NodeSize / 2, node.Y + node.NodeSize / 2);

    /// <summary>
    /// The node is on an orbit of the given radius around (centerX, centerY) and has moved just past angle 0:
    /// to the right of the centre and slightly below it. The orbit may be flattened, so only bounds are checked.
    /// </summary>
    private static void AssertOrbits(LoadingNodeVertex node, double centerX, double centerY, double radius)
    {
        var (x, y) = Center(node);
        double dx = x - centerX;
        double dy = y - centerY;
        double distance = Math.Sqrt(dx * dx + dy * dy);

        Assert.InRange(distance, radius / 2, radius + 1e-6);
        Assert.True(dx > 0, $"expected the node right of its centre, dx={dx}");
        Assert.True(dy > 0 && dy < dx, $"expected the node slightly below its centre, dy={dy}");
    }
}
