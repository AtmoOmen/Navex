using System.Buffers;
using System.Diagnostics;
using DotRecast.Detour;
using Navex.Core.Data;
using ZstdSharp;

namespace Navex.Core.Codec;

public sealed class GroundNavCodec : IGroundNavCodec
{
    private readonly record struct ActiveTile
    (
        long       TileRef,
        DtMeshData Data
    );

    private readonly record struct CompressedTile
    (
        long   TileRef,
        byte[] Data,
        int    CompressedBytes,
        int    UncompressedBytes
    );

    private readonly record struct TileEntry
    (
        long TileRef,
        long Offset,
        int  CompressedBytes,
        int  UncompressedBytes
    );

    public void Write
    (
        BinaryWriter  writer,
        GroundNavData data
    )
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(data);
        GroundTileCodec.EnsureLittleEndian();

        var mesh        = data.Mesh;
        var meshParams  = mesh.GetParams();
        var maxVerts    = mesh.GetMaxVertsPerPoly();
        var maxTiles    = mesh.GetMaxTiles();
        var activeTiles = new List<ActiveTile>(maxTiles);

        for (var i = 0; i < maxTiles; ++i)
        {
            var tile = mesh.GetTile(i);

            if (tile?.data?.header == null)
                continue;

            activeTiles.Add(new(mesh.GetTileRef(tile), tile.data));
        }

        var compressedTiles = new CompressedTile[activeTiles.Count];
        var concurrency     = Math.Clamp(Environment.ProcessorCount, 1, 8);

        if (activeTiles.Count > 0)
        {
            Parallel.For
            (
                0,
                activeTiles.Count,
                new ParallelOptions
                {
                    MaxDegreeOfParallelism = concurrency
                },
                () => new Compressor(GroundTileCodec.ZSTD_COMPRESSION_LEVEL),
                (i, _, compressor) =>
                {
                    var active     = activeTiles[i];
                    var compressed = GroundTileCodec.CompressTile(compressor, active.Data, out var rawSize);
                    compressedTiles[i] = new(active.TileRef, compressed, compressed.Length, rawSize);
                    return compressor;
                },
                compressor => compressor.Dispose()
            );
        }

        writer.Write(MAGIC);
        writer.Write(FORMAT_VERSION);
        writer.Write(data.Metadata.CacheKey);
        writer.Write(data.Metadata.CustomizationVersion);
        writer.Write(data.Metadata.BuildSignature);
        writer.Write(data.GeneratedDropDownLinkCount);
        writer.Write(data.GeneratedUpwardJumpLinkCount);

        writer.Write(meshParams.orig.X);
        writer.Write(meshParams.orig.Y);
        writer.Write(meshParams.orig.Z);
        writer.Write(meshParams.tileWidth);
        writer.Write(meshParams.tileHeight);
        writer.Write(meshParams.maxTiles);
        writer.Write(meshParams.maxPolys);
        writer.Write(maxVerts);
        writer.Write(compressedTiles.Length);

        var payloadCursor = writer.BaseStream.Position + ((long)compressedTiles.Length * TILE_ENTRY_BYTES);

        foreach (var tile in compressedTiles)
        {
            writer.Write(tile.TileRef);
            writer.Write(payloadCursor);
            writer.Write(tile.CompressedBytes);
            writer.Write(tile.UncompressedBytes);
            payloadCursor += tile.CompressedBytes;
        }

        foreach (var tile in compressedTiles)
            writer.BaseStream.Write(tile.Data, 0, tile.CompressedBytes);

