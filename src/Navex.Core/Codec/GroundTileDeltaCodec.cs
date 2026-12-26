using Navex.Core.Build.Ground;
using Navex.Core.Data;
using ZstdSharp;

namespace Navex.Core.Codec;

public static class GroundTileDeltaCodec
{
    public static void Write
    (
        BinaryWriter                   writer,
        IReadOnlyList<GroundBuiltTile> tiles
    )
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(tiles);
        GroundTileCodec.EnsureLittleEndian();

        var entries     = new GroundTileDeltaEntry[tiles.Count];
        var concurrency = Math.Clamp(Environment.ProcessorCount, 1, 8);

        if (tiles.Count > 0)
        {
            Parallel.For
            (
                0,
                tiles.Count,
                new ParallelOptions
                {
                    MaxDegreeOfParallelism = concurrency
                },
                () => new Compressor(GroundTileCodec.ZSTD_COMPRESSION_LEVEL),
                (i, _, compressor) =>
                {
                    var tile = tiles[i];

                    if (tile.MeshData == null)
                        entries[i] = new(tile.TileX, tile.TileZ, tile.Hash, tile.DropDownLinks, tile.UpwardJumpLinks, [], 0);
                    else
                    {
                        var compressed = GroundTileCodec.CompressTile(compressor, tile.MeshData, out var rawSize);
                        entries[i] = new(tile.TileX, tile.TileZ, tile.Hash, tile.DropDownLinks, tile.UpwardJumpLinks, compressed, rawSize);
                    }

                    return compressor;
                },
                compressor => compressor.Dispose()
            );
        }

        writer.Write(MAGIC);
        writer.Write(FORMAT_VERSION);
        writer.Write(entries.Length);

        foreach (var entry in entries)
        {
            writer.Write(entry.TileX);
            writer.Write(entry.TileZ);
            entry.Hash.Write(writer);
            writer.Write(entry.DropDownLinks);
            writer.Write(entry.UpwardJumpLinks);
            writer.Write(entry.CompressedData.Length);
            writer.Write(entry.UncompressedBytes);

            if (entry.CompressedData.Length > 0)
                writer.BaseStream.Write(entry.CompressedData, 0, entry.CompressedData.Length);
        }
    }

    public static IReadOnlyList<GroundTileDeltaEntry> Read
    (
        BinaryReader reader
    )
    {
        ArgumentNullException.ThrowIfNull(reader);
        GroundTileCodec.EnsureLittleEndian();

        var magic   = reader.ReadUInt32();
        var version = reader.ReadInt32();

        if (magic   != MAGIC ||
            version != FORMAT_VERSION)
            throw new InvalidDataException($"瓦片增量包头部无效: magic=0x{magic:X8}, version={version}");

        var count = reader.ReadInt32();

        if (count < 0)
            throw new InvalidDataException($"瓦片增量包条目数量无效: {count}");

        var entries = new GroundTileDeltaEntry[count];

        for (var i = 0; i < count; ++i)
        {
            var tileX             = reader.ReadInt32();
            var tileZ             = reader.ReadInt32();
            var hash              = ContentHash.Read(reader);
            var dropDownLinks     = reader.ReadInt32();
            var upwardJumpLinks   = reader.ReadInt32();
            var compressedBytes   = reader.ReadInt32();
            var uncompressedBytes = reader.ReadInt32();

            if (compressedBytes   < 0 ||
                uncompressedBytes < 0)
                throw new InvalidDataException($"瓦片增量包字节长度无效: compressed={compressedBytes}, raw={uncompressedBytes}");

            byte[] data;

            if (compressedBytes == 0)
                data = [];
            else
            {
                data = GC.AllocateUninitializedArray<byte>(compressedBytes);
                reader.BaseStream.ReadExactly(data);
            }

            entries[i] = new(tileX, tileZ, hash, dropDownLinks, upwardJumpLinks, data, uncompressedBytes);
        }

        return entries;
    }

    #region 常量

    public const uint MAGIC = 0x4C445856u;

    public const int FORMAT_VERSION = 2;

    #endregion
}
