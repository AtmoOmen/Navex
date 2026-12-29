using System.Globalization;
using System.Text;
using Dalamud.Plugin.Services;
using Navex.Core.Build.Abstractions;
using Navex.Core.Build.Ground;
using Navex.Core.Codec;
using Navex.Core.Data;
using Navex.Core.Data.Ground;
using Navex.Core.Storage;
using Navex.Hosting;

namespace Navex.Runtime;

public sealed class NavCacheStore : IPluginLifecycle, IDisposable
{
    private readonly record struct EvictionCandidate
    (
        FileInfo File,
        DateTime LastAccessUtc,
        string?  ShardKey,
        long     DirectBytes
    );

    private readonly PluginConfigStore configStore;

    private readonly IFlightNavCodec flightCodec;

    private readonly GroundTilePackStore packStore;

    private readonly IPluginLog log;

    private readonly Lock maintenanceLock = new();

    private int maintenanceRunning;

    private int maintenancePending;

    private volatile bool isStopped;

    public DirectoryInfo CacheDirectory { get; }

    public NavCacheStore
    (
        PluginPaths       paths,
        PluginConfigStore configStore,
        IFlightNavCodec   flightCodec,
        IPluginLog        log
    )
    {
        this.configStore = configStore;
        this.flightCodec = flightCodec;
        this.log         = log;
        CacheDirectory   = paths.MeshCacheDirectory;
        CacheDirectory.Create();
        packStore = new(CacheDirectory.FullName);
    }

    public void Start()
    {
        isStopped = false;
        ScheduleMaintenance();
    }

    public void Stop() =>
        isStopped = true;

    public void Dispose()
    {
        isStopped = true;
        packStore.Dispose();
    }

    public NavCacheSummary GetSummary()
    {
        try
        {
            if (!CacheDirectory.Exists)
                return new(0, 0L);

            var count = 0;
            var bytes = 0L;

            foreach (var file in CacheDirectory.EnumerateFiles())
            {
                var name = file.Name;

                if (IsCacheEntryFile(name))
                {
                    count++;
                    bytes += file.Length;
                }
                else if (IsCacheDataFile(name))
                    bytes += file.Length;
            }

            return new(count, bytes);
        }
        catch
        {
            // ignored
        }

        return new(0, 0L);
    }

    public int RemoveAll()
    {
        lock (maintenanceLock)
        {
            var removed = 0;

            try
            {
                if (!CacheDirectory.Exists)
                    return 0;

                foreach (var file in CacheDirectory.EnumerateFiles())
                {
                    var name    = file.Name;
                    var isEntry = IsCacheEntryFile(name);

                    if (!isEntry &&
                        !IsCacheDataFile(name))
                        continue;

                    TryDelete(file.FullName);
                    TryDelete(file.FullName + ACCESS_SUFFIX);

                    if (isEntry)
                        removed++;
                }
            }
            catch (Exception ex)
            {
                log.Warning($"[NavCacheStore] 清理全部缓存失败: {ex.Message}");
            }

            return removed;
        }
    }

    public FileInfo GetFlightCacheFile
    (
        string cacheKey
    ) =>
        new(Path.Combine(CacheDirectory.FullName, cacheKey + FLIGHT_EXTENSION));

    public NavCodecReadResult<GroundNavData>? TryReadGround
    (
        string            cacheKey,
        int               expectedSceneVersion,
        int               expectedCustomizationVersion,
        string            expectedBuildSignature,
        CancellationToken cancel = default
    )
    {
        var manifestPath = packStore.GetManifestPath(cacheKey);

        if (!File.Exists(manifestPath))
            return null;

        try
        {
            var result = packStore.TryLoadGround(manifestPath, expectedSceneVersion, expectedCustomizationVersion, expectedBuildSignature, cancel);

            if (result != null)
                ScheduleRecordAccess(new(manifestPath));

            return result;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            log.Warning($"[NavCacheStore] 读取地面缓存失败: {manifestPath}，原因: {ex.Message}");
            return null;
        }
    }

    public Dictionary<int, GroundBuiltTile> TryReadCachedGroundTiles
    (
        string                          shardKey,
        IReadOnlyList<GroundTileBucket> buckets,
        CancellationToken               cancel = default
    )
    {
        try
        {
            return packStore.TryReadCachedTiles(shardKey, buckets, cancel);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            log.Warning($"[NavCacheStore] 读取分片缓存瓦片失败: {shardKey}，原因: {ex.Message}");
            return [];
        }
    }

