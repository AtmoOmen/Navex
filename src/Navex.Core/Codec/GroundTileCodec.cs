using System.Buffers;
using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using DotRecast.Detour;
using Navex.Core.Data.Ground;
using ZstdSharp;

namespace Navex.Core.Codec;

public static class GroundTileCodec
{
    public static byte[] CompressTile
    (
        Compressor compressor,
        DtMeshData data,
        out int    uncompressedBytes
    )
    {
        uncompressedBytes = MeasureMeshTileBytes(data);
        var rawBuffer = ArrayPool<byte>.Shared.Rent(uncompressedBytes);

        try
        {
            WriteMeshTile(rawBuffer.AsSpan(0,                    uncompressedBytes), data);
            return CompressChunk(compressor, rawBuffer.AsSpan(0, uncompressedBytes));
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rawBuffer);
        }
    }

    public static DtMeshData DecompressTile
    (
        Decompressor       decompressor,
        ReadOnlySpan<byte> compressed,
        int                uncompressedBytes
    )
    {
        var rawBuffer = ArrayPool<byte>.Shared.Rent(uncompressedBytes);

        try
        {
            DecompressChunk(decompressor, compressed, rawBuffer.AsSpan(0, uncompressedBytes));
            return ReadMeshTile(rawBuffer.AsSpan(0,                       uncompressedBytes));
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rawBuffer);
        }
    }

    public static void WriteDiveLayer
    (
        BinaryWriter  writer,
        DiveLayerData diveLayer
    )
    {
        if (!diveLayer.HasDiveZones)
        {
            writer.Write((byte)0);
            return;
        }

        writer.Write((byte)1);
        writer.Write(diveLayer.OriginX);
        writer.Write(diveLayer.OriginZ);
        writer.Write(diveLayer.CellSize);
        writer.Write(diveLayer.CountX);
        writer.Write(diveLayer.CountZ);

        var cellCount = diveLayer.CountX * diveLayer.CountZ;
        var rawSize   = cellCount        * 2 * sizeof(float);
        var rawBuffer = ArrayPool<byte>.Shared.Rent(rawSize);

        try
        {
            var offset = 0;
            WriteStructSpan(rawBuffer.AsSpan(0, rawSize), ref offset, diveLayer.EntryHeights.AsSpan(0, cellCount));
            WriteStructSpan(rawBuffer.AsSpan(0, rawSize), ref offset, diveLayer.ExitHeights.AsSpan(0, cellCount));

            using var compressor = new Compressor(ZSTD_COMPRESSION_LEVEL);
            var       compressed = CompressChunk(compressor, rawBuffer.AsSpan(0, rawSize));
            writer.Write(compressed.Length);
            writer.Write(rawSize);
            writer.BaseStream.Write(compressed, 0, compressed.Length);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rawBuffer);
        }
    }

    public static DiveLayerData ReadDiveLayer
    (
        BinaryReader reader
    )
    {
        var hasDive = reader.ReadByte();

        if (hasDive == 0)
            return DiveLayerData.Empty;

        var originX         = reader.ReadSingle();
        var originZ         = reader.ReadSingle();
        var cellSize        = reader.ReadSingle();
        var countX          = reader.ReadInt32();
        var countZ          = reader.ReadInt32();
        var compressedBytes = reader.ReadInt32();
        var rawBytes        = reader.ReadInt32();

        if (countX          <= 0 ||
            countZ          <= 0 ||
            compressedBytes <= 0 ||
            rawBytes        != countX * countZ * 2 * sizeof(float))
            return DiveLayerData.Empty;

        var compressedPool = ArrayPool<byte>.Shared.Rent(compressedBytes);
        var rawPool        = ArrayPool<byte>.Shared.Rent(rawBytes);

        try
        {
            reader.BaseStream.ReadExactly(compressedPool.AsSpan(0, compressedBytes));

            using var decompressor = new Decompressor();
            DecompressChunk(decompressor, compressedPool.AsSpan(0, compressedBytes), rawPool.AsSpan(0, rawBytes));

            var cellCount    = countX * countZ;
            var offset       = 0;
            var entryHeights = ReadStructArray<float>(rawPool.AsSpan(0, rawBytes), ref offset, cellCount);
            var exitHeights  = ReadStructArray<float>(rawPool.AsSpan(0, rawBytes), ref offset, cellCount);
            return new(originX, originZ, cellSize, countX, countZ, entryHeights, exitHeights);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rawPool);
            ArrayPool<byte>.Shared.Return(compressedPool);
        }
    }

    public static byte[] CompressChunk
    (
        Compressor         compressor,
        ReadOnlySpan<byte> input
    )
    {
        var maxBound = Compressor.GetCompressBound(input.Length);
        var rented   = ArrayPool<byte>.Shared.Rent(maxBound);

        try
        {
            var written = compressor.Wrap(input, rented);
            var result  = GC.AllocateUninitializedArray<byte>(written);
            Buffer.BlockCopy(rented, 0, result, 0, written);
            return result;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rented);
        }
    }

    public static void DecompressChunk
    (
        Decompressor       decompressor,
        ReadOnlySpan<byte> compressed,
        Span<byte>         destination
    )
    {
        var written = decompressor.Unwrap(compressed, destination);

        if (written != destination.Length)
            throw new InvalidOperationException($"地面缓存块解压字节数不匹配: 期望 {destination.Length}, 实际 {written}");
    }

    public static void EnsureLittleEndian()
    {
        if (!BitConverter.IsLittleEndian)
            throw new PlatformNotSupportedException("缓存格式仅支持小端架构");
    }

    private static int MeasureMeshTileBytes
    (
        DtMeshData data
    )
    {
        var h = data.header;
        return MESH_HEADER_BYTES                                   +
               (h.vertCount       * 3 * sizeof(float))             +
               (h.polyCount       * Unsafe.SizeOf<DtPoly>())       +
               (h.detailMeshCount * Unsafe.SizeOf<DtPolyDetail>()) +
               (h.detailVertCount * 3 * sizeof(float))             +
               (h.detailTriCount  * 4)                             +
               (h.bvNodeCount     * Unsafe.SizeOf<DtBVNode>())     +
               (h.offMeshConCount * Unsafe.SizeOf<DtOffMeshConnection>());
    }

    private static void WriteMeshTile
    (
        Span<byte> dst,
        DtMeshData data
    )
    {
        var h      = data.header;
        var offset = 0;

        WriteInt32(dst, ref offset, h.magic);
        WriteInt32(dst, ref offset, h.version);
        WriteInt32(dst, ref offset, h.x);
        WriteInt32(dst, ref offset, h.y);
        WriteInt32(dst, ref offset, h.layer);
        WriteInt32(dst, ref offset, h.userId);
        WriteInt32(dst, ref offset, h.polyCount);
        WriteInt32(dst, ref offset, h.vertCount);
        WriteInt32(dst, ref offset, h.maxLinkCount);
        WriteInt32(dst, ref offset, h.detailMeshCount);
        WriteInt32(dst, ref offset, h.detailVertCount);
        WriteInt32(dst, ref offset, h.detailTriCount);
        WriteInt32(dst, ref offset, h.bvNodeCount);
        WriteInt32(dst, ref offset, h.offMeshConCount);
        WriteInt32(dst, ref offset, h.offMeshBase);
        WriteSingle(dst, ref offset, h.walkableHeight);
        WriteSingle(dst, ref offset, h.walkableRadius);
        WriteSingle(dst, ref offset, h.walkableClimb);
        WriteSingle(dst, ref offset, h.bmin.X);
        WriteSingle(dst, ref offset, h.bmin.Y);
        WriteSingle(dst, ref offset, h.bmin.Z);
        WriteSingle(dst, ref offset, h.bmax.X);
        WriteSingle(dst, ref offset, h.bmax.Y);
        WriteSingle(dst, ref offset, h.bmax.Z);
        WriteSingle(dst, ref offset, h.bvQuantFactor);

        WriteStructSpan(dst, ref offset, data.verts.AsSpan(0, h.vertCount * 3));
        WriteStructSpan(dst, ref offset, data.polys.AsSpan(0, h.polyCount));
        WriteStructSpan(dst, ref offset, data.detailMeshes.AsSpan(0, h.detailMeshCount));
        WriteStructSpan(dst, ref offset, data.detailVerts.AsSpan(0, h.detailVertCount * 3));
        WriteStructSpan(dst, ref offset, data.detailTris.AsSpan(0, h.detailTriCount   * 4));

        if (h.bvNodeCount > 0 &&
            data.bvTree   != null)
            WriteStructSpan(dst, ref offset, data.bvTree.AsSpan(0, h.bvNodeCount));

        if (h.offMeshConCount > 0 &&
            data.offMeshCons  != null)
            WriteStructSpan(dst, ref offset, data.offMeshCons.AsSpan(0, h.offMeshConCount));

        if (offset != dst.Length)
            throw new InvalidOperationException($"地面瓦片写入字节数不匹配: 期望 {dst.Length}, 实际 {offset}");
    }

    private static DtMeshData ReadMeshTile
    (
        ReadOnlySpan<byte> src
    )
    {
        var offset = 0;
        var h = new DtMeshHeader
        {
            magic           = ReadInt32(src, ref offset),
            version         = ReadInt32(src, ref offset),
            x               = ReadInt32(src, ref offset),
            y               = ReadInt32(src, ref offset),
            layer           = ReadInt32(src, ref offset),
            userId          = ReadInt32(src, ref offset),
            polyCount       = ReadInt32(src, ref offset),
            vertCount       = ReadInt32(src, ref offset),
            maxLinkCount    = ReadInt32(src, ref offset),
            detailMeshCount = ReadInt32(src, ref offset),
            detailVertCount = ReadInt32(src, ref offset),
            detailTriCount  = ReadInt32(src, ref offset),
            bvNodeCount     = ReadInt32(src, ref offset),
            offMeshConCount = ReadInt32(src, ref offset),
            offMeshBase     = ReadInt32(src, ref offset),
            walkableHeight  = ReadSingle(src, ref offset),
            walkableRadius  = ReadSingle(src, ref offset),
            walkableClimb   = ReadSingle(src, ref offset),
            bmin            = new(ReadSingle(src, ref offset), ReadSingle(src, ref offset), ReadSingle(src, ref offset)),
            bmax            = new(ReadSingle(src, ref offset), ReadSingle(src, ref offset), ReadSingle(src, ref offset)),
            bvQuantFactor   = ReadSingle(src, ref offset)
        };

        return new()
        {
            header       = h,
            verts        = ReadStructArray<float>(src, ref offset, h.vertCount * 3),
            polys        = ReadStructArray<DtPoly>(src, ref offset, h.polyCount),
            detailMeshes = ReadStructArray<DtPolyDetail>(src, ref offset, h.detailMeshCount),
            detailVerts  = ReadStructArray<float>(src, ref offset, h.detailVertCount * 3),
            detailTris   = ReadStructArray<byte>(src, ref offset, h.detailTriCount   * 4),
            bvTree       = ReadStructArray<DtBVNode>(src, ref offset, h.bvNodeCount),
            offMeshCons  = ReadStructArray<DtOffMeshConnection>(src, ref offset, h.offMeshConCount)
        };
    }

    private static void WriteStructSpan<T>
    (
        Span<byte>      dst,
        ref int         offset,
        ReadOnlySpan<T> data
    ) where T : unmanaged
    {
        if (data.IsEmpty)
            return;

        var bytes = MemoryMarshal.AsBytes(data);
        bytes.CopyTo(dst.Slice(offset, bytes.Length));
        offset += bytes.Length;
    }

    private static T[] ReadStructArray<T>
    (
        ReadOnlySpan<byte> src,
        ref int            offset,
        int                count
    ) where T : unmanaged
    {
        if (count == 0)
            return [];

        var result = GC.AllocateUninitializedArray<T>(count);
        var bytes  = MemoryMarshal.AsBytes(result.AsSpan());
        src.Slice(offset, bytes.Length).CopyTo(bytes);
        offset += bytes.Length;
        return result;
    }

    private static void WriteInt32
    (
        Span<byte> dst,
        ref int    offset,
        int        value
    )
    {
        BinaryPrimitives.WriteInt32LittleEndian(dst.Slice(offset, sizeof(int)), value);
        offset += sizeof(int);
    }

    private static int ReadInt32
    (
        ReadOnlySpan<byte> src,
        ref int            offset
    )
    {
        var value = BinaryPrimitives.ReadInt32LittleEndian(src.Slice(offset, sizeof(int)));
        offset += sizeof(int);
        return value;
    }

    private static void WriteSingle
    (
        Span<byte> dst,
        ref int    offset,
        float      value
    )
    {
        BinaryPrimitives.WriteSingleLittleEndian(dst.Slice(offset, sizeof(float)), value);
        offset += sizeof(float);
    }

    private static float ReadSingle
    (
        ReadOnlySpan<byte> src,
        ref int            offset
    )
    {
        var value = BinaryPrimitives.ReadSingleLittleEndian(src.Slice(offset, sizeof(float)));
        offset += sizeof(float);
        return value;
    }

    #region 常量

    public const int ZSTD_COMPRESSION_LEVEL = 2;

    private const int MESH_HEADER_BYTES = (15 * sizeof(int)) + (10 * sizeof(float));

    #endregion
}
