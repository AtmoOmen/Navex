using System.Buffers;
using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using Navex.Core.Build.Abstractions;
using Navex.Core.Build.Enums;
using Navex.Core.Build.Models;
using Navex.Core.Geometry;
using Navex.Core.World;

namespace Navex.Core.Build.Ground;

public static class GroundTileBucketer
{
    // 规避 .NET 10.0.1 Tiered PGO + OSR 下 IncrementalHash 触发的 CLR 访问冲突
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static GroundTilePlan CreatePlan
    (
        BuildScene         scene,
        GroundBuildOptions options
    )
    {
        ArgumentNullException.ThrowIfNull(scene);
        ArgumentNullException.ThrowIfNull(options);

        var spec           = GroundTileGridSpec.Create();
        var tileCount      = spec.TilesPerAxis * spec.TilesPerAxis;
        var rawBuckets     = new List<GroundTileJob>?[tileCount];
        var partHashCache  = new Dictionary<MeshPart, GroundTileHash>(ReferenceEqualityComparer.Instance);
        var buildSignature = options.ComputeBuildSignature();

        using var hasher     = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var       digest     = new byte[SHA256_BYTES];
        var       hashBuffer = ArrayPool<byte>.Shared.Rent(HASH_CHUNK_BYTES);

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
                            partHash            = ComputePartHash(part, hasher, hashBuffer, digest);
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
        BuildScene                               scene,
        IReadOnlyDictionary<int, GroundTileHash> targetTiles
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
                    var job = new GroundTileJob(part, instance, worldBounds, GroundTileHash.Empty);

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
    private static GroundTileHash ComputePartHash
    (
        MeshPart        part,
        IncrementalHash hasher,
        byte[]          buffer,
        byte[]          digest
    )
    {
        var vertices   = part.VertexSpan;
        var primitives = part.PrimitiveSpan;
        var offset     = 0;

        WriteInt32(hasher, buffer, ref offset, vertices.Length);
        WriteInt32(hasher, buffer, ref offset, primitives.Length);

        foreach (var v in vertices)
        {
            EnsureBufferSpace(hasher, buffer, ref offset, VERTEX_BYTES);
            WriteNormalizedSingleUnsafe(buffer, ref offset, v.X);
            WriteNormalizedSingleUnsafe(buffer, ref offset, v.Y);
            WriteNormalizedSingleUnsafe(buffer, ref offset, v.Z);
        }

        foreach (ref readonly var p in primitives)
        {
            EnsureBufferSpace(hasher, buffer, ref offset, PRIMITIVE_BYTES);
            WriteInt32Unsafe(buffer, ref offset, p.V1);
            WriteInt32Unsafe(buffer, ref offset, p.V2);
            WriteInt32Unsafe(buffer, ref offset, p.V3);
            WriteInt32Unsafe(buffer, ref offset, (int)p.Flags);
            WriteUInt64Unsafe(buffer, ref offset, p.Material);
        }

        FlushHashBuffer(hasher, buffer, ref offset);
        hasher.GetHashAndReset(digest);
        return GroundTileHash.FromSha256(digest);
    }

    // 规避 .NET 10.0.1 Tiered PGO + OSR 下 IncrementalHash 触发的 CLR 访问冲突
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static GroundTileHash ComputeTileHash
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

        WriteInt32(hasher, buffer, ref offset, tileX);
        WriteInt32(hasher, buffer, ref offset, tileZ);
        WriteInt32(hasher, buffer, ref offset, signatureBytes.Length);
        FlushHashBuffer(hasher, buffer, ref offset);
        hasher.AppendData(signatureBytes);
        WriteInt32(hasher, buffer, ref offset, jobs.Count);

        foreach (var job in jobs)
        {
            EnsureBufferSpace(hasher, buffer, ref offset, JOB_RECORD_BYTES);

            job.PartHash.Write(buffer.AsSpan(offset, GroundTileHash.BYTE_LENGTH));
            offset += GroundTileHash.BYTE_LENGTH;

            var transform = job.Instance.WorldTransform;
            WriteNormalizedSingleUnsafe(buffer, ref offset, transform.Row0.X);
            WriteNormalizedSingleUnsafe(buffer, ref offset, transform.Row0.Y);
            WriteNormalizedSingleUnsafe(buffer, ref offset, transform.Row0.Z);
            WriteNormalizedSingleUnsafe(buffer, ref offset, transform.Row1.X);
            WriteNormalizedSingleUnsafe(buffer, ref offset, transform.Row1.Y);
            WriteNormalizedSingleUnsafe(buffer, ref offset, transform.Row1.Z);
            WriteNormalizedSingleUnsafe(buffer, ref offset, transform.Row2.X);
            WriteNormalizedSingleUnsafe(buffer, ref offset, transform.Row2.Y);
            WriteNormalizedSingleUnsafe(buffer, ref offset, transform.Row2.Z);
            WriteNormalizedSingleUnsafe(buffer, ref offset, transform.Row3.X);
            WriteNormalizedSingleUnsafe(buffer, ref offset, transform.Row3.Y);
            WriteNormalizedSingleUnsafe(buffer, ref offset, transform.Row3.Z);

            WriteUInt64Unsafe(buffer, ref offset, job.Instance.Material);
            WriteUInt64Unsafe(buffer, ref offset, job.Instance.MaterialMask);
            WriteInt32Unsafe(buffer, ref offset, (int)job.Instance.ForceSetPrimFlags);
            WriteInt32Unsafe(buffer, ref offset, (int)job.Instance.ForceClearPrimFlags);
        }

        FlushHashBuffer(hasher, buffer, ref offset);
        hasher.GetHashAndReset(digest);
        return GroundTileHash.FromSha256(digest);
    }