    public List<GroundTileBucket> FindMissingTiles
    (
        string                          shardKey,
        IReadOnlyList<GroundTileBucket> tiles
    )
    {
        var index   = packStore.ReadIndex(shardKey);
        var missing = new List<GroundTileBucket>();

        foreach (var tile in tiles)
        {
            if (!index.ContainsKey(tile.Hash))
                missing.Add(tile);
        }

        return missing;
    }

    public void SaveGroundManifest
    (
        string                          cacheKey,
        string                          shardKey,
        GroundBuildOptions              options,
        IReadOnlyList<GroundTileBucket> tiles,
        DiveLayerData                   diveLayer
    )
    {
        lock (maintenanceLock)
        {
            SaveGroundManifestCore(cacheKey, shardKey, options, tiles, diveLayer);
        }
    }

    public void CommitGroundDelta
    (
        string                          shardKey,
        string                          cacheKey,
        GroundBuildOptions              options,
        IReadOnlyList<GroundTileBucket> tiles,
        DiveLayerData                   diveLayer,
        FileInfo                        deltaFile,
        bool                            overwriteExisting = false
    )
    {
        try
        {
            IReadOnlyList<GroundTileDeltaEntry> entries;

            using (var stream = new FileStream(deltaFile.FullName, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, FileOptions.SequentialScan))
            using (var reader = new BinaryReader(stream, Encoding.UTF8, true))
                entries = GroundTileDeltaCodec.Read(reader);

            lock (maintenanceLock)
            {
                packStore.AppendTiles(shardKey, entries, overwriteExisting);
                SaveGroundManifestCore(cacheKey, shardKey, options, tiles, diveLayer);
            }

            ScheduleMaintenance();
        }
        finally
        {
            TryDelete(deltaFile.FullName);
        }
    }

    private void SaveGroundManifestCore
    (
        string                          cacheKey,
        string                          shardKey,
        GroundBuildOptions              options,
        IReadOnlyList<GroundTileBucket> tiles,
        DiveLayerData                   diveLayer
    )
    {
        var tileRefs = new GroundZoneTileRef[tiles.Count];

        for (var i = 0; i < tiles.Count; ++i)
        {
            var tile = tiles[i];
            tileRefs[i] = new(tile.TileX, tile.TileZ, tile.Hash);
        }

        var manifest = new GroundZoneManifest
        (
            cacheKey,
            shardKey,
            GroundTilePackStore.MANIFEST_FORMAT_VERSION,
            options.SceneVersion,
            options.CustomizationVersion,
            options.ComputeBuildSignature(),
            tileRefs,
            diveLayer
        );

        var manifestPath = packStore.GetManifestPath(cacheKey);
        GroundTilePackStore.WriteManifest(manifestPath, manifest);
        RecordAccessCore(manifestPath);
    }

    public bool IsFlightCacheValid
    (
        FileInfo file,
        int      expectedSceneVersion,
        int      expectedCustomizationVersion,
        string   expectedBuildSignature
    )
    {
        if (!File.Exists(file.FullName))
            return false;

        try
        {
            using var stream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.SequentialScan);
            using var reader = new BinaryReader(stream, Encoding.UTF8, true);
            var       header = flightCodec.TryReadHeader(reader);

            return header                      != null                         &&
                   header.SceneVersion         == expectedSceneVersion         &&
                   header.CustomizationVersion == expectedCustomizationVersion &&
                   string.Equals(header.BuildSignature, expectedBuildSignature, StringComparison.Ordinal);
        }
        catch
        {
            // ignored
        }

