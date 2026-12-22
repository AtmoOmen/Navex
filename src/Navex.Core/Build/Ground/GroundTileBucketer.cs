using System.Buffers;
using System.Buffers.Binary;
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

        using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var       digest = new byte[SHA256_BYTES];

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

                    if (worldBounds.Max.X < WorldBounds.MIN ||
                        worldBounds.Min.X > WorldBounds.MAX ||
                        worldBounds.Max.Z < WorldBounds.MIN ||
                        worldBounds.Min.Z > WorldBounds.MAX)
                        continue;

                    if (!partHashCache.TryGetValue(part, out var partHash))
                    {
                        partHash            = ComputePartHash(part, hasher, digest);
                        partHashCache[part] = partHash;
                    }

                    var minX = Math.Clamp
                    (
                        (int)MathF.Floor((worldBounds.Min.X - spec.BorderSizeWorld - WorldBounds.MIN) * spec.InvTileWorldSize),
                        0,
                        spec.TilesPerAxis - 1
                    );
                    var maxX = Math.Clamp
                    (
                        (int)MathF.Floor((worldBounds.Max.X + spec.BorderSizeWorld - WorldBounds.MIN) * spec.InvTileWorldSize),
                        0,
                        spec.TilesPerAxis - 1
                    );
                    var minZ = Math.Clamp
                    (
                        (int)MathF.Floor((worldBounds.Min.Z - spec.BorderSizeWorld - WorldBounds.MIN) * spec.InvTileWorldSize),
                        0,
                        spec.TilesPerAxis - 1
                    );
                    var maxZ = Math.Clamp
                    (
                        (int)MathF.Floor((worldBounds.Max.Z + spec.BorderSizeWorld - WorldBounds.MIN) * spec.InvTileWorldSize),
                        0,
                        spec.TilesPerAxis - 1
                    );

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
            var hash  = ComputeTileHash(tileX, tileZ, signatureBytes, jobs, hasher, digest);
            tiles.Add(new(tileIndex, tileX, tileZ, hash, jobs));
        }

        return new(spec, tiles);
    }

    public static BuildScene ExtractSubsetScene
    (
        BuildScene                      source,
        IReadOnlyList<GroundTileBucket> targetBuckets
    )
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(targetBuckets);

        var neededParts     = new HashSet<MeshPart>(ReferenceEqualityComparer.Instance);
        var neededInstances = new HashSet<MeshInstance>(ReferenceEqualityComparer.Instance);

        foreach (var bucket in targetBuckets)
        {
            foreach (var job in bucket.Jobs)
            {
                neededParts.Add(job.Part);
                neededInstances.Add(job.Instance);
            }
        }

        var subset = new BuildScene();

        foreach (var (key, mesh) in source.Meshes)
        {
            List<MeshInstance>? filteredInstances = null;

            foreach (var instance in mesh.Instances)
            {
                if (!neededInstances.Contains(instance))
                    continue;

                filteredInstances ??= [];
                filteredInstances.Add(instance);
            }

            if (filteredInstances == null)
                continue;

            List<MeshPart>? filteredParts = null;

            foreach (var part in mesh.Parts)
            {
                if (!neededParts.Contains(part))
                    continue;

                filteredParts ??= [];
                filteredParts.Add(part);
            }

            if (filteredParts == null)
                continue;

            var subsetMesh = new Mesh
            {
                MeshType    = mesh.MeshType,
                LocalBounds = mesh.LocalBounds
            };
            subsetMesh.Parts.AddRange(filteredParts);
            subsetMesh.Instances.AddRange(filteredInstances);
            subset.Meshes[key] = subsetMesh;
        }

        return subset;
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static GroundTileHash ComputePartHash
    (
        MeshPart        part,
        IncrementalHash hasher,
        byte[]          digest
    )
    {
        var vertices   = part.VertexSpan;
        var primitives = part.PrimitiveSpan;
        var vertBytes  = vertices.Length   * VERTEX_BYTES;
        var primBytes  = primitives.Length * PRIMITIVE_BYTES;
        var totalBytes = (sizeof(int) * 2) + vertBytes + primBytes;
        var buffer     = ArrayPool<byte>.Shared.Rent(totalBytes);

        try
        {
            var span   = buffer.AsSpan(0, totalBytes);
            var offset = 0;

            WriteInt32(span, ref offset, vertices.Length);
            WriteInt32(span, ref offset, primitives.Length);

            foreach (var v in vertices)
            {
                WriteNormalizedSingle(span, ref offset, v.X);
                WriteNormalizedSingle(span, ref offset, v.Y);
                WriteNormalizedSingle(span, ref offset, v.Z);
            }

            foreach (ref readonly var p in primitives)
            {
                WriteInt32(span, ref offset, p.V1);
                WriteInt32(span, ref offset, p.V2);
                WriteInt32(span, ref offset, p.V3);
                WriteInt32(span, ref offset, (int)p.Flags);
                WriteUInt64(span, ref offset, p.Material);
            }

            hasher.AppendData(span);
            hasher.GetHashAndReset(digest);
            return GroundTileHash.FromSha256(digest);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static GroundTileHash ComputeTileHash
    (
        int                 tileX,
        int                 tileZ,
        byte[]              signatureBytes,
        List<GroundTileJob> jobs,
        IncrementalHash     hasher,
        byte[]              digest
    )
    {
        var headerBytes = (sizeof(int) * 4) + signatureBytes.Length;
        var totalBytes  = headerBytes       + (jobs.Count * JOB_RECORD_BYTES);
        var buffer      = ArrayPool<byte>.Shared.Rent(totalBytes);

        try
        {
            var span   = buffer.AsSpan(0, totalBytes);
            var offset = 0;

            WriteInt32(span, ref offset, tileX);
            WriteInt32(span, ref offset, tileZ);
            WriteInt32(span, ref offset, signatureBytes.Length);
            signatureBytes.CopyTo(span.Slice(offset, signatureBytes.Length));
            offset += signatureBytes.Length;
            WriteInt32(span, ref offset, jobs.Count);

            foreach (var job in jobs)
            {
                job.PartHash.Write(span.Slice(offset, GroundTileHash.BYTE_LENGTH));
                offset += GroundTileHash.BYTE_LENGTH;

                var transform = job.Instance.WorldTransform;
                WriteNormalizedSingle(span, ref offset, transform.Row0.X);
                WriteNormalizedSingle(span, ref offset, transform.Row0.Y);
                WriteNormalizedSingle(span, ref offset, transform.Row0.Z);
                WriteNormalizedSingle(span, ref offset, transform.Row1.X);
                WriteNormalizedSingle(span, ref offset, transform.Row1.Y);
                WriteNormalizedSingle(span, ref offset, transform.Row1.Z);
                WriteNormalizedSingle(span, ref offset, transform.Row2.X);
                WriteNormalizedSingle(span, ref offset, transform.Row2.Y);
                WriteNormalizedSingle(span, ref offset, transform.Row2.Z);
                WriteNormalizedSingle(span, ref offset, transform.Row3.X);
                WriteNormalizedSingle(span, ref offset, transform.Row3.Y);
                WriteNormalizedSingle(span, ref offset, transform.Row3.Z);

                WriteUInt64(span, ref offset, job.Instance.Material);
                WriteUInt64(span, ref offset, job.Instance.MaterialMask);
                WriteInt32(span, ref offset, (int)job.Instance.ForceSetPrimFlags);
                WriteInt32(span, ref offset, (int)job.Instance.ForceClearPrimFlags);
            }

            hasher.AppendData(span);
            hasher.GetHashAndReset(digest);
            return GroundTileHash.FromSha256(digest);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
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
        var cmp = CompareNormalizedSingle(lhs.Row0.X, rhs.Row0.X);

        if (cmp != 0)
            return cmp;

        cmp = CompareNormalizedSingle(lhs.Row0.Y, rhs.Row0.Y);

        if (cmp != 0)
            return cmp;

        cmp = CompareNormalizedSingle(lhs.Row0.Z, rhs.Row0.Z);

        if (cmp != 0)
            return cmp;

        cmp = CompareNormalizedSingle(lhs.Row1.X, rhs.Row1.X);

        if (cmp != 0)
            return cmp;

        cmp = CompareNormalizedSingle(lhs.Row1.Y, rhs.Row1.Y);

        if (cmp != 0)
            return cmp;

        cmp = CompareNormalizedSingle(lhs.Row1.Z, rhs.Row1.Z);

        if (cmp != 0)
            return cmp;

        cmp = CompareNormalizedSingle(lhs.Row2.X, rhs.Row2.X);

        if (cmp != 0)
            return cmp;

        cmp = CompareNormalizedSingle(lhs.Row2.Y, rhs.Row2.Y);

        if (cmp != 0)
            return cmp;

        cmp = CompareNormalizedSingle(lhs.Row2.Z, rhs.Row2.Z);

        if (cmp != 0)
            return cmp;

        cmp = CompareNormalizedSingle(lhs.Row3.X, rhs.Row3.X);

        if (cmp != 0)
            return cmp;

        cmp = CompareNormalizedSingle(lhs.Row3.Y, rhs.Row3.Y);

        return cmp != 0 ?
                   cmp :
                   CompareNormalizedSingle(lhs.Row3.Z, rhs.Row3.Z);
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
    private static void WriteNormalizedSingle
    (
        Span<byte> destination,
        ref int    offset,
        float      value
    )
    {
        BinaryPrimitives.WriteInt32LittleEndian(destination.Slice(offset, sizeof(int)), NormalizeSingleBits(value));
        offset += sizeof(int);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void WriteInt32
    (
        Span<byte> destination,
        ref int    offset,
        int        value
    )
    {
        BinaryPrimitives.WriteInt32LittleEndian(destination.Slice(offset, sizeof(int)), value);
        offset += sizeof(int);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void WriteUInt64
    (
        Span<byte> destination,
        ref int    offset,
        ulong      value
    )
    {
        BinaryPrimitives.WriteUInt64LittleEndian(destination.Slice(offset, sizeof(ulong)), value);
        offset += sizeof(ulong);
    }

    #region 常量

    private const int SHA256_BYTES = 32;

    private const int VERTEX_BYTES = sizeof(float) * 3;

    private const int PRIMITIVE_BYTES = (sizeof(int) * 4) + sizeof(ulong);

    private const int JOB_RECORD_BYTES = GroundTileHash.BYTE_LENGTH + (sizeof(float) * 12) + (sizeof(ulong) * 2) + (sizeof(int) * 2);

    #endregion
}
