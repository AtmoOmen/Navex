using System.Buffers;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using Navex.Core.Build.Abstractions;
using Navex.Core.Build.Enums;
using Navex.Core.Build.Models;
using Navex.Core.Data;
using Navex.Core.Geometry;
using Navex.Core.World;

namespace Navex.Core.Build.Ground;

public static class GroundTileBucketer
{
    // 规避 .NET 10.0.1 Tiered PGO + OSR 下 IncrementalHash 触发的 CLR 访问冲突
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static GroundTilePlan CreatePlan
    (
        BuildScene                         scene,
        GroundBuildOptions                 options,
        Dictionary<MeshPart, ContentHash>? partHashCache = null
    )
    {
        ArgumentNullException.ThrowIfNull(scene);
        ArgumentNullException.ThrowIfNull(options);

        var spec       = GroundTileGridSpec.Create();
        var tileCount  = spec.TilesPerAxis * spec.TilesPerAxis;
        var rawBuckets = new List<GroundTileJob>?[tileCount];
        partHashCache ??= new(ReferenceEqualityComparer.Instance);
        var buildSignature = options.ComputeBuildSignature();

        using var hasher     = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var       digest     = new byte[SceneGeometryHasher.SHA256_BYTES];
        var       hashBuffer = ArrayPool<byte>.Shared.Rent(SceneGeometryHasher.HASH_CHUNK_BYTES);

        try
        {
            foreach (var mesh in scene.Meshes.Values)
            {
                foreach (var instance in mesh.Instances)
                {
                    if ((instance.ForceSetPrimFlags & (PrimitiveFlags.Ignore | PrimitiveFlags.VolumeOnly)) != 0)
                        continue;

                    foreach (var part in mesh.Parts)
                    {
                        if (part.Vertices.Count   == 0 ||
                            part.Primitives.Count == 0)
                            continue;

                        var worldBounds = GroundRasterizer.TransformBounds(instance.WorldTransform, part.LocalBounds);

                        if (!IsWithinWorldBounds(worldBounds))
                            continue;

                        if (!partHashCache.TryGetValue(part, out var partHash))
                        {
                            partHash            = SceneGeometryHasher.ComputePartHash(part, hasher, hashBuffer, digest);
                            partHashCache[part] = partHash;
                        }

                        ComputeTileRange(worldBounds, spec, out var minX, out var maxX, out var minZ, out var maxZ);

                        var job = new GroundTileJob(part, instance, worldBounds, partHash);

                        for (var z = minZ; z <= maxZ; ++z)
                        {
                            var rowBase = z * spec.TilesPerAxis;

                            for (var x = minX; x <= maxX; ++x)
                            {
                                var idx = rowBase + x;
                                rawBuckets[idx] ??= [];
                                rawBuckets[idx]!.Add(job);
                            }
                        }
                    }
                }
            }

            var signatureBytes = Encoding.UTF8.GetBytes(buildSignature);
            var tiles          = new List<GroundTileBucket>();

            for (var tileIndex = 0; tileIndex < rawBuckets.Length; ++tileIndex)
            {
                var jobs = rawBuckets[tileIndex];

                if (jobs       == null ||
                    jobs.Count == 0)
                    continue;

                jobs.Sort(CompareJobs);

                var tileX = tileIndex % spec.TilesPerAxis;
                var tileZ = tileIndex / spec.TilesPerAxis;
                var hash  = ComputeTileHash(tileX, tileZ, signatureBytes, jobs, hasher, hashBuffer, digest);
                tiles.Add(new(tileIndex, tileX, tileZ, hash, jobs));
            }

            return new(spec, tiles, scene);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(hashBuffer);
        }
    }