        return false;
    }

    public bool TryRefreshFlightHeaderBySceneHash
    (
        FileInfo    file,
        int         newSceneVersion,
        int         newCustomizationVersion,
        string      expectedBuildSignature,
        ContentHash expectedSceneHash
    )
    {
        if (!File.Exists(file.FullName))
            return false;

        lock (maintenanceLock)
        {
            if (!File.Exists(file.FullName))
                return false;

            try
            {
                FlightCacheHeader? header;

                using (var stream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.SequentialScan))
                using (var reader = new BinaryReader(stream, Encoding.UTF8, true))
                    header = flightCodec.TryReadHeader(reader);

                if (header == null                                                                          ||
                    !string.Equals(header.BuildSignature, expectedBuildSignature, StringComparison.Ordinal) ||
                    header.SceneHash != expectedSceneHash)
                    return false;

                if (header.SceneVersion         == newSceneVersion &&
                    header.CustomizationVersion == newCustomizationVersion)
                    return true;

                var tempPath = $"{file.FullName}.{Environment.ProcessId}.{Environment.CurrentManagedThreadId}.{Guid.NewGuid():N}.tmp";

                try
                {
                    using (var source = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, FileOptions.SequentialScan))
                    using (var target = new FileStream(tempPath, FileMode.Create, FileAccess.ReadWrite, FileShare.None, 1 << 20, FileOptions.SequentialScan))
                    {
                        flightCodec.RewriteHeaderVersions(source, target, newSceneVersion, newCustomizationVersion);
                        target.Flush();
                    }

                    File.Move(tempPath, file.FullName, true);
                    file.Refresh();
                    RecordAccessCore(file.FullName);
                    return true;
                }
                finally
                {
                    TryDelete(tempPath);
                }
            }
            catch (Exception ex)
            {
                log.Warning($"[NavCacheStore] 刷新飞行缓存头失败: {file.FullName}，原因: {ex.Message}");
                return false;
            }
        }
    }

    public NavCodecReadResult<FlightNavData>? TryReadFlight
    (
        FileInfo          file,
        int               expectedSceneVersion,
        int               expectedCustomizationVersion,
        string            expectedBuildSignature,
        CancellationToken cancel = default
    )
    {
        if (!File.Exists(file.FullName))
            return null;

        try
        {
            using var stream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, FileOptions.SequentialScan);
            using var reader = new BinaryReader(stream, Encoding.UTF8, true);
            var       result = flightCodec.TryRead(reader, expectedSceneVersion, expectedCustomizationVersion, expectedBuildSignature, cancel);

            if (result != null)
                ScheduleRecordAccess(file);

            return result;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            log.Warning($"[NavCacheStore] 读取飞行缓存失败: {file.FullName}，原因: {ex.Message}");
            return null;
        }
    }

    public void MoveToCache
    (
        FileInfo sourceFile,
        FileInfo destinationFile
    )
    {
        lock (maintenanceLock)
        {
            destinationFile.Directory?.Create();

            try
            {
                File.Move(sourceFile.FullName, destinationFile.FullName, true);
            }
            catch (Exception)
            {
                File.Copy(sourceFile.FullName, destinationFile.FullName, true);
                TryDelete(sourceFile.FullName);
            }

            destinationFile.Refresh();
            RecordAccessCore(destinationFile.FullName);
        }

        ScheduleMaintenance();
    }

    public int RemoveExpired()
    {
        lock (maintenanceLock)
        {
            return RunMaintenanceCore();
        }
    }

    private void ScheduleMaintenance()
    {
        if (isStopped)
            return;

        Interlocked.Exchange(ref maintenancePending, 1);

        if (Interlocked.CompareExchange(ref maintenanceRunning, 1, 0) != 0)
            return;

        _ = Task.Run
        (() =>
            {
                try
                {
                    while (!isStopped &&
                           Interlocked.Exchange(ref maintenancePending, 0) != 0)
                    {
                        lock (maintenanceLock)
                        {
                            RunMaintenanceCore();
                        }
                    }
                }
                finally
                {
                    Interlocked.Exchange(ref maintenanceRunning, 0);

                    if (!isStopped &&
                        Volatile.Read(ref maintenancePending) != 0)
                        ScheduleMaintenance();
                }
            }
        );
    }

    private int RunMaintenanceCore()
    {
        if (!CacheDirectory.Exists)
            return 0;

        var removed = 0;

        try
        {
            var retentionDays = configStore.Current.CacheRetentionDays;
            var cutoff = retentionDays > 0 ?
                             DateTime.UtcNow.AddDays(-retentionDays) :
                             DateTime.MinValue;

            foreach (var file in CacheDirectory.EnumerateFiles())
            {
                var name = file.Name;

                if (name.EndsWith(ACCESS_SUFFIX, StringComparison.OrdinalIgnoreCase))
                {
                    var hostPath = file.FullName[..^ACCESS_SUFFIX.Length];

                    if (!File.Exists(hostPath))
                        TryDelete(file.FullName);

                    continue;
                }

                if (!IsCacheEntryFile(name))
                    continue;

                var isExpired = retentionDays > 0 && ReadAccessTime(file) <= cutoff;
                var isCorruptManifest = !isExpired                                                                                &&
                                        name.EndsWith(GroundTilePackStore.MANIFEST_EXTENSION, StringComparison.OrdinalIgnoreCase) &&
                                        GroundTilePackStore.TryReadManifest(file.FullName) == null;

                if (!isExpired &&
                    !isCorruptManifest)
                    continue;

                TryDelete(file.FullName);
                TryDelete(file.FullName + ACCESS_SUFFIX);
                removed++;
            }

            CollectLiveHashesAndCompactShards();

            var lruRemoved = EnforceDiskQuota();
            removed += lruRemoved;

            if (removed > 0)
                log.Debug($"[NavCacheStore] 缓存维护完成，共清理 {removed} 个条目（含容量配额淘汰 {lruRemoved} 个）");
        }
        catch (Exception ex)
        {
            log.Warning($"[NavCacheStore] 缓存维护失败: {ex.Message}");
        }

        return removed;
    }

    private int EnforceDiskQuota()
    {
        var maxSizeMegabytes = configStore.Current.CacheMaxSizeMegabytes;

        if (maxSizeMegabytes <= 0)
            return 0;

        var quotaBytes = maxSizeMegabytes * 1024L * 1024L;
        var totalBytes = GetSummary().TotalBytes;

        if (totalBytes <= quotaBytes)
            return 0;

        var protectAfterUtc = DateTime.UtcNow.AddSeconds(-RECENT_PROTECTION_SECONDS);
        var shardRefCounts  = new Dictionary<string, int>(StringComparer.Ordinal);
        var shardDataBytes  = new Dictionary<string, long>(StringComparer.Ordinal);
        var candidates      = new List<EvictionCandidate>();

        foreach (var file in CacheDirectory.EnumerateFiles())
        {
            var name = file.Name;

            if (name.EndsWith(GroundTilePackStore.PACK_EXTENSION, StringComparison.OrdinalIgnoreCase))
            {
                var shardKey = name[..^GroundTilePackStore.PACK_EXTENSION.Length];
                shardDataBytes[shardKey] = shardDataBytes.GetValueOrDefault(shardKey) + file.Length;
                continue;
            }

            if (name.EndsWith(GroundTilePackStore.INDEX_EXTENSION, StringComparison.OrdinalIgnoreCase))
            {
                var shardKey = name[..^GroundTilePackStore.INDEX_EXTENSION.Length];
                shardDataBytes[shardKey] = shardDataBytes.GetValueOrDefault(shardKey) + file.Length;
                continue;
            }

            if (name.EndsWith(GroundTilePackStore.MANIFEST_EXTENSION, StringComparison.OrdinalIgnoreCase))
            {
                var manifest = GroundTilePackStore.TryReadManifest(file.FullName);

                if (manifest == null)
                    continue;

                shardRefCounts[manifest.ShardKey] = shardRefCounts.GetValueOrDefault(manifest.ShardKey) + 1;
                candidates.Add(new(file, ReadAccessTime(file), manifest.ShardKey, file.Length));
            }
            else if (name.EndsWith(FLIGHT_EXTENSION, StringComparison.OrdinalIgnoreCase))
                candidates.Add(new(file, ReadAccessTime(file), null, file.Length));
        }

        candidates.Sort(static (lhs, rhs) => lhs.LastAccessUtc.CompareTo(rhs.LastAccessUtc));

        var evicted       = 0;
        var touchedShards = false;

        foreach (var candidate in candidates)
        {
            if (totalBytes <= quotaBytes)
                break;

            if (candidate.LastAccessUtc > protectAfterUtc)
                continue;

            TryDelete(candidate.File.FullName);
            TryDelete(candidate.File.FullName + ACCESS_SUFFIX);
            totalBytes -= candidate.DirectBytes;
            evicted++;

            if (candidate.ShardKey != null &&
                shardRefCounts.TryGetValue(candidate.ShardKey, out var remaining))
            {
                touchedShards = true;
                remaining--;
                shardRefCounts[candidate.ShardKey] = remaining;

                if (remaining == 0 &&
                    shardDataBytes.TryGetValue(candidate.ShardKey, out var shardBytes))
                    totalBytes -= shardBytes;
            }
        }

        if (touchedShards)
            CollectLiveHashesAndCompactShards();

        return evicted;
    }

    private void CollectLiveHashesAndCompactShards()
    {
        var liveByShard = new Dictionary<string, HashSet<ContentHash>>(StringComparer.Ordinal);
        var shardKeys   = new HashSet<string>(StringComparer.Ordinal);

        foreach (var file in CacheDirectory.EnumerateFiles())
        {
            var name = file.Name;

            if (name.EndsWith(GroundTilePackStore.MANIFEST_EXTENSION, StringComparison.OrdinalIgnoreCase))
            {
                var manifest = GroundTilePackStore.TryReadManifest(file.FullName);

                if (manifest == null)
                    continue;

                if (!liveByShard.TryGetValue(manifest.ShardKey, out var liveSet))
                {
                    liveSet                        = [];
                    liveByShard[manifest.ShardKey] = liveSet;
                }

                foreach (var tile in manifest.Tiles)
                    liveSet.Add(tile.Hash);

                shardKeys.Add(manifest.ShardKey);
            }
            else if (name.EndsWith(GroundTilePackStore.PACK_EXTENSION, StringComparison.OrdinalIgnoreCase))
                shardKeys.Add(name[..^GroundTilePackStore.PACK_EXTENSION.Length]);
            else if (name.EndsWith(GroundTilePackStore.INDEX_EXTENSION, StringComparison.OrdinalIgnoreCase))
                shardKeys.Add(name[..^GroundTilePackStore.INDEX_EXTENSION.Length]);
        }

        foreach (var shardKey in shardKeys)
        {
            IReadOnlySet<ContentHash> liveHashes = liveByShard.TryGetValue(shardKey, out var set) ?
                                                       set :
                                                       [];
            packStore.CompactOrDeleteShard(shardKey, liveHashes);
        }
    }

    private static bool IsCacheEntryFile
    (
        string name
    ) =>
        name.EndsWith(GroundTilePackStore.MANIFEST_EXTENSION, StringComparison.OrdinalIgnoreCase) ||
        name.EndsWith(FLIGHT_EXTENSION,                       StringComparison.OrdinalIgnoreCase);

    private static bool IsCacheDataFile
    (
        string name
    ) =>
        name.EndsWith(GroundTilePackStore.PACK_EXTENSION,  StringComparison.OrdinalIgnoreCase) ||
        name.EndsWith(GroundTilePackStore.INDEX_EXTENSION, StringComparison.OrdinalIgnoreCase);

    private void ScheduleRecordAccess
    (
        FileInfo file
    )
    {
        var fullName = file.FullName;
        _ = Task.Run(() => RecordAccessCore(fullName));
    }

    private void RecordAccessCore
    (
        string filePath
    )
    {
        var accessPath = filePath + ACCESS_SUFFIX;
        var tempPath   = $"{accessPath}.{Environment.ProcessId}.{Environment.CurrentManagedThreadId}.{Guid.NewGuid():N}.tmp";

        try
        {
            File.WriteAllText(tempPath, DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture), new UTF8Encoding(false));
            File.Move(tempPath, accessPath, true);
        }
        catch (Exception ex)
        {
            log.Debug($"[NavCacheStore] 写入缓存访问记录失败: {ex.Message}");
        }
        finally
        {
            TryDelete(tempPath);
        }
    }

    private static DateTime ReadAccessTime
    (
        FileInfo file
    )
    {
        var accessPath = file.FullName + ACCESS_SUFFIX;

        try
        {
            if (File.Exists(accessPath))
                return DateTime.Parse(File.ReadAllText(accessPath), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind).ToUniversalTime();
        }
        catch
        {
            // ignored
        }

        try
        {
            if (File.Exists(file.FullName))
                return File.GetLastWriteTimeUtc(file.FullName);
        }
        catch
        {
            // ignored
        }

        return DateTime.MinValue;
    }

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

    private const string FLIGHT_EXTENSION = ".flight.nvx";

    private const string ACCESS_SUFFIX = ".lastaccess";

    private const int RECENT_PROTECTION_SECONDS = 60;

    #endregion
}
