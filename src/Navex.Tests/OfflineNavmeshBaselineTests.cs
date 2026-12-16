using System.Diagnostics;
using System.Text;
using Navex.Core.Codec;

namespace Navex.Tests;

public sealed class OfflineNavmeshBaselineTests
{
    [Fact]
    public void OptionalGroundCacheLoadsForOfflineReplay()
    {
        var path = Environment.GetEnvironmentVariable("NAVEX_GROUND_BASELINE_FILE");

        if (string.IsNullOrWhiteSpace(path) ||
            !File.Exists(path))
        {
            return;
        }

        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var reader = new BinaryReader(stream, Encoding.UTF8, true);
        var       timer  = Stopwatch.StartNew();
        var       header = ReadGroundCacheIdentity(reader);
        stream.Position = 0;

        var codec  = new GroundNavCodec();
        var result = codec.TryRead(reader, header.CustomizationVersion, header.BuildSignature);
        timer.Stop();

        Assert.NotNull(result);
        Assert.True(result.Data.Mesh.GetMaxTiles() > 0);
        Assert.True(timer.Elapsed                  >= TimeSpan.Zero);
        result.Data.Release();
    }

    private static (int CustomizationVersion, string BuildSignature) ReadGroundCacheIdentity
    (
        BinaryReader reader
    )
    {
        reader.ReadUInt32();
        reader.ReadInt32();
        reader.ReadString();
        var customizationVersion = reader.ReadInt32();
        var buildSignature       = reader.ReadString();
        return (customizationVersion, buildSignature);
    }
}
