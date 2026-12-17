using System.Globalization;
using System.Text;
using Dalamud.Plugin.Services;
using Navex.Core.Codec;
using Navex.Core.Data;
using Navex.Hosting;

namespace Navex.Runtime;

public sealed class NavCacheStore
{
    private const string GROUND_EXTENSION = ".ground.nvx";

    private const string FLIGHT_EXTENSION = ".flight.nvx";

    private const string ACCESS_SUFFIX = ".lastaccess";

    private readonly PluginConfigStore configStore;

    private readonly IGroundNavCodec groundCodec;

    private readonly IFlightNavCodec flightCodec;

    private readonly IPluginLog log;

    public DirectoryInfo CacheDirectory { get; }

    public NavCacheStore
    (
        PluginPaths       paths,
        PluginConfigStore configStore,
        IGroundNavCodec   groundCodec,
        IFlightNavCodec   flightCodec,
        IPluginLog        log
    )
    {
        this.configStore = configStore;
        this.groundCodec = groundCodec;
        this.flightCodec = flightCodec;
        this.log         = log;
        CacheDirectory   = paths.MeshCacheDirectory;
        CacheDirectory.Create();
    }

    public NavCacheSummary GetSummary()
    {
        try
        {
            if (!CacheDirectory.Exists)
            {
                return new(0, 0L);
            }

            var count = 0;
            var bytes = 0L;

            foreach (var file in CacheDirectory.EnumerateFiles("*.nvx"))
            {
                count++;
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
        var removed = 0;

        try
        {
            if (!CacheDirectory.Exists)
            {
                return 0;
            }

            foreach (var file in CacheDirectory.EnumerateFiles("*.nvx"))
            {
                TryDelete(file.FullName);
                TryDelete(file.FullName + ACCESS_SUFFIX);
                removed++;
            }
        }
        catch (Exception ex)
        {
            log.Warning($"[NavCacheStore] 清理全部缓存失败: {ex.Message}");
        }

        return removed;
    }

    public FileInfo GetGroundCacheFile
    (
        string cacheKey
    ) =>
        new(Path.Combine(CacheDirectory.FullName, cacheKey + GROUND_EXTENSION));

    public FileInfo GetFlightCacheFile
    (
        string cacheKey
    ) =>
        new(Path.Combine(CacheDirectory.FullName, cacheKey + FLIGHT_EXTENSION));

    public NavCodecReadResult<GroundNavData>? TryReadGround
    (
        FileInfo          file,
        int               expectedCustomizationVersion,
        string            expectedBuildSignature,
        CancellationToken cancel = default
    )
    {
        if (!File.Exists(file.FullName))
        {
            return null;
        }

        try
        {
            using var stream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, FileOptions.SequentialScan);
            using var reader = new BinaryReader(stream, Encoding.UTF8, true);
            var       result = groundCodec.TryRead(reader, expectedCustomizationVersion, expectedBuildSignature, cancel);

            if (result != null)
            {
                RecordAccess(file);
            }

            return result;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            log.Warning($"[NavCacheStore] 读取地面缓存失败: {file.FullName}，原因: {ex.Message}");
            return null;
        }
    }

    public NavCodecReadResult<FlightNavData>? TryReadFlight
    (
        FileInfo          file,
        int               expectedCustomizationVersion,
        string            expectedBuildSignature,
        CancellationToken cancel = default
    )
    {
        if (!File.Exists(file.FullName))
        {
            return null;
        }

        try
        {
            using var stream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, FileOptions.SequentialScan);
            using var reader = new BinaryReader(stream, Encoding.UTF8, true);
            var       result = flightCodec.TryRead(reader, expectedCustomizationVersion, expectedBuildSignature, cancel);

            if (result != null)
            {
                RecordAccess(file);
            }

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
        RecordAccess(destinationFile);
    }

    public int RemoveExpired()
    {
        var retentionDays = configStore.Current.CacheRetentionDays;

        if (retentionDays <= 0)
        {
            return 0;
        }

        var removed = 0;

        try
        {
            var cutoff = DateTime.UtcNow.AddDays(-retentionDays);

            foreach (var file in CacheDirectory.EnumerateFiles("*.nvx"))
            {
                if (ReadAccessTime(file) > cutoff)
                {
                    continue;
                }

                TryDelete(file.FullName);
                TryDelete(file.FullName + ACCESS_SUFFIX);
                removed++;
            }

            if (removed > 0)
            {
                log.Debug($"[NavCacheStore] 已清理 {removed} 个超过 {retentionDays} 天未访问的导航缓存");
            }
        }
        catch (Exception ex)
        {
            log.Warning($"[NavCacheStore] 清理过期缓存失败: {ex.Message}");
        }

        return removed;
    }

    private void RecordAccess
    (
        FileInfo file
    )
    {
        var accessPath = file.FullName + ACCESS_SUFFIX;
        var tempPath   = $"{accessPath}.{Environment.ProcessId}.{Environment.CurrentManagedThreadId}.tmp";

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
            {
                return DateTime.Parse(File.ReadAllText(accessPath), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind).ToUniversalTime();
            }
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
            {
                File.Delete(path);
            }
        }
        catch
        {
            // ignored
        }
    }
}
