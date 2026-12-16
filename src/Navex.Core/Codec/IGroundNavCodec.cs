using Navex.Core.Data;

namespace Navex.Core.Codec;

public interface IGroundNavCodec
{
    void Write
    (
        BinaryWriter  writer,
        GroundNavData data
    );

    NavCodecReadResult<GroundNavData>? TryRead
    (
        BinaryReader      reader,
        int               expectedCustomizationVersion,
        string            expectedBuildSignature,
        CancellationToken cancel = default
    );
}