    public static GroundTilePlan CreateGeometryBuckets
    (
        BuildScene                            scene,
        IReadOnlyDictionary<int, ContentHash> targetTiles
    )
    {
        ArgumentNullException.ThrowIfNull(scene);
        ArgumentNullException.ThrowIfNull(targetTiles);

        var spec       = GroundTileGridSpec.Create();
        var rawBuckets = new Dictionary<int, List<GroundTileJob>>(targetTiles.Count);

        if (targetTiles.Count == 0)
            return new(spec, [], scene);

        foreach (var mesh in scene.Meshes.Values)
        {
            foreach (var instance in mesh.Instances)
            {
                if ((instance.ForceSetPrimFlags & (PrimitiveFlags.Ignore | PrimitiveFlags.VolumeOnly)) != 0)
                    continue;

                foreach (var part in mesh.Parts)
                {
                    if (part.Vertices.Count   == 0 ||
                        part.Primitives.Count == 0)
                        continue;

                    var worldBounds = GroundRasterizer.TransformBounds(instance.WorldTransform, part.LocalBounds);

                    if (!IsWithinWorldBounds(worldBounds))
                        continue;

                    ComputeTileRange(worldBounds, spec, out var minX, out var maxX, out var minZ, out var maxZ);
                    var job = new GroundTileJob(part, instance, worldBounds, ContentHash.Empty);

                    for (var z = minZ; z <= maxZ; ++z)
                    {
                        var rowBase = z * spec.TilesPerAxis;

                        for (var x = minX; x <= maxX; ++x)
                        {
                            var idx = rowBase + x;

                            if (!targetTiles.ContainsKey(idx))
                                continue;

                            if (!rawBuckets.TryGetValue(idx, out var jobs))
                            {
                                jobs            = [];
                                rawBuckets[idx] = jobs;
                            }

                            jobs.Add(job);
                        }
                    }
                }
            }
        }

        var tiles = new List<GroundTileBucket>(rawBuckets.Count);

        foreach (var (tileIndex, jobs) in rawBuckets)
        {
            var tileX = tileIndex % spec.TilesPerAxis;
            var tileZ = tileIndex / spec.TilesPerAxis;
            tiles.Add(new(tileIndex, tileX, tileZ, targetTiles[tileIndex], jobs));
        }

        return new(spec, tiles, scene);
    }

    public static BuildScene ExtractSubsetScene
    (
        BuildScene                      source,
        IReadOnlyList<GroundTileBucket> targetBuckets
    )
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(targetBuckets);

        var neededPartsByInstance = new Dictionary<MeshInstance, HashSet<MeshPart>>(ReferenceEqualityComparer.Instance);

        foreach (var bucket in targetBuckets)
        {
            foreach (var job in bucket.Jobs)
            {
                if (!neededPartsByInstance.TryGetValue(job.Instance, out var partSet))
                {
                    partSet                             = new(ReferenceEqualityComparer.Instance);
                    neededPartsByInstance[job.Instance] = partSet;
                }

                partSet.Add(job.Part);
            }
        }

        var subset        = new BuildScene();
        var signatureText = new StringBuilder();

        foreach (var (key, mesh) in source.Meshes)
        {
            Dictionary<string, List<MeshInstance>>? instancesByGroup = null;
            Dictionary<string, List<MeshPart>>?     partsByGroup     = null;

            foreach (var instance in mesh.Instances)
            {
                if (!neededPartsByInstance.TryGetValue(instance, out var neededParts))
                    continue;

                signatureText.Clear();
                List<MeshPart>? matchedParts = null;

                for (var partIndex = 0; partIndex < mesh.Parts.Count; ++partIndex)
                {
                    var part = mesh.Parts[partIndex];

                    if (!neededParts.Contains(part))
                        continue;

                    if (signatureText.Length > 0)
                        signatureText.Append(',');

                    signatureText.Append(partIndex);
                    matchedParts ??= [];
                    matchedParts.Add(part);
                }

                if (matchedParts == null)
                    continue;

                var groupKey = signatureText.ToString();
                instancesByGroup ??= new(StringComparer.Ordinal);
                partsByGroup     ??= new(StringComparer.Ordinal);

                if (!instancesByGroup.TryGetValue(groupKey, out var groupInstances))
                {
                    groupInstances             = [];
                    instancesByGroup[groupKey] = groupInstances;
                    partsByGroup[groupKey]     = matchedParts;
                }

                groupInstances.Add(instance);
            }

            if (instancesByGroup == null ||
                partsByGroup     == null)
                continue;

            var groupIndex = 0;

            foreach (var (groupKey, groupInstances) in instancesByGroup)
            {
                var subsetMesh = new Mesh
                {
                    MeshType    = mesh.MeshType,
                    LocalBounds = mesh.LocalBounds
                };
                subsetMesh.Parts.AddRange(partsByGroup[groupKey]);
                subsetMesh.Instances.AddRange(groupInstances);

                var meshKey = instancesByGroup.Count == 1 ?
                                  key :
                                  $"{key}#g{groupIndex}";
                subset.Meshes[meshKey] = subsetMesh;
                groupIndex++;
            }
        }

