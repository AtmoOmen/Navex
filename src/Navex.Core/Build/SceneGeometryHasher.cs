using System.Buffers;
using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using Navex.Core.Build.Models;
using Navex.Core.Data;
using Navex.Core.Geometry;

namespace Navex.Core.Build;

public static class SceneGeometryHasher
{
    private readonly record struct InstancePartRecord
    (
        ContentHash  PartHash,
        MeshInstance Instance
    );

    // 规避 .NET 10.0.1 Tiered PGO + OSR 下 IncrementalHash 触发的 CLR 访问冲突
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static ContentHash ComputeFlightSceneHash
    (
        BuildScene                         scene,
        Dictionary<MeshPart, ContentHash>? partHashCache = null
    )
    {
        ArgumentNullException.ThrowIfNull(scene);

        partHashCache ??= new(ReferenceEqualityComparer.Instance);
        var records = new List<InstancePartRecord>();

        using var hasher     = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var       digest     = new byte[SHA256_BYTES];
        var       hashBuffer = ArrayPool<byte>.Shared.Rent(HASH_CHUNK_BYTES);

        try
        {
            foreach (var mesh in scene.Meshes.Values)
            {
                foreach (var instance in mesh.Instances)
                {
                    foreach (var part in mesh.Parts)
                    {
                        if (part.Vertices.Count   == 0 ||
                            part.Primitives.Count == 0)
                            continue;

                        if (!partHashCache.TryGetValue(part, out var partHash))
                        {
                            partHash            = ComputePartHash(part, hasher, hashBuffer, digest);
                            partHashCache[part] = partHash;
                        }

                        records.Add(new(partHash, instance));
                    }
                }
            }

            records.Sort(CompareRecords);

            var offset = 0;
            WriteInt32(hasher, hashBuffer, ref offset, records.Count);

            foreach (var record in records)
            {
                EnsureBufferSpace(hasher, hashBuffer, ref offset, INSTANCE_RECORD_BYTES);
                WriteInstanceRecordUnsafe(hashBuffer, ref offset, record.PartHash, record.Instance);
            }

            FlushHashBuffer(hasher, hashBuffer, ref offset);
            hasher.GetHashAndReset(digest);
            return ContentHash.FromSha256(digest);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(hashBuffer);
        }
    }

    // 规避 .NET 10.0.1 Tiered PGO + OSR 下 IncrementalHash 触发的 CLR 访问冲突
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    internal static ContentHash ComputePartHash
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
        return ContentHash.FromSha256(digest);
    }

    internal static void WriteInstanceRecordUnsafe
    (
        byte[]       destination,
        ref int      offset,
        ContentHash  partHash,
        MeshInstance instance
    )
    {
        partHash.Write(destination.AsSpan(offset, ContentHash.BYTE_LENGTH));
        offset += ContentHash.BYTE_LENGTH;

        var transform = instance.WorldTransform;
        WriteNormalizedSingleUnsafe(destination, ref offset, transform.Row0.X);
        WriteNormalizedSingleUnsafe(destination, ref offset, transform.Row0.Y);
        WriteNormalizedSingleUnsafe(destination, ref offset, transform.Row0.Z);
        WriteNormalizedSingleUnsafe(destination, ref offset, transform.Row1.X);
        WriteNormalizedSingleUnsafe(destination, ref offset, transform.Row1.Y);
        WriteNormalizedSingleUnsafe(destination, ref offset, transform.Row1.Z);
        WriteNormalizedSingleUnsafe(destination, ref offset, transform.Row2.X);
        WriteNormalizedSingleUnsafe(destination, ref offset, transform.Row2.Y);
        WriteNormalizedSingleUnsafe(destination, ref offset, transform.Row2.Z);
        WriteNormalizedSingleUnsafe(destination, ref offset, transform.Row3.X);
        WriteNormalizedSingleUnsafe(destination, ref offset, transform.Row3.Y);
        WriteNormalizedSingleUnsafe(destination, ref offset, transform.Row3.Z);

        WriteUInt64Unsafe(destination, ref offset, instance.Material);
        WriteUInt64Unsafe(destination, ref offset, instance.MaterialMask);
        WriteInt32Unsafe(destination, ref offset, (int)instance.ForceSetPrimFlags);
        WriteInt32Unsafe(destination, ref offset, (int)instance.ForceClearPrimFlags);
    }

    internal static int CompareInstanceRecords
    (
        ContentHash  lhsPartHash,
        MeshInstance lhsInstance,
        ContentHash  rhsPartHash,
        MeshInstance rhsInstance
    )
    {
        var cmp = lhsPartHash.CompareTo(rhsPartHash);

        if (cmp != 0)
            return cmp;

        cmp = CompareMatrix(lhsInstance.WorldTransform, rhsInstance.WorldTransform);

        if (cmp != 0)
            return cmp;

        cmp = lhsInstance.Material.CompareTo(rhsInstance.Material);

        if (cmp != 0)
            return cmp;

        cmp = lhsInstance.MaterialMask.CompareTo(rhsInstance.MaterialMask);

        if (cmp != 0)
            return cmp;

        cmp = ((int)lhsInstance.ForceSetPrimFlags).CompareTo((int)rhsInstance.ForceSetPrimFlags);

        return cmp != 0 ?
                   cmp :
                   ((int)lhsInstance.ForceClearPrimFlags).CompareTo((int)rhsInstance.ForceClearPrimFlags);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void EnsureBufferSpace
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
    internal static void FlushHashBuffer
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
    internal static void WriteInt32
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
    internal static void WriteNormalizedSingleUnsafe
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
    internal static void WriteInt32Unsafe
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
    internal static void WriteUInt64Unsafe
    (
        byte[]  destination,
        ref int offset,
        ulong   value
    )
    {
        BinaryPrimitives.WriteUInt64LittleEndian(destination.AsSpan(offset, sizeof(ulong)), value);
        offset += sizeof(ulong);
    }

    private static int CompareRecords
    (
        InstancePartRecord lhs,
        InstancePartRecord rhs
    ) =>
        CompareInstanceRecords(lhs.PartHash, lhs.Instance, rhs.PartHash, rhs.Instance);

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

    #region 常量

    internal const int SHA256_BYTES = 32;

    internal const int HASH_CHUNK_BYTES = 16 * 1024;

    internal const int INSTANCE_RECORD_BYTES = ContentHash.BYTE_LENGTH + (sizeof(float) * 12) + (sizeof(ulong) * 2) + (sizeof(int) * 2);

    private const int VERTEX_BYTES = sizeof(float) * 3;

    private const int PRIMITIVE_BYTES = (sizeof(int) * 4) + sizeof(ulong);

    #endregion
}
