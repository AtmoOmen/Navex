using System.Buffers;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using DotRecast.Detour;
using Microsoft.Win32.SafeHandles;
using Navex.Core.Build.Ground;
using Navex.Core.Data;
using ZstdSharp;

namespace Navex.Core.Codec;

public sealed class GroundTilePackStore
(
    string cacheDirectory
)
{
    private readonly ConcurrentDictionary<string, Lock> shardLocks = new(StringComparer.Ordinal);

    public string CacheDirectory { get; } = cacheDirectory;

    public string GetPackPath
    (
        string shardKey
    ) =>
        Path.Combine(CacheDirectory, shardKey + PACK_EXTENSION);

    public string GetIndexPath
    (
        string shardKey
    ) =>
        Path.Combine(CacheDirectory, shardKey + INDEX_EXTENSION);

    public string GetManifestPath
    (
        string cacheKey
    ) =>
        Path.Combine(CacheDirectory, cacheKey + MANIFEST_EXTENSION);

    public static GroundZoneManifest? TryReadManifest
    (
        string manifestPath
    )
    {
        GroundTileCodec.EnsureLittleEndian();

        if (!File.Exists(manifestPath))
            return null;

        try
        {
            using var stream = new FileStream(manifestPath, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.SequentialScan);
            using var reader = new BinaryReader(stream, Encoding.UTF8, true);

            if (stream.Length < sizeof(uint) + sizeof(int))
                return null;

            var magic         = reader.ReadUInt32();
            var formatVersion = reader.ReadInt32();

            if (magic         != MANIFEST_MAGIC ||
                formatVersion != MANIFEST_FORMAT_VERSION)
                return null;

            var cacheKey             = reader.ReadString();
            var shardKey             = reader.ReadString();
            var customizationVersion = reader.ReadInt32();
            var buildSignature       = reader.ReadString();
            var tileCount            = reader.ReadInt32();

            if (tileCount < 0)
                return null;

            var tiles = new GroundZoneTileRef[tileCount];

            for (var i = 0; i < tileCount; ++i)
            {
                var tileX = reader.ReadInt32();
                var tileZ = reader.ReadInt32();
                var hash  = GroundTileHash.Read(reader);
                tiles[i] = new(tileX, tileZ, hash);
            }

            var diveLayer = GroundTileCodec.ReadDiveLayer(reader);
            return new(cacheKey, shardKey, formatVersion, customizationVersion, buildSignature, tiles, diveLayer);
        }
        catch
        {
            // ignored
            return null;
        }
    }

    public static GroundZoneManifest? TryReadManifest
    (
        string manifestPath,
        int    expectedCustomizationVersion,
        string expectedBuildSignature
    )
    {
        var manifest = TryReadManifest(manifestPath);

        if (manifest == null)
            return null;

        return manifest.CustomizationVersion == expectedCustomizationVersion &&
               string.Equals(manifest.BuildSignature, expectedBuildSignature, StringComparison.Ordinal) ?
                   manifest :
                   null;
    }

    public static void WriteManifest
    (
        string             manifestPath,
        GroundZoneManifest manifest
    )
    {
        ArgumentNullException.ThrowIfNull(manifest);
        GroundTileCodec.EnsureLittleEndian();

        var directory = Path.GetDirectoryName(manifestPath);

        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);

        var tempPath = CreateTempPath(manifestPath);

        try
        {
            using (var stream = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, FileOptions.SequentialScan))
            using (var writer = new BinaryWriter(stream, Encoding.UTF8, true))
            {
                writer.Write(MANIFEST_MAGIC);
                writer.Write(MANIFEST_FORMAT_VERSION);
                writer.Write(manifest.CacheKey);
                writer.Write(manifest.ShardKey);
                writer.Write(manifest.CustomizationVersion);
                writer.Write(manifest.BuildSignature);
                writer.Write(manifest.Tiles.Count);

                foreach (var tile in manifest.Tiles)
                {
                    writer.Write(tile.TileX);
                    writer.Write(tile.TileZ);
                    tile.Hash.Write(writer);
                }

                GroundTileCodec.WriteDiveLayer(writer, manifest.DiveLayer);
                writer.Flush();
                stream.Flush();
            }

            File.Move(tempPath, manifestPath, true);
        }
        finally
        {
            TryDelete(tempPath);
        }
    }

    public Dictionary<GroundTileHash, GroundTilePackEntry> ReadIndex
    (
        string shardKey
    )
    {
        var shardLock = GetShardLock(shardKey);

        lock (shardLock)
            return ReadIndexUnsafe(shardKey);
    }

    public void AppendTiles
    (
        string                              shardKey,
        IReadOnlyList<GroundTileDeltaEntry> entries
    )
    {
        ArgumentNullException.ThrowIfNull(entries);
        GroundTileCodec.EnsureLittleEndian();

        if (entries.Count == 0)
            return;

        Directory.CreateDirectory(CacheDirectory);
        var shardLock = GetShardLock(shardKey);

        lock (shardLock)
        {
            var index      = ReadIndexUnsafe(shardKey);
            var packPath   = GetPackPath(shardKey);
            var newEntries = new List<GroundTileDeltaEntry>(entries.Count);
            var seen       = new HashSet<GroundTileHash>();

            foreach (var entry in entries)
            {
                if (index.ContainsKey(entry.Hash) ||
                    !seen.Add(entry.Hash))
                    continue;

                newEntries.Add(entry);
            }

            if (newEntries.Count == 0)
                return;

            var hasPayload = false;

            foreach (var entry in newEntries)
            {
                if (entry.CompressedData.Length > 0)
                {
                    hasPayload = true;
                    break;
                }
            }

            if (hasPayload)
            {
                using var packStream = new FileStream(packPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read, 1 << 20);
                EnsurePackHeader(packStream, index);
                var offset = packStream.Seek(0, SeekOrigin.End);

                foreach (var entry in newEntries)
                {
                    if (entry.CompressedData.Length == 0)
                        index[entry.Hash] = new(entry.Hash, 0L, 0, 0, entry.DropDownLinks, entry.UpwardJumpLinks);
                    else
                    {
                        packStream.Write(entry.CompressedData, 0, entry.CompressedData.Length);
                        index[entry.Hash] = new
                            (entry.Hash, offset, entry.CompressedData.Length, entry.UncompressedBytes, entry.DropDownLinks, entry.UpwardJumpLinks);
                        offset += entry.CompressedData.Length;
                    }
                }

                packStream.Flush();
            }
            else
            {
                foreach (var entry in newEntries)
                    index[entry.Hash] = new(entry.Hash, 0L, 0, 0, entry.DropDownLinks, entry.UpwardJumpLinks);
            }

            WriteIndexUnsafe(shardKey, index);
        }
    }

    public NavCodecReadResult<GroundNavData>? TryLoadGround
    (
        string            manifestPath,
        int               expectedCustomizationVersion,
        string            expectedBuildSignature,
        CancellationToken cancel = default
    )
    {
        GroundTileCodec.EnsureLittleEndian();
        var startTimestamp = Stopwatch.GetTimestamp();

        var manifest = TryReadManifest(manifestPath, expectedCustomizationVersion, expectedBuildSignature);

        if (manifest == null)
            return null;

        var index           = ReadIndex(manifest.ShardKey);
        var entries         = new GroundTilePackEntry[manifest.Tiles.Count];
        var compressedTotal = 0L;
        var rawTotal        = 0L;
        var totalDropDown   = 0;
        var totalUpwardJump = 0;
        var nonEmptyIndices = new List<int>(manifest.Tiles.Count);

        for (var i = 0; i < manifest.Tiles.Count; ++i)
        {
            var tileRef = manifest.Tiles[i];

            if (!index.TryGetValue(tileRef.Hash, out var entry))
                return null;

            entries[i]      =  entry;
            totalDropDown   += entry.DropDownLinks;
            totalUpwardJump += entry.UpwardJumpLinks;

            if (entry.CompressedBytes > 0)
            {
                compressedTotal += entry.CompressedBytes;
                rawTotal        += entry.UncompressedBytes;
                nonEmptyIndices.Add(i);
            }
        }

        var spec    = GroundTileGridSpec.Create();
        var navMesh = new DtNavMesh();
        navMesh.Init(spec.CreateNavMeshParams(), GroundTileGridSpec.POLY_MAX_VERTS);

        if (nonEmptyIndices.Count > 0)
        {
            var packPath = GetPackPath(manifest.ShardKey);

            if (!File.Exists(packPath))
                return null;

            using var handle = File.OpenHandle(packPath, FileMode.Open, FileAccess.Read, FileShare.Read, FileOptions.RandomAccess);

            if (!ValidatePackHeader(handle))
                return null;

            var packLength   = RandomAccess.GetLength(handle);
            var decodedTiles = DecodeTilesFromPack(handle, packLength, entries, nonEmptyIndices, cancel);

            foreach (var decodedTile in decodedTiles)
                navMesh.AddTile(decodedTile, 0, 0, out _);
        }

        var metadata = new NavDataMetadata(manifest.CacheKey, manifest.FormatVersion, manifest.CustomizationVersion, manifest.BuildSignature);
        var ground   = new GroundNavData(metadata, navMesh, totalDropDown, totalUpwardJump, manifest.DiveLayer);
        var duration = Stopwatch.GetElapsedTime(startTimestamp);
        return new(ground, compressedTotal, rawTotal, duration);
    }

    public void CompactOrDeleteShard
    (
        string                       shardKey,
        IReadOnlySet<GroundTileHash> liveHashes
    )
    {
        ArgumentNullException.ThrowIfNull(liveHashes);
        GroundTileCodec.EnsureLittleEndian();

        var shardLock = GetShardLock(shardKey);

        lock (shardLock)
        {
            var packPath  = GetPackPath(shardKey);
            var indexPath = GetIndexPath(shardKey);

            if (liveHashes.Count == 0)
            {
                TryDelete(packPath);
                TryDelete(indexPath);
                return;
            }

            var index = ReadIndexUnsafe(shardKey);

            if (index.Count == 0)
            {
                TryDelete(packPath);
                TryDelete(indexPath);
                return;
            }

            var liveBytes     = 0L;
            var deadBytes     = 0L;
            var hasDeadEntry  = false;
            var liveEntries   = new List<GroundTilePackEntry>(liveHashes.Count);
            var hasLiveChunks = false;

            foreach (var entry in index.Values)
            {
                if (liveHashes.Contains(entry.Hash))
                {
                    liveEntries.Add(entry);
                    liveBytes += entry.CompressedBytes;

                    if (entry.CompressedBytes > 0)
                        hasLiveChunks = true;
                }
                else
                {
                    hasDeadEntry =  true;
                    deadBytes    += entry.CompressedBytes;
                }
            }

            if (!hasDeadEntry)
                return;

            var totalBytes = liveBytes + deadBytes;

            if (totalBytes                     > 0 &&
                (double)deadBytes / totalBytes <= COMPACT_DEAD_RATIO)
                return;

            var newIndex = new Dictionary<GroundTileHash, GroundTilePackEntry>(liveEntries.Count);

            if (!hasLiveChunks)
            {
                foreach (var entry in liveEntries)
                    newIndex[entry.Hash] = entry;

                TryDelete(packPath);
                WriteIndexUnsafe(shardKey, newIndex);
                return;
            }

            if (!File.Exists(packPath))
                return;

            var tempPackPath = CreateTempPath(packPath);

            try
            {
                using (var oldPack = new FileStream(packPath, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, FileOptions.SequentialScan))
                using (var newPack = new FileStream(tempPackPath, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20, FileOptions.SequentialScan))
                {
                    WritePackHeader(newPack);
                    var writeOffset = (long)PACK_HEADER_BYTES;
                    liveEntries.Sort((lhs, rhs) => lhs.Offset.CompareTo(rhs.Offset));

                    foreach (var entry in liveEntries)
                    {
                        if (entry.CompressedBytes == 0)
                        {
                            newIndex[entry.Hash] = entry;
                            continue;
                        }

                        var copyBuffer = ArrayPool<byte>.Shared.Rent(entry.CompressedBytes);

                        try
                        {
                            oldPack.Position = entry.Offset;
                            var span = copyBuffer.AsSpan(0, entry.CompressedBytes);
                            oldPack.ReadExactly(span);
                            newPack.Write(span);
                            newIndex[entry.Hash] = entry with
                            {
                                Offset = writeOffset
                            };
                            writeOffset += entry.CompressedBytes;
                        }
                        finally
                        {
                            ArrayPool<byte>.Shared.Return(copyBuffer);
                        }
                    }

                    newPack.Flush();
                }

                File.Move(tempPackPath, packPath, true);
                WriteIndexUnsafe(shardKey, newIndex);
            }
            finally
            {
                TryDelete(tempPackPath);
            }
        }
    }

    private Lock GetShardLock
    (
        string shardKey
    ) =>
        shardLocks.GetOrAdd(shardKey, static _ => new());

    private Dictionary<GroundTileHash, GroundTilePackEntry> ReadIndexUnsafe
    (
        string shardKey
    )
    {
        var indexPath = GetIndexPath(shardKey);
        var result    = new Dictionary<GroundTileHash, GroundTilePackEntry>();

        if (!File.Exists(indexPath))
            return result;

        try
        {
            using var stream = new FileStream(indexPath, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.SequentialScan);
            using var reader = new BinaryReader(stream, Encoding.UTF8, true);

            if (stream.Length < sizeof(uint) + sizeof(int) + sizeof(int))
                return result;

            var magic   = reader.ReadUInt32();
            var version = reader.ReadInt32();

            if (magic   != INDEX_MAGIC ||
                version != INDEX_FORMAT_VERSION)
                return result;

            var count = reader.ReadInt32();

            if (count < 0)
                return result;

            result.EnsureCapacity(count);

            for (var i = 0; i < count; ++i)
            {
                var hash              = GroundTileHash.Read(reader);
                var offset            = reader.ReadInt64();
                var compressedBytes   = reader.ReadInt32();
                var uncompressedBytes = reader.ReadInt32();
                var dropDownLinks     = reader.ReadInt32();
                var upwardJumpLinks   = reader.ReadInt32();
                result[hash] = new(hash, offset, compressedBytes, uncompressedBytes, dropDownLinks, upwardJumpLinks);
            }
        }
        catch
        {
            // ignored
            result.Clear();
        }

        return result;
    }

    private void WriteIndexUnsafe
    (
        string                                          shardKey,
        Dictionary<GroundTileHash, GroundTilePackEntry> index
    )
    {
        var indexPath = GetIndexPath(shardKey);
        var tempPath  = CreateTempPath(indexPath);

        try
        {
            using (var stream = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, FileOptions.SequentialScan))
            using (var writer = new BinaryWriter(stream, Encoding.UTF8, true))
            {
                writer.Write(INDEX_MAGIC);
                writer.Write(INDEX_FORMAT_VERSION);
                writer.Write(index.Count);

                foreach (var entry in index.Values)
                {
                    entry.Hash.Write(writer);
                    writer.Write(entry.Offset);
                    writer.Write(entry.CompressedBytes);
                    writer.Write(entry.UncompressedBytes);
                    writer.Write(entry.DropDownLinks);
                    writer.Write(entry.UpwardJumpLinks);
                }

                writer.Flush();
                stream.Flush();
            }

            File.Move(tempPath, indexPath, true);
        }
        finally
        {
            TryDelete(tempPath);
        }
    }

    private static void EnsurePackHeader
    (
        FileStream                                      packStream,
        Dictionary<GroundTileHash, GroundTilePackEntry> index
    )
    {
        if (packStream.Length >= PACK_HEADER_BYTES)
        {
            packStream.Position = 0;
            using var reader  = new BinaryReader(packStream, Encoding.UTF8, true);
            var       magic   = reader.ReadUInt32();
            var       version = reader.ReadInt32();

            if (magic   == PACK_MAGIC &&
                version == PACK_FORMAT_VERSION)
                return;
        }

        packStream.SetLength(0);
        packStream.Position = 0;
        WritePackHeader(packStream);
        index.Clear();
    }

    private static void WritePackHeader
    (
        Stream stream
    )
    {
        using var writer = new BinaryWriter(stream, Encoding.UTF8, true);
        writer.Write(PACK_MAGIC);
        writer.Write(PACK_FORMAT_VERSION);
        writer.Flush();
    }

    private static bool ValidatePackHeader
    (
        SafeFileHandle handle
    )
    {
        if (RandomAccess.GetLength(handle) < PACK_HEADER_BYTES)
            return false;

        Span<byte> header = stackalloc byte[PACK_HEADER_BYTES];
        ReadExactlyRandomAccess(handle, header, 0L);

        var magic   = BitConverter.ToUInt32(header[..sizeof(uint)]);
        var version = BitConverter.ToInt32(header.Slice(sizeof(uint), sizeof(int)));
        return magic == PACK_MAGIC && version == PACK_FORMAT_VERSION;
    }

    private static DtMeshData[] DecodeTilesFromPack
    (
        SafeFileHandle        handle,
        long                  packLength,
        GroundTilePackEntry[] entries,
        List<int>             nonEmptyIndices,
        CancellationToken     cancel
    )
    {
        var decodedTiles = new DtMeshData[nonEmptyIndices.Count];
        var concurrency  = Math.Clamp(Environment.ProcessorCount / 2, 1, 4);

        Parallel.For
        (
            0,
            nonEmptyIndices.Count,
            new ParallelOptions
            {
                MaxDegreeOfParallelism = concurrency,
                CancellationToken      = cancel
            },
            () => new Decompressor(),
            (pos, _, decompressor) =>
            {
                var entry = entries[nonEmptyIndices[pos]];

                if (entry.Offset                         < PACK_HEADER_BYTES ||
                    entry.Offset + entry.CompressedBytes > packLength)
                    throw new InvalidDataException($"瓦片包偏移越界: offset={entry.Offset}, length={entry.CompressedBytes}, packSize={packLength}");

                var compressedPool = ArrayPool<byte>.Shared.Rent(entry.CompressedBytes);

                try
                {
                    var buffer = compressedPool.AsSpan(0, entry.CompressedBytes);
                    ReadExactlyRandomAccess(handle, buffer, entry.Offset);
                    decodedTiles[pos] = GroundTileCodec.DecompressTile(decompressor, buffer, entry.UncompressedBytes);
                }
                finally
                {
                    ArrayPool<byte>.Shared.Return(compressedPool);
                }

                return decompressor;
            },
            decompressor => decompressor.Dispose()
        );

        return decodedTiles;
    }

    private static void ReadExactlyRandomAccess
    (
        SafeFileHandle handle,
        Span<byte>     destination,
        long           offset
    )
    {
        var totalRead = 0;

        while (totalRead < destination.Length)
        {
            var read = RandomAccess.Read(handle, destination[totalRead..], offset + totalRead);

            if (read == 0)
                throw new EndOfStreamException($"读取瓦片包提前结束: offset={offset + totalRead}, remaining={destination.Length - totalRead}");

            totalRead += read;
        }
    }

    private static string CreateTempPath
    (
        string targetPath
    ) =>
        $"{targetPath}.{Environment.ProcessId}.{Environment.CurrentManagedThreadId}.{Guid.NewGuid():N}.tmp";

    private static void TryDelete
    (
        string path
    )
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch
        {
            // ignored
        }
    }

    #region 常量

    public const string PACK_EXTENSION = ".tiles.pack";

    public const string INDEX_EXTENSION = ".tiles.idx";

    public const string MANIFEST_EXTENSION = ".gmanifest";

    public const uint PACK_MAGIC = 0x4B505856u;

    public const int PACK_FORMAT_VERSION = 1;

    public const uint INDEX_MAGIC = 0x58495856u;

    public const int INDEX_FORMAT_VERSION = 1;

    public const uint MANIFEST_MAGIC = 0x4D475856u;

    public const int MANIFEST_FORMAT_VERSION = 1;

    private const int PACK_HEADER_BYTES = sizeof(uint) + sizeof(int);

    private const double COMPACT_DEAD_RATIO = 0.30d;

    #endregion
}
