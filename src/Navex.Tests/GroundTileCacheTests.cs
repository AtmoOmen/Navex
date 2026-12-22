using System.Numerics;
using System.Text;
using Navex.Core.Build;
using Navex.Core.Build.Abstractions;
using Navex.Core.Build.Enums;
using Navex.Core.Build.Ground;
using Navex.Core.Build.Models;
using Navex.Core.Codec;
using Navex.Core.Data.Ground;
using Navex.Core.Geometry;

namespace Navex.Tests;

public sealed class GroundTileCacheTests
{
    [Fact]
    public void TileHashIsDeterministicAcrossOrderIdsNegZeroAndIgnoredInstances()
    {
        var options = new GroundBuildOptions
        {
            CustomizationVersion = 1
        };

        var sceneA = CreateTwoTileScene(10UL,  20UL,  0f,  false, false);
        var sceneB = CreateTwoTileScene(999UL, 888UL, -0f, true,  true);

        var planA = GroundTileBucketer.CreatePlan(sceneA, options);
        var planB = GroundTileBucketer.CreatePlan(sceneB, options);

        Assert.Equal(planA.Tiles.Count, planB.Tiles.Count);

        for (var i = 0; i < planA.Tiles.Count; ++i)
        {
            Assert.Equal(planA.Tiles[i].TileIndex, planB.Tiles[i].TileIndex);
            Assert.Equal(planA.Tiles[i].TileX,     planB.Tiles[i].TileX);
            Assert.Equal(planA.Tiles[i].TileZ,     planB.Tiles[i].TileZ);
            Assert.Equal(planA.Tiles[i].Hash,      planB.Tiles[i].Hash);
        }
    }

    [Fact]
    public void LocalEditChangesOnlyAffectedTileHashAndSubsetExtractsOnlyNeededGeometry()
    {
        var options = new GroundBuildOptions
        {
            CustomizationVersion = 1
        };

        var baseScene    = CreateTwoTileScene(1UL, 2UL, 0f, false, false);
        var variantScene = CreateTwoTileScene(1UL, 2UL, 0f, false, false);
        variantScene.Meshes.Add("extra-box", CreateGroundQuadMesh(new(96f, 0f, 96f), 4f, 3UL));

        var basePlan    = GroundTileBucketer.CreatePlan(baseScene,    options);
        var variantPlan = GroundTileBucketer.CreatePlan(variantScene, options);

        var baseByIndex    = basePlan.Tiles.ToDictionary(static t => t.TileIndex);
        var variantByIndex = variantPlan.Tiles.ToDictionary(static t => t.TileIndex);

        Assert.Equal(2, baseByIndex.Count);
        Assert.Equal(2, variantByIndex.Count);

        var changedBuckets = new List<GroundTileBucket>();
        var unchangedCount = 0;

        foreach (var bucket in variantPlan.Tiles)
        {
            if (baseByIndex.TryGetValue(bucket.TileIndex, out var baseBucket) &&
                baseBucket.Hash == bucket.Hash)
                unchangedCount++;
            else
                changedBuckets.Add(bucket);
        }

        Assert.Equal(1, unchangedCount);
        Assert.Single(changedBuckets);

        var subset     = GroundTileBucketer.ExtractSubsetScene(variantScene, changedBuckets);
        var subsetPlan = GroundTileBucketer.CreatePlan(subset, options);

        Assert.Contains(subsetPlan.Tiles, t => t.TileIndex == changedBuckets[0].TileIndex && t.Hash == changedBuckets[0].Hash);
        Assert.DoesNotContain(subset.Meshes.Keys, static k => k == "tile-a");
        Assert.Contains("tile-b",    subset.Meshes.Keys);
        Assert.Contains("extra-box", subset.Meshes.Keys);
    }

    [Fact]
    public void PackStoreSupportsIncrementalBuildSharingAndCompaction()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"navex-tile-cache-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            var          store     = new GroundTilePackStore(tempDir);
            var          builder   = new GroundNavBuilder();
            const string SHARD_KEY = "test_shard";
            var options = new GroundBuildOptions
            {
                CustomizationVersion = 1
            };
            var signature = options.ComputeBuildSignature();

