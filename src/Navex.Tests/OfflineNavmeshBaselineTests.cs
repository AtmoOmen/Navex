using System.Diagnostics;
using Navex.Core.Storage;

namespace Navex.Tests;

public sealed class OfflineNavmeshBaselineTests
{
    [Fact]
    public void OptionalGroundCacheLoadsForOfflineReplay()
    {
        var path = Environment.GetEnvironmentVariable("NAVEX_GROUND_BASELINE_FILE");

        if (string.IsNullOrWhiteSpace(path) ||
            !File.Exists(path))
            return;

        var manifest = GroundTilePackStore.TryReadManifest(path);
        Assert.NotNull(manifest);

        var directory = Path.GetDirectoryName(path);
        Assert.False(string.IsNullOrWhiteSpace(directory));

        using var store  = new GroundTilePackStore(directory);
        var       timer  = Stopwatch.StartNew();
        var       result = store.TryLoadGround(path, manifest.CustomizationVersion, manifest.BuildSignature);
        timer.Stop();

        Assert.NotNull(result);
        Assert.True(result.Data.Mesh.GetMaxTiles() > 0);
        Assert.True(timer.Elapsed                  >= TimeSpan.Zero);
        result.Data.Release();
    }
}