    private static int CompareJobs
    (
        GroundTileJob lhs,
        GroundTileJob rhs
    )
    {
        var cmp = lhs.PartHash.CompareTo(rhs.PartHash);

        if (cmp != 0)
            return cmp;

        cmp = CompareMatrix(lhs.Instance.WorldTransform, rhs.Instance.WorldTransform);

        if (cmp != 0)
            return cmp;

        cmp = lhs.Instance.Material.CompareTo(rhs.Instance.Material);

        if (cmp != 0)
            return cmp;

        cmp = lhs.Instance.MaterialMask.CompareTo(rhs.Instance.MaterialMask);

        if (cmp != 0)
            return cmp;

        cmp = ((int)lhs.Instance.ForceSetPrimFlags).CompareTo((int)rhs.Instance.ForceSetPrimFlags);

        return cmp != 0 ?
                   cmp :
                   ((int)lhs.Instance.ForceClearPrimFlags).CompareTo((int)rhs.Instance.ForceClearPrimFlags);
    }

    private static int CompareMatrix
    (
        Matrix4x3 lhs,
        Matrix4x3 rhs
    )
    {
        var cmp = CompareVector3(lhs.Row0, rhs.Row0);

        if (cmp != 0)
            return cmp;

        cmp = CompareVector3(lhs.Row1, rhs.Row1);

        if (cmp != 0)
            return cmp;

        cmp = CompareVector3(lhs.Row2, rhs.Row2);

        return cmp != 0 ?
                   cmp :
                   CompareVector3(lhs.Row3, rhs.Row3);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int CompareVector3
    (
        Vector3 lhs,
        Vector3 rhs
    )
    {
        var cmp = CompareNormalizedSingle(lhs.X, rhs.X);

        if (cmp != 0)
            return cmp;

        cmp = CompareNormalizedSingle(lhs.Y, rhs.Y);

        return cmp != 0 ?
                   cmp :
                   CompareNormalizedSingle(lhs.Z, rhs.Z);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int NormalizeSingleBits
    (
        float value
    )
    {
        var normalized = value == 0f ?
                             0f :
                             value;
        return BitConverter.SingleToInt32Bits(normalized);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int CompareNormalizedSingle
    (
        float lhs,
        float rhs
    ) =>
        NormalizeSingleBits(lhs).CompareTo(NormalizeSingleBits(rhs));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void EnsureBufferSpace
    (
        IncrementalHash hasher,
        byte[]          buffer,
        ref int         offset,
        int             bytesNeeded
    )
    {
        if (offset + bytesNeeded > buffer.Length)
            FlushHashBuffer(hasher, buffer, ref offset);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void FlushHashBuffer
    (
        IncrementalHash hasher,
        byte[]          buffer,
        ref int         offset
    )
    {
        if (offset == 0)
            return;

        hasher.AppendData(buffer.AsSpan(0, offset));
        offset = 0;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void WriteInt32
    (
        IncrementalHash hasher,
        byte[]          buffer,
        ref int         offset,
        int             value
    )
    {
        EnsureBufferSpace(hasher, buffer, ref offset, sizeof(int));
        WriteInt32Unsafe(buffer, ref offset, value);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void WriteNormalizedSingleUnsafe
    (
        byte[]  destination,
        ref int offset,
        float   value
    )
    {
        BinaryPrimitives.WriteInt32LittleEndian(destination.AsSpan(offset, sizeof(int)), NormalizeSingleBits(value));
        offset += sizeof(int);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void WriteInt32Unsafe
    (
        byte[]  destination,
        ref int offset,
        int     value
    )
    {
        BinaryPrimitives.WriteInt32LittleEndian(destination.AsSpan(offset, sizeof(int)), value);
        offset += sizeof(int);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void WriteUInt64Unsafe
    (
        byte[]  destination,
        ref int offset,
        ulong   value
    )
    {
        BinaryPrimitives.WriteUInt64LittleEndian(destination.AsSpan(offset, sizeof(ulong)), value);
        offset += sizeof(ulong);
    }

    #region 常量

    private const int SHA256_BYTES = 32;

    private const int HASH_CHUNK_BYTES = 16 * 1024;

    private const int VERTEX_BYTES = sizeof(float) * 3;

    private const int PRIMITIVE_BYTES = (sizeof(int) * 4) + sizeof(ulong);

    private const int JOB_RECORD_BYTES = GroundTileHash.BYTE_LENGTH + (sizeof(float) * 12) + (sizeof(ulong) * 2) + (sizeof(int) * 2);

    #endregion
}
