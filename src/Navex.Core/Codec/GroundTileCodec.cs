using System.Buffers;
using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using DotRecast.Detour;
using Navex.Core.Build.Ground;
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
        var h                  = data.header;
        var mainVertCount      = Math.Clamp(h.vertCount - (h.offMeshConCount * 2), 0, h.vertCount);
        var quantizeMainVerts  = CanQuantizeMainVerts(data, mainVertCount);
        var totalPolyVertCount = CountTotalPolyVerts(data.polys, h.polyCount);

        uncompressedBytes = MeasureMeshTileBytes(h, mainVertCount, quantizeMainVerts, totalPolyVertCount);
        var rawBuffer = ArrayPool<byte>.Shared.Rent(uncompressedBytes);

        try
        {
            WriteMeshTile(rawBuffer.AsSpan(0,                    uncompressedBytes), data, mainVertCount, quantizeMainVerts, totalPolyVertCount);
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
        var rawSize   = cellCount        * 3 * sizeof(float);
        var rawBuffer = ArrayPool<byte>.Shared.Rent(rawSize);

        try
        {
            var offset = 0;
            WriteStructSpan(rawBuffer.AsSpan(0, rawSize), ref offset, diveLayer.EntryHeights.AsSpan(0, cellCount));
            WriteStructSpan(rawBuffer.AsSpan(0, rawSize), ref offset, diveLayer.ExitHeights.AsSpan(0, cellCount));
            WriteStructSpan(rawBuffer.AsSpan(0, rawSize), ref offset, diveLayer.CeilingHeights.AsSpan(0, cellCount));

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
            rawBytes        != countX * countZ * 3 * sizeof(float))
            return DiveLayerData.Empty;

        var compressedPool = ArrayPool<byte>.Shared.Rent(compressedBytes);
        var rawPool        = ArrayPool<byte>.Shared.Rent(rawBytes);

        try
        {
            reader.BaseStream.ReadExactly(compressedPool.AsSpan(0, compressedBytes));

            using var decompressor = new Decompressor();
            DecompressChunk(decompressor, compressedPool.AsSpan(0, compressedBytes), rawPool.AsSpan(0, rawBytes));

            var cellCount      = countX * countZ;
            var offset         = 0;
            var entryHeights   = ReadStructArray<float>(rawPool.AsSpan(0, rawBytes), ref offset, cellCount);
            var exitHeights    = ReadStructArray<float>(rawPool.AsSpan(0, rawBytes), ref offset, cellCount);
            var ceilingHeights = ReadStructArray<float>(rawPool.AsSpan(0, rawBytes), ref offset, cellCount);
            return new(originX, originZ, cellSize, countX, countZ, entryHeights, exitHeights, ceilingHeights);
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

    private static bool CanQuantizeMainVerts
    (
        DtMeshData data,
        int        mainVertCount
    )
    {
        var h = data.header;

        if (mainVertCount   <= 0 ||
            h.bvQuantFactor <= 0f)
            return false;

        const float INV_CH = 1f / GroundTileGridSpec.CELL_HEIGHT;
        var         invCs  = h.bvQuantFactor;
        var         cs     = 1f / invCs;
        var         verts  = data.verts;

        for (var i = 0; i < mainVertCount; ++i)
        {
            var idx = i                           * 3;
            var gx  = (verts[idx]     - h.bmin.X) * invCs;
            var gy  = (verts[idx + 1] - h.bmin.Y) * INV_CH;
            var gz  = (verts[idx + 2] - h.bmin.Z) * invCs;

            if (gx is < -0.1f or > 65535.1f ||
                gy is < -0.1f or > 65535.1f ||
                gz is < -0.1f or > 65535.1f)
                return false;

            var qx = MathF.Round(gx);
            var qy = MathF.Round(gy);
            var qz = MathF.Round(gz);

            if (MathF.Abs((qx * cs)                             - (verts[idx]     - h.bmin.X)) > QUANT_TOLERANCE ||
                MathF.Abs((qy * GroundTileGridSpec.CELL_HEIGHT) - (verts[idx + 1] - h.bmin.Y)) > QUANT_TOLERANCE ||
                MathF.Abs((qz * cs)                             - (verts[idx + 2] - h.bmin.Z)) > QUANT_TOLERANCE)
                return false;
        }

        return true;
    }

    private static int CountTotalPolyVerts
    (
        DtPoly[] polys,
        int      polyCount
    )
    {
        var total = 0;

        for (var i = 0; i < polyCount; ++i)
            total += polys[i].vertCount;

        return total;
    }

    private static int MeasureMeshTileBytes
    (
        DtMeshHeader h,
        int          mainVertCount,
        bool         quantizeMainVerts,
        int          totalPolyVertCount
    )
    {
        var offVertCount = h.vertCount - mainVertCount;
        var mainVertBytes = quantizeMainVerts ?
                                mainVertCount * 3 * sizeof(ushort) :
                                mainVertCount * 3 * sizeof(float);
        var offVertBytes = offVertCount * 3 * sizeof(float);
        var polyBytes = (h.polyCount        * (sizeof(byte) + sizeof(byte) + sizeof(ushort))) +
                        (totalPolyVertCount * 2 * sizeof(ushort));
        var detailMeshBytes = h.detailMeshCount * 2 * sizeof(byte);
        var detailVertBytes = h.detailVertCount * 3 * sizeof(ushort);
        var detailTriBytes  = h.detailTriCount  * 4 * sizeof(byte);
        var offMeshBytes    = h.offMeshConCount * Unsafe.SizeOf<DtOffMeshConnection>();

        return MESH_HEADER_BYTES +
               sizeof(byte)      +
               mainVertBytes     +
               offVertBytes      +
               polyBytes         +
               detailMeshBytes   +
               detailVertBytes   +
               detailTriBytes    +
               offMeshBytes;
    }

    private static void WriteMeshTile
    (
        Span<byte> dst,
        DtMeshData data,
        int        mainVertCount,
        bool       quantizeMainVerts,
        int        totalPolyVertCount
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

        dst[offset++] = quantizeMainVerts ?
                            TILE_FLAG_QUANTIZED_MAIN_VERTS :
                            (byte)0;

        WriteMainVerts(dst, ref offset, data.verts, mainVertCount, h, quantizeMainVerts);

        var offVertCount = h.vertCount - mainVertCount;

        if (offVertCount > 0)
            WriteStructSpan(dst, ref offset, data.verts.AsSpan(mainVertCount * 3, offVertCount * 3));

        WritePolys(dst, ref offset, data.polys, h.polyCount, totalPolyVertCount);
        WriteDetailMeshes(dst, ref offset, data.detailMeshes, h.detailMeshCount);
        WriteDetailVerts(dst, ref offset, data.detailVerts, h.detailVertCount, h);
        WriteDetailTris(dst, ref offset, data.detailTris, h.detailTriCount);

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

        var tileFlags         = src[offset++];
        var quantizeMainVerts = (tileFlags & TILE_FLAG_QUANTIZED_MAIN_VERTS) != 0;
        var mainVertCount     = Math.Clamp(h.vertCount - (h.offMeshConCount * 2), 0, h.vertCount);

        var verts = h.vertCount > 0 ?
                        GC.AllocateUninitializedArray<float>(h.vertCount * 3) :
                        [];
        ReadMainVerts(src, ref offset, verts, mainVertCount, h, quantizeMainVerts);

        var offVertCount = h.vertCount - mainVertCount;

        if (offVertCount > 0)
        {
            var dstBytes = MemoryMarshal.AsBytes(verts.AsSpan(mainVertCount * 3, offVertCount * 3));
            src.Slice(offset, dstBytes.Length).CopyTo(dstBytes);
            offset += dstBytes.Length;
        }

        var polys        = ReadPolys(src, ref offset, h.polyCount);
        var detailMeshes = ReadDetailMeshes(src, ref offset, h.detailMeshCount);
        var detailVerts  = ReadDetailVerts(src, ref offset, h.detailVertCount, h);
        var detailTris   = ReadDetailTris(src, ref offset, h.detailTriCount);
        var offMeshCons  = ReadStructArray<DtOffMeshConnection>(src, ref offset, h.offMeshConCount);

        DtBVNode[] bvTree;

        if (h.bvNodeCount > 0)
            h.bvNodeCount = DtNavMeshBuilder.BuildBoundingVolumeTree(h, verts, polys, detailMeshes, detailVerts, out bvTree);
        else
            bvTree = [];

        return new()
        {
            header       = h,
            verts        = verts,
            polys        = polys,
            detailMeshes = detailMeshes,
            detailVerts  = detailVerts,
            detailTris   = detailTris,
            bvTree       = bvTree,
            offMeshCons  = offMeshCons
        };
    }

    private static void WriteMainVerts
    (
        Span<byte>   dst,
        ref int      offset,
        float[]      verts,
        int          count,
        DtMeshHeader h,
        bool         quantize
    )
    {
        if (count == 0)
            return;

        if (quantize)
        {
            const float INV_CH = 1f / GroundTileGridSpec.CELL_HEIGHT;
            var         invCs  = h.bvQuantFactor;
            var         xSpan  = MemoryMarshal.Cast<byte, ushort>(dst.Slice(offset, count * sizeof(ushort)));
            offset += count * sizeof(ushort);
            var ySpan = MemoryMarshal.Cast<byte, ushort>(dst.Slice(offset, count * sizeof(ushort)));
            offset += count * sizeof(ushort);
            var zSpan = MemoryMarshal.Cast<byte, ushort>(dst.Slice(offset, count * sizeof(ushort)));
            offset += count * sizeof(ushort);

            for (var i = 0; i < count; ++i)
            {
                var idx = i * 3;
                xSpan[i] = (ushort)Math.Clamp((int)MathF.Round((verts[idx]     - h.bmin.X) * invCs),  0, ushort.MaxValue);
                ySpan[i] = (ushort)Math.Clamp((int)MathF.Round((verts[idx + 1] - h.bmin.Y) * INV_CH), 0, ushort.MaxValue);
                zSpan[i] = (ushort)Math.Clamp((int)MathF.Round((verts[idx + 2] - h.bmin.Z) * invCs),  0, ushort.MaxValue);
            }
        }
        else
        {
            var xSpan = MemoryMarshal.Cast<byte, float>(dst.Slice(offset, count * sizeof(float)));
            offset += count * sizeof(float);
            var ySpan = MemoryMarshal.Cast<byte, float>(dst.Slice(offset, count * sizeof(float)));
            offset += count * sizeof(float);
            var zSpan = MemoryMarshal.Cast<byte, float>(dst.Slice(offset, count * sizeof(float)));
            offset += count * sizeof(float);

            for (var i = 0; i < count; ++i)
            {
                var idx = i * 3;
                xSpan[i] = verts[idx];
                ySpan[i] = verts[idx + 1];
                zSpan[i] = verts[idx + 2];
            }
        }
    }

    private static void ReadMainVerts
    (
        ReadOnlySpan<byte> src,
        ref int            offset,
        float[]            verts,
        int                count,
        DtMeshHeader       h,
        bool               quantize
    )
    {
        if (count == 0)
            return;

        if (quantize)
        {
            var cs    = 1f / h.bvQuantFactor;
            var xSpan = MemoryMarshal.Cast<byte, ushort>(src.Slice(offset, count * sizeof(ushort)));
            offset += count * sizeof(ushort);
            var ySpan = MemoryMarshal.Cast<byte, ushort>(src.Slice(offset, count * sizeof(ushort)));
            offset += count * sizeof(ushort);
            var zSpan = MemoryMarshal.Cast<byte, ushort>(src.Slice(offset, count * sizeof(ushort)));
            offset += count * sizeof(ushort);

            for (var i = 0; i < count; ++i)
            {
                var idx = i                           * 3;
                verts[idx]     = h.bmin.X + (xSpan[i] * cs);
                verts[idx + 1] = h.bmin.Y + (ySpan[i] * GroundTileGridSpec.CELL_HEIGHT);
                verts[idx + 2] = h.bmin.Z + (zSpan[i] * cs);
            }
        }
        else
        {
            var xSpan = MemoryMarshal.Cast<byte, float>(src.Slice(offset, count * sizeof(float)));
            offset += count * sizeof(float);
            var ySpan = MemoryMarshal.Cast<byte, float>(src.Slice(offset, count * sizeof(float)));
            offset += count * sizeof(float);
            var zSpan = MemoryMarshal.Cast<byte, float>(src.Slice(offset, count * sizeof(float)));
            offset += count * sizeof(float);

            for (var i = 0; i < count; ++i)
            {
                var idx = i * 3;
                verts[idx]     = xSpan[i];
                verts[idx + 1] = ySpan[i];
                verts[idx + 2] = zSpan[i];
            }
        }
    }

    private static void WritePolys
    (
        Span<byte> dst,
        ref int    offset,
        DtPoly[]   polys,
        int        polyCount,
        int        totalPolyVertCount
    )
    {
        if (polyCount == 0)
            return;

        var vertCounts = dst.Slice(offset, polyCount);
        offset += polyCount;
        var areaAndTypes = dst.Slice(offset, polyCount);
        offset += polyCount;
        var flagsSpan = MemoryMarshal.Cast<byte, ushort>(dst.Slice(offset, polyCount * sizeof(ushort)));
        offset += polyCount * sizeof(ushort);
        var polyVerts = MemoryMarshal.Cast<byte, ushort>(dst.Slice(offset, totalPolyVertCount * sizeof(ushort)));
        offset += totalPolyVertCount * sizeof(ushort);
        var polyNeis = MemoryMarshal.Cast<byte, ushort>(dst.Slice(offset, totalPolyVertCount * sizeof(ushort)));
        offset += totalPolyVertCount * sizeof(ushort);

        var cursor = 0;

        for (var i = 0; i < polyCount; ++i)
        {
            ref readonly var p  = ref polys[i];
            var              vc = p.vertCount;
            vertCounts[i]   = (byte)vc;
            areaAndTypes[i] = (byte)p.areaAndtype;
            flagsSpan[i]    = (ushort)p.flags;

            for (var j = 0; j < vc; ++j)
            {
                polyVerts[cursor] = p.verts[j];
                polyNeis[cursor]  = p.neis[j];
                cursor++;
            }
        }
    }

    private static DtPoly[] ReadPolys
    (
        ReadOnlySpan<byte> src,
        ref int            offset,
        int                polyCount
    )
    {
        if (polyCount == 0)
            return [];

        var vertCounts = src.Slice(offset, polyCount);
        offset += polyCount;
        var areaAndTypes = src.Slice(offset, polyCount);
        offset += polyCount;
        var flagsSpan = MemoryMarshal.Cast<byte, ushort>(src.Slice(offset, polyCount * sizeof(ushort)));
        offset += polyCount * sizeof(ushort);

        var totalPolyVertCount = 0;

        for (var i = 0; i < polyCount; ++i)
            totalPolyVertCount += vertCounts[i];

        var polyVerts = MemoryMarshal.Cast<byte, ushort>(src.Slice(offset, totalPolyVertCount * sizeof(ushort)));
        offset += totalPolyVertCount * sizeof(ushort);
        var polyNeis = MemoryMarshal.Cast<byte, ushort>(src.Slice(offset, totalPolyVertCount * sizeof(ushort)));
        offset += totalPolyVertCount * sizeof(ushort);

        var polys  = new DtPoly[polyCount];
        var cursor = 0;

        for (var i = 0; i < polyCount; ++i)
        {
            var     vc = vertCounts[i];
            ref var p  = ref polys[i];
            p.index       = i;
            p.firstLink   = 0;
            p.vertCount   = vc;
            p.areaAndtype = areaAndTypes[i];
            p.flags       = flagsSpan[i];

            for (var j = 0; j < vc; ++j)
            {
                p.verts[j] = polyVerts[cursor];
                p.neis[j]  = polyNeis[cursor];
                cursor++;
            }
        }

        return polys;
    }

    private static void WriteDetailMeshes
    (
        Span<byte>     dst,
        ref int        offset,
        DtPolyDetail[] detailMeshes,
        int            count
    )
    {
        if (count == 0)
            return;

        var vertCounts = dst.Slice(offset, count);
        offset += count;
        var triCounts = dst.Slice(offset, count);
        offset += count;

        for (var i = 0; i < count; ++i)
        {
            ref readonly var dm = ref detailMeshes[i];
            vertCounts[i] = dm.vertCount;
            triCounts[i]  = dm.triCount;
        }
    }

    private static DtPolyDetail[] ReadDetailMeshes
    (
        ReadOnlySpan<byte> src,
        ref int            offset,
        int                count
    )
    {
        if (count == 0)
            return [];

        var vertCounts = src.Slice(offset, count);
        offset += count;
        var triCounts = src.Slice(offset, count);
        offset += count;

        var result   = GC.AllocateUninitializedArray<DtPolyDetail>(count);
        var vertBase = 0;
        var triBase  = 0;

        for (var i = 0; i < count; ++i)
        {
            var vc = vertCounts[i];
            var tc = triCounts[i];
            result[i] =  new(vertBase, triBase, vc, tc);
            vertBase  += vc;
            triBase   += tc;
        }

        return result;
    }

    private static void WriteDetailVerts
    (
        Span<byte>   dst,
        ref int      offset,
        float[]      detailVerts,
        int          count,
        DtMeshHeader h
    )
    {
        if (count == 0)
            return;

        var dx = h.bmax.X - h.bmin.X;
        var dy = h.bmax.Y - h.bmin.Y;
        var dz = h.bmax.Z - h.bmin.Z;
        var scaleX = dx > 0f ?
                         ushort.MaxValue / dx :
                         0f;
        var scaleY = dy > 0f ?
                         ushort.MaxValue / dy :
                         0f;
        var scaleZ = dz > 0f ?
                         ushort.MaxValue / dz :
                         0f;

        var xSpan = MemoryMarshal.Cast<byte, ushort>(dst.Slice(offset, count * sizeof(ushort)));
        offset += count * sizeof(ushort);
        var ySpan = MemoryMarshal.Cast<byte, ushort>(dst.Slice(offset, count * sizeof(ushort)));
        offset += count * sizeof(ushort);
        var zSpan = MemoryMarshal.Cast<byte, ushort>(dst.Slice(offset, count * sizeof(ushort)));
        offset += count * sizeof(ushort);

        for (var i = 0; i < count; ++i)
        {
            var idx = i * 3;
            xSpan[i] = (ushort)Math.Clamp((int)MathF.Round((detailVerts[idx]     - h.bmin.X) * scaleX), 0, ushort.MaxValue);
            ySpan[i] = (ushort)Math.Clamp((int)MathF.Round((detailVerts[idx + 1] - h.bmin.Y) * scaleY), 0, ushort.MaxValue);
            zSpan[i] = (ushort)Math.Clamp((int)MathF.Round((detailVerts[idx + 2] - h.bmin.Z) * scaleZ), 0, ushort.MaxValue);
        }
    }

    private static float[] ReadDetailVerts
    (
        ReadOnlySpan<byte> src,
        ref int            offset,
        int                count,
        DtMeshHeader       h
    )
    {
        if (count == 0)
            return [];

        var stepX = (h.bmax.X - h.bmin.X) / ushort.MaxValue;
        var stepY = (h.bmax.Y - h.bmin.Y) / ushort.MaxValue;
        var stepZ = (h.bmax.Z - h.bmin.Z) / ushort.MaxValue;

        var xSpan = MemoryMarshal.Cast<byte, ushort>(src.Slice(offset, count * sizeof(ushort)));
        offset += count * sizeof(ushort);
        var ySpan = MemoryMarshal.Cast<byte, ushort>(src.Slice(offset, count * sizeof(ushort)));
        offset += count * sizeof(ushort);
        var zSpan = MemoryMarshal.Cast<byte, ushort>(src.Slice(offset, count * sizeof(ushort)));
        offset += count * sizeof(ushort);

        var result = GC.AllocateUninitializedArray<float>(count * 3);

        for (var i = 0; i < count; ++i)
        {
            var idx = i                            * 3;
            result[idx]     = h.bmin.X + (xSpan[i] * stepX);
            result[idx + 1] = h.bmin.Y + (ySpan[i] * stepY);
            result[idx + 2] = h.bmin.Z + (zSpan[i] * stepZ);
        }

        return result;
    }

    private static void WriteDetailTris
    (
        Span<byte> dst,
        ref int    offset,
        byte[]     detailTris,
        int        count
    )
    {
        if (count == 0)
            return;

        var c0 = dst.Slice(offset, count);
        offset += count;
        var c1 = dst.Slice(offset, count);
        offset += count;
        var c2 = dst.Slice(offset, count);
        offset += count;
        var c3 = dst.Slice(offset, count);
        offset += count;

        for (var i = 0; i < count; ++i)
        {
            var idx = i * 4;
            c0[i] = detailTris[idx];
            c1[i] = detailTris[idx + 1];
            c2[i] = detailTris[idx + 2];
            c3[i] = detailTris[idx + 3];
        }
    }

    private static byte[] ReadDetailTris
    (
        ReadOnlySpan<byte> src,
        ref int            offset,
        int                count
    )
    {
        if (count == 0)
            return [];

        var c0 = src.Slice(offset, count);
        offset += count;
        var c1 = src.Slice(offset, count);
        offset += count;
        var c2 = src.Slice(offset, count);
        offset += count;
        var c3 = src.Slice(offset, count);
        offset += count;

        var result = GC.AllocateUninitializedArray<byte>(count * 4);

        for (var i = 0; i < count; ++i)
        {
            var idx = i * 4;
            result[idx]     = c0[i];
            result[idx + 1] = c1[i];
            result[idx + 2] = c2[i];
            result[idx + 3] = c3[i];
        }

        return result;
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

    public const int ZSTD_COMPRESSION_LEVEL = 6;

    private const int MESH_HEADER_BYTES = (15 * sizeof(int)) + (10 * sizeof(float));

    private const byte TILE_FLAG_QUANTIZED_MAIN_VERTS = 1 << 0;

    private const float QUANT_TOLERANCE = 1e-3f;

    #endregion
}