            var baseScene = CreateTwoTileScene(1UL, 2UL, 0f, false, false);
            var basePlan  = GroundTileBucketer.CreatePlan(baseScene, options);
            var baseBuilt = builder.BuildTiles(basePlan, null, options);

            var deltaA = Path.Combine(tempDir, "a.tiles.delta");
            WriteAndCommit(store, SHARD_KEY, "zone_a", options, basePlan.Tiles, baseBuilt, deltaA);

            var loadedA = store.TryLoadGround(store.GetManifestPath("zone_a"), options.CustomizationVersion, signature);
            Assert.NotNull(loadedA);
            Assert.Equal(basePlan.Tiles.Count, CountActiveTiles(loadedA.Data.Mesh));
            loadedA.Data.Release();

            var variantScene = CreateTwoTileScene(1UL, 2UL, 0f, false, false);
            variantScene.Meshes.Add("extra-box", CreateGroundQuadMesh(new(96f, 0f, 96f), 4f, 3UL));
            var variantPlan = GroundTileBucketer.CreatePlan(variantScene, options);
            var indexBefore = store.ReadIndex(SHARD_KEY);
            var missing     = variantPlan.Tiles.Where(t => !indexBefore.ContainsKey(t.Hash)).ToList();

            Assert.Single(missing);

            var subset      = GroundTileBucketer.ExtractSubsetScene(variantScene, missing);
            var subsetPlan  = GroundTileBucketer.CreatePlan(subset, options);
            var filter      = missing.Select(static t => t.TileIndex).ToHashSet();
            var subsetBuilt = builder.BuildTiles(subsetPlan, filter, options);

            var deltaB = Path.Combine(tempDir, "b.tiles.delta");
            WriteAndCommit(store, SHARD_KEY, "zone_b", options, variantPlan.Tiles, subsetBuilt, deltaB);

            var indexAfter = store.ReadIndex(SHARD_KEY);
            Assert.Equal(3, indexAfter.Count);

            var loadedB = store.TryLoadGround(store.GetManifestPath("zone_b"), options.CustomizationVersion, signature);
            Assert.NotNull(loadedB);
            Assert.Equal(variantPlan.Tiles.Count, CountActiveTiles(loadedB.Data.Mesh));
            loadedB.Data.Release();

            var packPath   = store.GetPackPath(SHARD_KEY);
            var sizeBefore = new FileInfo(packPath).Length;

            File.Delete(store.GetManifestPath("zone_a"));
            var liveHashes = variantPlan.Tiles.Select(static t => t.Hash).ToHashSet();
            store.CompactOrDeleteShard(SHARD_KEY, liveHashes);

            var indexCompacted = store.ReadIndex(SHARD_KEY);
            var sizeAfter      = new FileInfo(packPath).Length;

            Assert.Equal(2, indexCompacted.Count);
            Assert.True(sizeAfter < sizeBefore);

            var reloadedB = store.TryLoadGround(store.GetManifestPath("zone_b"), options.CustomizationVersion, signature);
            Assert.NotNull(reloadedB);
            Assert.Equal(variantPlan.Tiles.Count, CountActiveTiles(reloadedB.Data.Mesh));
            reloadedB.Data.Release();

