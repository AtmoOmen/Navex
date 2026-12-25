using System.Numerics;
using Navex.Core.Build;
using Navex.Core.Build.Enums;
using Navex.Core.Build.Flight;
using Navex.Core.Build.Ground;
using Navex.Core.Build.Models;
using Navex.Core.Data;
using Navex.Core.Geometry;
using Navex.Core.Navigation.Enums;
using Navex.Core.Query.Flight;
using Navex.Core.Query.Ground;
using Navex.Core.Query.Hybrid;
using Navex.Core.Plan;

namespace Navex.Tests;

public sealed class NavigationEngineTests
{
    [Fact]
    public void DiveTargetOutsideTransitionGridUsesNearbyOpenVoxel()
    {
        var scene = CreateOpenGround();
        var g = new GroundNavBuilder().Build("dive-test", scene, new());
        try
        {
            var layer = new Navex.Core.Data.Ground.DiveLayerData(-2, -2, 4, 1, 1, [24f], [12f]);
            var ground = new GroundNavData(g.Metadata, g.Mesh, diveLayer: layer);
            var flight = new FlightNavBuilder().Build("dive-test", scene, new());
            var data = new NavData("dive-test", ground, flight, LogicalLinkSet.Empty);
            var planner = new HybridPlanner(new GroundPlanner(), new FlightPlanner(), new GroundSpatialQuery(), new FlightSpatialQuery());
            var target = new Vector3(4f, 0f, 4f);
            Assert.False(layer.IsUnderwater(target));
            Assert.True(flight.Volume.IsSolidWorld(target));
            var route = planner.Plan(data, new(new(-4, 4, -4), target, NavigationMode.Flight, AllowFlight: false, StartInDive: true));
            Assert.True(route.Succeeded);
            Assert.NotEmpty(route.Steps);
            Assert.All(route.Steps, step => Assert.Equal(NavigationActionKind.DiveMove, step.Action));
            Assert.InRange(Vector3.Distance(route.FinalDestination, target), 0f, 2f);
        }
        finally { g.Release(); }
    }

    [Fact]
    public void GroundAndFlightPlansReachTheTarget()
    {
        var scene         = CreateOpenGround();
        var groundBuilder = new GroundNavBuilder();
        var flightBuilder = new FlightNavBuilder();

        var groundData = groundBuilder.Build("test-open", scene, new());
        var flightData = flightBuilder.Build("test-open", scene, new());

        try
        {
            var groundQuery   = new GroundSpatialQuery();
            var flightQuery   = new FlightSpatialQuery();
            var groundPlanner = new GroundPlanner();
            var flightPlanner = new FlightPlanner();
            var hybridPlanner = new HybridPlanner(groundPlanner, flightPlanner, groundQuery, flightQuery);

            var from = new Vector3(-4f, 0.5f, -4f);
            var to   = new Vector3(4f,  0.5f, 4f);

            var groundPath = groundPlanner.Plan(groundData, LogicalLinkSet.Empty, new(from, to));
            Assert.Equal(PathfindStatus.Complete, groundPath.Status);
            Assert.NotEmpty(groundPath.Steps);

            var flightPath = flightPlanner.Plan(flightData, LogicalLinkSet.Empty, new(from + new Vector3(0f, 4f, 0f), to + new Vector3(0f, 4f, 0f)));
            Assert.True(flightPath.Succeeded);
            Assert.NotEmpty(flightPath.Steps);

            var navData    = new NavData("test-open", groundData, flightData, LogicalLinkSet.Empty);
            var hybridPath = hybridPlanner.Plan(navData, new(from, to));
            Assert.True(hybridPath.Succeeded);
        }
        finally
        {
            groundData.Release();
        }
    }

    [Fact]
    public void SpatialQueriesSeeOpenGroundAndAirspace()
    {
        var scene         = CreateOpenGround();
        var groundBuilder = new GroundNavBuilder();
        var flightBuilder = new FlightNavBuilder();

        var groundData = groundBuilder.Build("test-spatial", scene, new());
        var flightData = flightBuilder.Build("test-spatial", scene, new());

        try
        {
            var groundQuery = new GroundSpatialQuery();
            var flightQuery = new FlightSpatialQuery();

            Assert.True(groundQuery.IsPointOnMesh(groundData,  new(-4f, 0.5f, -4f)));
            Assert.False(groundQuery.IsPointOnMesh(groundData, new(80f, 0.5f, 80f)));

            var nearest = groundQuery.FindNearestPoint(groundData, new(-4f, 2f, -4f), new(5f, 5f, 5f));
            Assert.NotNull(nearest);
            Assert.InRange(nearest.Value.Y, -0.5f, 0.5f);

            var airA = new Vector3(-4f, 4f, -4f);
            var airB = new Vector3(4f,  4f, 4f);
            Assert.True(flightQuery.HasLineOfSight(flightData, airA, airB));
            Assert.True(flightQuery.IsConnected(flightData, airA, airB));
        }
        finally
        {
            groundData.Release();
        }
    }

    private static BuildScene CreateOpenGround()
    {
        var part = new MeshPart
        {
            Vertices =
            [
                new(-12f, 0f, -12f),
                new(12f, 0f, -12f),
                new(12f, 0f, 12f),
                new(-12f, 0f, 12f)
            ],
            Primitives =
            [
                new(0, 1, 2, PrimitiveFlags.None),
                new(0, 2, 3, PrimitiveFlags.None)
            ],
            LocalBounds = new(new(-12f, 0f, -12f), new(12f, 0f, 12f))
        };
        var mesh = new Mesh
        {
            MeshType    = MeshType.Terrain,
            LocalBounds = part.LocalBounds
        };
        mesh.Parts.Add(part);
        mesh.Instances.Add
        (
            new
            (
                1,
                Matrix4x3.Identity,
                part.LocalBounds,
                0,
                PrimitiveFlags.None,
                PrimitiveFlags.None
            )
        );

        var scene = new BuildScene();
        scene.Meshes.Add("open-ground", mesh);
        return scene;
    }
}