        return subset;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsWithinWorldBounds
    (
        AABB worldBounds
    ) =>
        worldBounds.Max.X >= WorldBounds.MIN &&
        worldBounds.Min.X <= WorldBounds.MAX &&
        worldBounds.Max.Z >= WorldBounds.MIN &&
        worldBounds.Min.Z <= WorldBounds.MAX;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void ComputeTileRange
    (
        AABB               worldBounds,
        GroundTileGridSpec spec,
        out int            minX,
        out int            maxX,
        out int            minZ,
        out int            maxZ
    )
    {
        var maxTileIndex = spec.TilesPerAxis - 1;
        minX = Math.Clamp((int)MathF.Floor((worldBounds.Min.X - spec.BorderSizeWorld - WorldBounds.MIN) * spec.InvTileWorldSize), 0, maxTileIndex);
        maxX = Math.Clamp((int)MathF.Floor((worldBounds.Max.X + spec.BorderSizeWorld - WorldBounds.MIN) * spec.InvTileWorldSize), 0, maxTileIndex);
        minZ = Math.Clamp((int)MathF.Floor((worldBounds.Min.Z - spec.BorderSizeWorld - WorldBounds.MIN) * spec.InvTileWorldSize), 0, maxTileIndex);
        maxZ = Math.Clamp((int)MathF.Floor((worldBounds.Max.Z + spec.BorderSizeWorld - WorldBounds.MIN) * spec.InvTileWorldSize), 0, maxTileIndex);
    }

    // 规避 .NET 10.0.1 Tiered PGO + OSR 下 IncrementalHash 触发的 CLR 访问冲突
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static ContentHash ComputeTileHash
    (
        int                 tileX,
        int                 tileZ,
        byte[]              signatureBytes,
        List<GroundTileJob> jobs,
        IncrementalHash     hasher,
        byte[]              buffer,
        byte[]              digest
    )
    {
        var offset = 0;

        SceneGeometryHasher.WriteInt32(hasher, buffer, ref offset, tileX);
        SceneGeometryHasher.WriteInt32(hasher, buffer, ref offset, tileZ);
        SceneGeometryHasher.WriteInt32(hasher, buffer, ref offset, signatureBytes.Length);
        SceneGeometryHasher.FlushHashBuffer(hasher, buffer, ref offset);
        hasher.AppendData(signatureBytes);
        SceneGeometryHasher.WriteInt32(hasher, buffer, ref offset, jobs.Count);

        foreach (var job in jobs)
        {
            SceneGeometryHasher.EnsureBufferSpace(hasher, buffer, ref offset, SceneGeometryHasher.INSTANCE_RECORD_BYTES);
            SceneGeometryHasher.WriteInstanceRecordUnsafe(buffer, ref offset, job.PartHash, job.Instance);
        }

        SceneGeometryHasher.FlushHashBuffer(hasher, buffer, ref offset);
        hasher.GetHashAndReset(digest);
        return ContentHash.FromSha256(digest);
    }

    private static int CompareJobs
    (
        GroundTileJob lhs,
        GroundTileJob rhs
    ) =>
        SceneGeometryHasher.CompareInstanceRecords(lhs.PartHash, lhs.Instance, rhs.PartHash, rhs.Instance);
}
