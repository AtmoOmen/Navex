using Navex.Core.Data;

namespace Navex.Core.Codec;

public sealed record GroundTileDeltaEntry
(
    int         TileX,
    int         TileZ,
    ContentHash Hash,
    int         DropDownLinks,
    int         UpwardJumpLinks,
    byte[]      CompressedData,
    int         UncompressedBytes
);
