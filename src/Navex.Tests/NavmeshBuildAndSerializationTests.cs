using System.Text;
using Navex.Core.Build;
using Navex.Core.Build.Abstractions;
using Navex.Core.Build.Enums;
using Navex.Core.Build.Flight;
using Navex.Core.Build.Ground;
using Navex.Core.Build.Models;
using Navex.Core.Codec;
using Navex.Core.Data.Ground;
using Navex.Core.Geometry;
using Navex.Core.Storage;

namespace Navex.Tests;

public sealed class NavmeshBuildAndSerializationTests
{
    [Fact]
    public void GroundAndFlightRoundTripThroughStorageAndCodec()
    {
        var scene = CreateFlatGround();
        var groundOptions = new GroundBuildOptions
        {
            CustomizationVersion = 1
        };
        var flightOptions = new FlightBuildOptions
        {
            CustomizationVersion = 1
        };

        var groundBuilder = new GroundNavBuilder();
        var flightBuilder = new FlightNavBuilder();
        var flightCodec   = new FlightNavCodec();

        var groundSignature = groundOptions.ComputeBuildSignature();
        var groundPlan      = GroundTileBucketer.CreatePlan(scene, groundOptions);
        var builtTiles      = groundBuilder.BuildTiles(groundPlan, null, groundOptions);
        var flightData      = flightBuilder.Build("flat-ground", scene, flightOptions);

        var tempDir = Path.Combine(Path.GetTempPath(), $"navex-roundtrip-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            using var    store     = new GroundTilePackStore(tempDir);
            const string SHARD_KEY = "flat_shard";
            const string CACHE_KEY = "flat-ground";

            using var deltaStream = new MemoryStream();

            using (var writer = new BinaryWriter(deltaStream, Encoding.UTF8, true))
                GroundTileDeltaCodec.Write(writer, builtTiles);

            deltaStream.Position = 0;
            IReadOnlyList<GroundTileDeltaEntry> deltaEntries;

            using (var reader = new BinaryReader(deltaStream, Encoding.UTF8, true))
                deltaEntries = GroundTileDeltaCodec.Read(reader);

            store.AppendTiles(SHARD_KEY, deltaEntries);

            var tileRefs = groundPlan.Tiles.Select(static b => new GroundZoneTileRef(b.TileX, b.TileZ, b.Hash)).ToArray();
            var manifest = new GroundZoneManifest
            (
                CACHE_KEY,
                SHARD_KEY,
                GroundTilePackStore.MANIFEST_FORMAT_VERSION,
                groundOptions.CustomizationVersion,
                groundSignature,
                tileRefs,
                DiveLayerData.Empty
            );
            var manifestPath = store.GetManifestPath(CACHE_KEY);
            GroundTilePackStore.WriteManifest(manifestPath, manifest);

            var restoredGround = store.TryLoadGround(manifestPath, groundOptions.CustomizationVersion, groundSignature);

            Assert.NotNull(restoredGround);
            Assert.Equal(groundSignature,                             restoredGround.Data.Metadata.BuildSignature);
            Assert.Equal(GroundTilePackStore.MANIFEST_FORMAT_VERSION, restoredGround.Data.Metadata.FormatVersion);
            Assert.NotEqual(0, restoredGround.Data.Mesh.GetMaxTiles());
            restoredGround.Data.Release();

            using var flightStream = new MemoryStream();

            using (var writer = new BinaryWriter(flightStream, Encoding.UTF8, true))
                flightCodec.Write(writer, flightData);

            flightStream.Position = 0;
            using var flightReader   = new BinaryReader(flightStream, Encoding.UTF8, true);
            var       restoredFlight = flightCodec.TryRead(flightReader, flightOptions.CustomizationVersion, FlightBuildOptions.ComputeBuildSignature());

            Assert.NotNull(restoredFlight);
            Assert.Equal(flightData.Metadata.BuildSignature, restoredFlight.Data.Metadata.BuildSignature);
            Assert.Equal(flightData.Graph.Nodes.Length,      restoredFlight.Data.Graph.Nodes.Length);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, true);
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
