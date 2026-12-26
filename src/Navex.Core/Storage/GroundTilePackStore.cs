using System.Buffers;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using DotRecast.Detour;
using Microsoft.Win32.SafeHandles;
using Navex.Core.Build.Ground;
using Navex.Core.Codec;
using Navex.Core.Data;
using ZstdSharp;

namespace Navex.Core.Storage;

public sealed class GroundTilePackStore
(
    string cacheDirectory
) : IDisposable
{
    private sealed record CachedShardIndex
    (
        Dictionary<ContentHash, GroundTilePackEntry> Entries,
        DateTime                                     LastWriteTimeUtc,
        long                                         Length
    );

    private readonly record struct TileReadItem
    (
        int                 ResultIndex,
        GroundTilePackEntry Entry
    );

    private readonly record struct ReadBatch
    (
        long StartOffset,
        int  TotalBytes,
        int  StartItem,
        int  ItemCount
    );

    private readonly ConcurrentDictionary<string, ReaderWriterLockSlim> shardLocks = new(StringComparer.Ordinal);

    private readonly ConcurrentDictionary<string, CachedShardIndex> indexCache = new(StringComparer.Ordinal);

    public string CacheDirectory { get; } = cacheDirectory;

    public void Dispose()
    {
        foreach (var shardLock in shardLocks.Values)
            shardLock.Dispose();

        shardLocks.Clear();
        indexCache.Clear();
    }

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
            var sceneVersion         = reader.ReadInt32();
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
                var hash  = ContentHash.Read(reader);
                tiles[i] = new(tileX, tileZ, hash);
            }

            var diveLayer = GroundTileCodec.ReadDiveLayer(reader);
            return new(cacheKey, shardKey, formatVersion, sceneVersion, customizationVersion, buildSignature, tiles, diveLayer);
        }
        catch (Exception ex) when (ex is FileNotFoundException or EndOfStreamException or InvalidDataException)
        {
            return null;
        }
    }

    public static GroundZoneManifest? TryReadManifest
    (
        string manifestPath,
        int    expectedSceneVersion,
        int    expectedCustomizationVersion,
        string expectedBuildSignature
    )
    {
        var manifest = TryReadManifest(manifestPath);

        if (manifest == null)
            return null;

        return manifest.SceneVersion         == expectedSceneVersion         &&
               manifest.CustomizationVersion == expectedCustomizationVersion &&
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
                writer.Write(manifest.SceneVersion);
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

    public Dictionary<ContentHash, GroundTilePackEntry> ReadIndex
    (
        string shardKey
    )
    {
        var shardLock = GetShardLock(shardKey);
        shardLock.EnterReadLock();

        try
        {
            return new(ReadIndexUnsafe(shardKey));
        }
        finally
        {
            shardLock.ExitReadLock();
        }
    }

    public void AppendTiles
    (
        string                              shardKey,
        IReadOnlyList<GroundTileDeltaEntry> entries,
        bool                                overwriteExisting = false
    )
    {
        ArgumentNullException.ThrowIfNull(entries);
        GroundTileCodec.EnsureLittleEndian();

        if (entries.Count == 0)
            return;

        Directory.CreateDirectory(CacheDirectory);
        var shardLock = GetShardLock(shardKey);
        shardLock.EnterWriteLock();

        try
        {
            var index        = new Dictionary<ContentHash, GroundTilePackEntry>(ReadIndexUnsafe(shardKey));
            var packPath     = GetPackPath(shardKey);
            var latestByHash = new Dictionary<ContentHash, GroundTileDeltaEntry>(entries.Count);
            var hasPayload   = false;

            foreach (var entry in entries)
            {
                latestByHash[entry.Hash] = entry;

                if (entry.CompressedData.Length > 0)
                    hasPayload = true;
            }

            FileStream? packStream = null;
            var         resetPack  = false;

            try
            {
                if (hasPayload)
                {
                    packStream = new(packPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read, 1 << 20);
                    resetPack  = EnsurePackHeader(packStream, index);
                }

                var entriesToWrite = new List<GroundTileDeltaEntry>(latestByHash.Count);

                foreach (var entry in latestByHash.Values)
                {
                    if (!overwriteExisting &&
                        index.ContainsKey(entry.Hash))
                        continue;

                    entriesToWrite.Add(entry);
                }

                if (entriesToWrite.Count == 0 &&
                    !resetPack)
                    return;

                if (packStream != null)
                {
                    var offset = packStream.Seek(0, SeekOrigin.End);

                    foreach (var entry in entriesToWrite)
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
                    foreach (var entry in entriesToWrite)
                        index[entry.Hash] = new(entry.Hash, 0L, 0, 0, entry.DropDownLinks, entry.UpwardJumpLinks);
                }

                WriteIndexUnsafe(shardKey, index);
            }
            finally
            {
                packStream?.Dispose();
            }
        }
        finally
        {
            shardLock.ExitWriteLock();
        }
    }

    public NavCodecReadResult<GroundNavData>? TryLoadGround
    (
        string            manifestPath,
        int               expectedSceneVersion,
        int               expectedCustomizationVersion,
        string            expectedBuildSignature,
        CancellationToken cancel = default
    )
    {
        GroundTileCodec.EnsureLittleEndian();
        var startTimestamp = Stopwatch.GetTimestamp();

        var manifest = TryReadManifest(manifestPath, expectedSceneVersion, expectedCustomizationVersion, expectedBuildSignature);

        if (manifest == null)
            return null;

        var shardLock = GetShardLock(manifest.ShardKey);
        shardLock.EnterReadLock();

        try
        {
            var index           = ReadIndexUnsafe(manifest.ShardKey);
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

                navMesh.AddTilesBatch(decodedTiles, 0, GetLoadParallelism(), cancel);
            }

            var metadata = new NavDataMetadata
                (manifest.CacheKey, manifest.FormatVersion, manifest.SceneVersion, manifest.CustomizationVersion, manifest.BuildSignature);
            var ground   = new GroundNavData(metadata, navMesh, totalDropDown, totalUpwardJump, manifest.DiveLayer);
            var duration = Stopwatch.GetElapsedTime(startTimestamp);
            return new(ground, compressedTotal, rawTotal, duration);
        }
        finally
        {
            shardLock.ExitReadLock();
        }
    }

    public Dictionary<int, GroundBuiltTile> TryReadCachedTiles
    (
        string                          shardKey,
        IReadOnlyList<GroundTileBucket> buckets,
        CancellationToken               cancel = default
    )
    {
        ArgumentNullException.ThrowIfNull(buckets);
        GroundTileCodec.EnsureLittleEndian();

        var result = new Dictionary<int, GroundBuiltTile>();

        if (buckets.Count == 0)
            return result;

        var shardLock = GetShardLock(shardKey);
        shardLock.EnterReadLock();

        try
        {
            var index           = ReadIndexUnsafe(shardKey);
            var nonEmptyBuckets = new List<GroundTileBucket>(buckets.Count);
            var nonEmptyEntries = new List<GroundTilePackEntry>(buckets.Count);

            foreach (var bucket in buckets)
            {
                if (!index.TryGetValue(bucket.Hash, out var entry))
                    continue;

                if (entry.CompressedBytes == 0)
                {
                    result[bucket.TileIndex] = new(bucket.TileX, bucket.TileZ, bucket.Hash, null, entry.DropDownLinks, entry.UpwardJumpLinks);
                    continue;
                }

                nonEmptyBuckets.Add(bucket);
                nonEmptyEntries.Add(entry);
            }

            if (nonEmptyEntries.Count == 0)
                return result;

            var packPath = GetPackPath(shardKey);

            if (!File.Exists(packPath))
                return result;

            using var handle = File.OpenHandle(packPath, FileMode.Open, FileAccess.Read, FileShare.Read, FileOptions.RandomAccess);

            if (!ValidatePackHeader(handle))
                return result;

            var packLength      = RandomAccess.GetLength(handle);
            var entryArray      = nonEmptyEntries.ToArray();
            var nonEmptyIndices = new List<int>(entryArray.Length);

            for (var i = 0; i < entryArray.Length; ++i)
                nonEmptyIndices.Add(i);

            var decodedTiles = DecodeTilesFromPack(handle, packLength, entryArray, nonEmptyIndices, cancel);

            for (var i = 0; i < nonEmptyBuckets.Count; ++i)
            {
                var bucket = nonEmptyBuckets[i];
                var entry  = entryArray[i];
                result[bucket.TileIndex] = new(bucket.TileX, bucket.TileZ, bucket.Hash, decodedTiles[i], entry.DropDownLinks, entry.UpwardJumpLinks);
            }

            return result;
        }
        finally
        {
            shardLock.ExitReadLock();
        }
    }

    public void CompactOrDeleteShard
    (
        string                    shardKey,
        IReadOnlySet<ContentHash> liveHashes
    )
    {
        ArgumentNullException.ThrowIfNull(liveHashes);
        GroundTileCodec.EnsureLittleEndian();

        var shardLock = GetShardLock(shardKey);
        shardLock.EnterWriteLock();

        try
        {
            var packPath  = GetPackPath(shardKey);
            var indexPath = GetIndexPath(shardKey);

            if (liveHashes.Count == 0)
            {
                TryDelete(packPath);
                TryDelete(indexPath);
                indexCache.TryRemove(shardKey, out _);
                return;
            }

            var index = ReadIndexUnsafe(shardKey);

            if (index.Count == 0)
            {
                TryDelete(packPath);
                TryDelete(indexPath);
                indexCache.TryRemove(shardKey, out _);
                return;
            }

            var liveBytes     = 0L;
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
                    hasDeadEntry = true;
            }

            var actualPackPayload = File.Exists(packPath) ?
                                        Math.Max(0L, new FileInfo(packPath).Length - PACK_HEADER_BYTES) :
                                        0L;
            var deadBytes = Math.Max(0L, actualPackPayload - liveBytes);

            if (!hasDeadEntry &&
                deadBytes == 0L)
                return;

            if (actualPackPayload                     > 0L &&
                (double)deadBytes / actualPackPayload <= COMPACT_DEAD_RATIO)
                return;

            var newIndex = new Dictionary<ContentHash, GroundTilePackEntry>(liveEntries.Count);

            if (!hasLiveChunks)
            {
                foreach (var entry in liveEntries)
                    newIndex[entry.Hash] = entry;

                TryDelete(packPath);
                WriteIndexUnsafe(shardKey, newIndex);
                return;
            }

            if (!File.Exists(packPath))
            {
                TryDelete(indexPath);
                indexCache.TryRemove(shardKey, out _);
                return;
            }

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
        finally
        {
            shardLock.ExitWriteLock();
        }
    }

    private ReaderWriterLockSlim GetShardLock
    (
        string shardKey
    ) =>
        shardLocks.GetOrAdd(shardKey, static _ => new(LockRecursionPolicy.NoRecursion));

    private Dictionary<ContentHash, GroundTilePackEntry> ReadIndexUnsafe
    (
        string shardKey
    )
    {
        var indexPath = GetIndexPath(shardKey);
        var info      = new FileInfo(indexPath);

        if (!info.Exists)
        {
            indexCache.TryRemove(shardKey, out _);
            return new();
        }

        var lastWriteTimeUtc = info.LastWriteTimeUtc;
        var length           = info.Length;

        if (indexCache.TryGetValue(shardKey, out var cached) &&
            cached.LastWriteTimeUtc == lastWriteTimeUtc      &&
            cached.Length           == length)
            return cached.Entries;

        var result = new Dictionary<ContentHash, GroundTilePackEntry>();

        try
        {
            using var stream = new FileStream(indexPath, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.SequentialScan);
            using var reader = new BinaryReader(stream, Encoding.UTF8, true);

            if (stream.Length < sizeof(uint) + sizeof(int) + sizeof(int))
            {
                indexCache.TryRemove(shardKey, out _);
                return result;
            }

            var magic   = reader.ReadUInt32();
            var version = reader.ReadInt32();

            if (magic   != INDEX_MAGIC ||
                version != INDEX_FORMAT_VERSION)
            {
                indexCache.TryRemove(shardKey, out _);
                return result;
            }

            var count = reader.ReadInt32();

            if (count < 0)
            {
                indexCache.TryRemove(shardKey, out _);
                return result;
            }

            result.EnsureCapacity(count);

            for (var i = 0; i < count; ++i)
            {
                var hash              = ContentHash.Read(reader);
                var offset            = reader.ReadInt64();
                var compressedBytes   = reader.ReadInt32();
                var uncompressedBytes = reader.ReadInt32();
                var dropDownLinks     = reader.ReadInt32();
                var upwardJumpLinks   = reader.ReadInt32();
                result[hash] = new(hash, offset, compressedBytes, uncompressedBytes, dropDownLinks, upwardJumpLinks);
            }

            indexCache[shardKey] = new(result, lastWriteTimeUtc, length);
            return result;
        }
        catch (Exception ex) when (ex is FileNotFoundException or EndOfStreamException or InvalidDataException)
        {
            indexCache.TryRemove(shardKey, out _);
            result.Clear();
            return result;
        }
    }

    private void WriteIndexUnsafe
    (
        string                                       shardKey,
        Dictionary<ContentHash, GroundTilePackEntry> index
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
            var info = new FileInfo(indexPath);

            if (info.Exists)
                indexCache[shardKey] = new(index, info.LastWriteTimeUtc, info.Length);
            else
                indexCache.TryRemove(shardKey, out _);
        }
        finally
        {
            TryDelete(tempPath);
        }
    }

    private static bool EnsurePackHeader
    (
        FileStream                                   packStream,
        Dictionary<ContentHash, GroundTilePackEntry> index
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
                return false;
        }

        packStream.SetLength(0);
        packStream.Position = 0;
        WritePackHeader(packStream);
        index.Clear();
        return true;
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
        var items = new TileReadItem[nonEmptyIndices.Count];

        for (var pos = 0; pos < nonEmptyIndices.Count; ++pos)
        {
            var entry = entries[nonEmptyIndices[pos]];

            if (entry.Offset          < PACK_HEADER_BYTES ||
                entry.CompressedBytes <= 0                ||
                entry.Offset          > packLength - entry.CompressedBytes)
                throw new InvalidDataException($"瓦片包偏移越界: offset={entry.Offset}, length={entry.CompressedBytes}, packSize={packLength}");

            items[pos] = new(pos, entry);
        }

        Array.Sort(items, static (lhs, rhs) => lhs.Entry.Offset.CompareTo(rhs.Entry.Offset));

        var batches = BuildReadBatches(items);
        var decoded = new DtMeshData[nonEmptyIndices.Count];
        var maxDeg  = GetLoadParallelism();

        Parallel.For
        (
            0,
            batches.Count,
            new ParallelOptions
            {
                MaxDegreeOfParallelism = maxDeg,
                CancellationToken      = cancel
            },
            () => new Decompressor(),
            (batchIndex, _, decompressor) =>
            {
                var batch          = batches[batchIndex];
                var compressedPool = ArrayPool<byte>.Shared.Rent(batch.TotalBytes);

                try
                {
                    var batchSpan = compressedPool.AsSpan(0, batch.TotalBytes);
                    ReadExactlyRandomAccess(handle, batchSpan, batch.StartOffset);

                    var endItem = batch.StartItem + batch.ItemCount;

                    for (var i = batch.StartItem; i < endItem; ++i)
                    {
                        var item        = items[i];
                        var localOffset = checked((int)(item.Entry.Offset - batch.StartOffset));
                        var slice       = batchSpan.Slice(localOffset, item.Entry.CompressedBytes);
                        decoded[item.ResultIndex] = GroundTileCodec.DecompressTile(decompressor, slice, item.Entry.UncompressedBytes);
                    }
                }
                finally
                {
                    ArrayPool<byte>.Shared.Return(compressedPool);
                }

                return decompressor;
            },
            decompressor => decompressor.Dispose()
        );

        return decoded;
    }

    private static List<ReadBatch> BuildReadBatches
    (
        TileReadItem[] sortedItems
    )
    {
        var batches = new List<ReadBatch>();

        if (sortedItems.Length == 0)
            return batches;

        var startItem   = 0;
        var startOffset = sortedItems[0].Entry.Offset;
        var endOffset   = startOffset + sortedItems[0].Entry.CompressedBytes;

        for (var i = 1; i < sortedItems.Length; ++i)
        {
            var entry    = sortedItems[i].Entry;
            var entryEnd = entry.Offset + entry.CompressedBytes;
            var gap      = entry.Offset - endOffset;
            var newSpan  = entryEnd     - startOffset;

            if (gap     <= MERGE_GAP_BYTES &&
                newSpan <= MAX_COALESCED_READ_BYTES)
                endOffset = Math.Max(endOffset, entryEnd);
            else
            {
                batches.Add(new(startOffset, checked((int)(endOffset - startOffset)), startItem, i - startItem));
                startItem   = i;
                startOffset = entry.Offset;
                endOffset   = entryEnd;
            }
        }

        batches.Add(new(startOffset, checked((int)(endOffset - startOffset)), startItem, sortedItems.Length - startItem));
        return batches;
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

    private static int GetLoadParallelism() =>
        Math.Clamp(Environment.ProcessorCount - 1, 1, 16);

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

    public const int PACK_FORMAT_VERSION = 2;

    public const uint INDEX_MAGIC = 0x58495856u;

    public const int INDEX_FORMAT_VERSION = 2;

    public const uint MANIFEST_MAGIC = 0x4D475856u;

    // 地面清单二进制格式变更时递增；旧清单文件无法解析，会重新生成清单
    public const int MANIFEST_FORMAT_VERSION = 4;

    private const int PACK_HEADER_BYTES = sizeof(uint) + sizeof(int);

    private const double COMPACT_DEAD_RATIO = 0.25d;

    private const int MERGE_GAP_BYTES = 4096;

    private const int MAX_COALESCED_READ_BYTES = 1 * 1024 * 1024;

    #endregion
}