            store.CompactOrDeleteShard(SHARD_KEY, new HashSet<GroundTileHash>());
            Assert.False(File.Exists(packPath));
            Assert.False(File.Exists(store.GetIndexPath(SHARD_KEY)));
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, true);
        }
    }

    private static void WriteAndCommit
    (
        GroundTilePackStore             store,
        string                          shardKey,
        string                          cacheKey,
        GroundBuildOptions              options,
        IReadOnlyList<GroundTileBucket> buckets,
        IReadOnlyList<GroundBuiltTile>  builtTiles,
        string                          deltaPath
    )
    {
        using (var stream = new FileStream(deltaPath, FileMode.Create, FileAccess.Write, FileShare.None))
        using (var writer = new BinaryWriter(stream, Encoding.UTF8, true))
            GroundTileDeltaCodec.Write(writer, builtTiles);

        IReadOnlyList<GroundTileDeltaEntry> entries;

        using (var stream = new FileStream(deltaPath, FileMode.Open, FileAccess.Read, FileShare.Read))
        using (var reader = new BinaryReader(stream, Encoding.UTF8, true))
            entries = GroundTileDeltaCodec.Read(reader);

        store.AppendTiles(shardKey, entries);

        var tileRefs = buckets.Select(static b => new GroundZoneTileRef(b.TileX, b.TileZ, b.Hash)).ToArray();
        var manifest = new GroundZoneManifest
        (
            cacheKey,
            shardKey,
            GroundTilePackStore.MANIFEST_FORMAT_VERSION,
            options.CustomizationVersion,
            options.ComputeBuildSignature(),
            tileRefs,
            DiveLayerData.Empty
        );
        GroundTilePackStore.WriteManifest(store.GetManifestPath(cacheKey), manifest);
        File.Delete(deltaPath);
    }

    private static int CountActiveTiles
    (
        DotRecast.Detour.DtNavMesh mesh
    )
    {
        var count    = 0;
        var maxTiles = mesh.GetMaxTiles();

        for (var i = 0; i < maxTiles; ++i)
        {
            if (mesh.GetTile(i)?.data?.header != null)
                count++;
        }

        return count;
    }

    private static BuildScene CreateTwoTileScene
    (
        ulong firstInstanceID,
        ulong secondInstanceID,
        float zeroValue,
        bool  reverseOrder,
        bool  includeIgnored
    )
    {
        var scene = new BuildScene();
        var meshA = CreateGroundQuadMesh(new(-96f, zeroValue, -96f), 8f, firstInstanceID);
        var meshB = CreateGroundQuadMesh(new(96f, zeroValue, 96f),   8f, secondInstanceID);

        if (reverseOrder)
        {
            scene.Meshes.Add("tile-b", meshB);
            scene.Meshes.Add("tile-a", meshA);
        }
        else
        {
            scene.Meshes.Add("tile-a", meshA);
            scene.Meshes.Add("tile-b", meshB);
        }

        if (includeIgnored)
        {
            var volume = CreateGroundQuadMesh(new(96f, 0f, 96f), 8f, 777UL);
            volume.Instances[0].ForceSetPrimFlags = PrimitiveFlags.VolumeOnly;
            scene.Meshes.Add("volume-only", volume);

            var ignored = CreateGroundQuadMesh(new(-96f, 0f, -96f), 8f, 778UL);
            ignored.Instances[0].ForceSetPrimFlags = PrimitiveFlags.Ignore;
            scene.Meshes.Add("ignored", ignored);
        }

        return scene;
    }

    private static Mesh CreateGroundQuadMesh
    (
        Vector3 center,
        float   halfSize,
        ulong   instanceID
    )
    {
        var part = new MeshPart
        {
            Vertices =
            [
                new(-halfSize, 0f, -halfSize),
                new(halfSize, 0f, -halfSize),
                new(halfSize, 0f, halfSize),
                new(-halfSize, 0f, halfSize)
            ],
            Primitives =
            [
                new(0, 2, 1, PrimitiveFlags.None),
                new(0, 3, 2, PrimitiveFlags.None)
            ],
            LocalBounds = new(new(-halfSize, 0f, -halfSize), new(halfSize, 0f, halfSize))
        };

        var transform = Matrix4x3.Identity;
        transform.Row3 = center;
        var worldBounds = new AABB(part.LocalBounds.Min + center, part.LocalBounds.Max + center);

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
                instanceID,
                transform,
                worldBounds,
                0,
                PrimitiveFlags.None,
                PrimitiveFlags.None
            )
        );
        return mesh;
    }
}