        GroundTileCodec.WriteDiveLayer(writer, data.DiveLayer);
    }

    public NavCodecReadResult<GroundNavData>? TryRead
    (
        BinaryReader      reader,
        int               expectedCustomizationVersion,
        string            expectedBuildSignature,
        CancellationToken cancel = default
    )
    {
        ArgumentNullException.ThrowIfNull(reader);
        GroundTileCodec.EnsureLittleEndian();

        var startTimestamp = Stopwatch.GetTimestamp();

        if (reader.BaseStream.Length - reader.BaseStream.Position < sizeof(uint) + sizeof(int))
            return null;

        var magic         = reader.ReadUInt32();
        var formatVersion = reader.ReadInt32();

        if (magic         != MAGIC ||
            formatVersion != FORMAT_VERSION)
            return null;

        var cacheKey             = reader.ReadString();
        var customizationVersion = reader.ReadInt32();
        var buildSignature       = reader.ReadString();

        if (customizationVersion != expectedCustomizationVersion ||
            !string.Equals(buildSignature, expectedBuildSignature, StringComparison.Ordinal))
            return null;

        var dropDownCount   = reader.ReadInt32();
        var upwardJumpCount = reader.ReadInt32();

        var meshParams = new DtNavMeshParams
        {
            orig       = new(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle()),
            tileWidth  = reader.ReadSingle(),
            tileHeight = reader.ReadSingle(),
            maxTiles   = reader.ReadInt32(),
            maxPolys   = reader.ReadInt32()
        };
        var maxVertsPerPoly = reader.ReadInt32();
        var tileCount       = reader.ReadInt32();

        if (maxVertsPerPoly is <= 0 or > DtPoly.MAX_VERTS ||
            tileCount < 0)
            return null;

        var entries         = new TileEntry[tileCount];
        var compressedTotal = 0L;
        var rawTotal        = 0L;

        for (var i = 0; i < tileCount; ++i)
        {
            var entry = new TileEntry
            (
                reader.ReadInt64(),
                reader.ReadInt64(),
                reader.ReadInt32(),
                reader.ReadInt32()
            );
            entries[i]      =  entry;
            compressedTotal += entry.CompressedBytes;
            rawTotal        += entry.UncompressedBytes;
        }

        var mesh = new DtNavMesh();
        mesh.Init(meshParams, maxVertsPerPoly);

        if (tileCount > 0)
        {
            var source         = reader.BaseStream;
            var blockStart     = entries[0].Offset;
            var blockLength    = checked((int)compressedTotal);
            var compressedPool = ArrayPool<byte>.Shared.Rent(blockLength);

            try
            {
                source.Position = blockStart;
                source.ReadExactly(compressedPool.AsSpan(0, blockLength));

                var decodedTiles = new DtMeshData[tileCount];
                var concurrency  = Math.Clamp(Environment.ProcessorCount / 2, 1, 4);

                Parallel.For
                (
                    0,
                    tileCount,
                    new ParallelOptions
                    {
                        MaxDegreeOfParallelism = concurrency,
                        CancellationToken      = cancel
                    },
                    () => new Decompressor(),
                    (i, _, decompressor) =>
                    {
                        var entry       = entries[i];
                        var localOffset = checked((int)(entry.Offset - blockStart));
                        decodedTiles[i] = GroundTileCodec.DecompressTile
                        (
                            decompressor,
                            compressedPool.AsSpan(localOffset, entry.CompressedBytes),
                            entry.UncompressedBytes
                        );
                        return decompressor;
                    },
                    decompressor => decompressor.Dispose()
                );

                for (var i = 0; i < tileCount; ++i)
                    mesh.AddTile(decodedTiles[i], 0, entries[i].TileRef, out _);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(compressedPool);
            }
        }

        var diveLayer = GroundTileCodec.ReadDiveLayer(reader);
        var metadata  = new NavDataMetadata(cacheKey, formatVersion, customizationVersion, buildSignature);
        var ground    = new GroundNavData(metadata, mesh, dropDownCount, upwardJumpCount, diveLayer);
        var duration  = Stopwatch.GetElapsedTime(startTimestamp);
        return new(ground, compressedTotal, rawTotal, duration);
    }

    #region 常量

    public const uint MAGIC = 0x4758564Eu;

    public const int FORMAT_VERSION = 3;

    private const int TILE_ENTRY_BYTES = sizeof(long) + sizeof(long) + sizeof(int) + sizeof(int);

    #endregion
}
