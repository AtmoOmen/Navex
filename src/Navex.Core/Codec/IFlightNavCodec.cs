using Navex.Core.Data;

namespace Navex.Core.Codec;

public interface IFlightNavCodec
{
    void Write
    (
        BinaryWriter  writer,
        FlightNavData data
    );

    FlightCacheHeader? TryReadHeader
    (
        BinaryReader reader
    );

    void RewriteHeaderVersions
    (
        Stream source,
        Stream destination,
        int    newSceneVersion,
        int    newCustomizationVersion
    );

    NavCodecReadResult<FlightNavData>? TryRead
    (
        BinaryReader      reader,
        int               expectedSceneVersion,
        int               expectedCustomizationVersion,
        string            expectedBuildSignature,
        CancellationToken cancel = default
    );
}
