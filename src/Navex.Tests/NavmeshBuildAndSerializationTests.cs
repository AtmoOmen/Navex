using System.Text;
using Navex.Core.Build;
using Navex.Core.Build.Abstractions;
using Navex.Core.Build.Enums;
using Navex.Core.Build.Flight;
using Navex.Core.Build.Ground;
using Navex.Core.Build.Models;
using Navex.Core.Codec;
using Navex.Core.Geometry;

namespace Navex.Tests;

public sealed class NavmeshBuildAndSerializationTests
{
    [Fact]
    public void GroundAndFlightRoundTripThroughIndependentCodecs()
    {
        var scene         = CreateFlatGround();
        var groundOptions = new GroundBuildOptions { CustomizationVersion = 1 };
        var flightOptions = new FlightBuildOptions { CustomizationVersion = 1 };

        var groundBuilder = new GroundNavBuilder();
        var flightBuilder = new FlightNavBuilder();
        var groundCodec   = new GroundNavCodec();
        var flightCodec   = new FlightNavCodec();

        var groundData = groundBuilder.Build("flat-ground", scene, groundOptions);
        var flightData = flightBuilder.Build("flat-ground", scene, flightOptions);

        try
        {
            using var groundStream = new MemoryStream();

            using (var writer = new BinaryWriter(groundStream, Encoding.UTF8, true))
            {
                groundCodec.Write(writer, groundData);
            }

            groundStream.Position = 0;
            using var groundReader   = new BinaryReader(groundStream, Encoding.UTF8, true);
            var       restoredGround = groundCodec.TryRead(groundReader, groundOptions.CustomizationVersion, groundOptions.ComputeBuildSignature());

            Assert.NotNull(restoredGround);
            Assert.Equal(groundData.Metadata.BuildSignature, restoredGround.Data.Metadata.BuildSignature);
            Assert.NotEqual(0, restoredGround.Data.Mesh.GetMaxTiles());
            restoredGround.Data.Release();

            using var flightStream = new MemoryStream();

            using (var writer = new BinaryWriter(flightStream, Encoding.UTF8, true))
            {
                flightCodec.Write(writer, flightData);
            }

            flightStream.Position = 0;
            using var flightReader   = new BinaryReader(flightStream, Encoding.UTF8, true);
            var       restoredFlight = flightCodec.TryRead(flightReader, flightOptions.CustomizationVersion, FlightBuildOptions.ComputeBuildSignature());

            Assert.NotNull(restoredFlight);
            Assert.Equal(flightData.Metadata.BuildSignature, restoredFlight.Data.Metadata.BuildSignature);
            Assert.Equal(flightData.Graph.Nodes.Length,      restoredFlight.Data.Graph.Nodes.Length);
        }
        finally
        {
            groundData.Release();
        }
    }

    private static BuildScene CreateFlatGround()
    {
        var part = new MeshPart
        {
            Vertices =
            [
                new(-8f, 0f, -8f),
                new(8f, 0f, -8f),
                new(8f, 0f, 8f),
                new(-8f, 0f, 8f)
            ],
            Primitives =
            [
                new(0, 1, 2, PrimitiveFlags.None),
                new(0, 2, 3, PrimitiveFlags.None)
            ],
            LocalBounds = new(new(-8f, 0f, -8f), new(8f, 0f, 8f))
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
        scene.Meshes.Add("flat-ground", mesh);
        return scene;
    }
}
