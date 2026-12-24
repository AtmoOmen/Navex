using Navex.Core.Data;

namespace Navex.Core.Codec;

public interface IFlightNavCodec
{
    void Write
    (
        BinaryWriter  writer,
        FlightNavData data
    );

    bool IsHeaderValid
    (
        BinaryReader reader,
        int          expectedCustomizationVersion,
        string       expectedBuildSignature
    );

    NavCodecReadResult<FlightNavData>? TryRead
    (
        BinaryReader      reader,
        int               expectedCustomizationVersion,
        string            expectedBuildSignature,
        CancellationToken cancel = default
    );
}
