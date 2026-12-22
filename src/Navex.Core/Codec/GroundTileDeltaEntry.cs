using Navex.Core.Build.Ground;

namespace Navex.Core.Codec;

public sealed record GroundTileDeltaEntry
(
    int            TileX,
    int            TileZ,
    GroundTileHash Hash,
    int            DropDownLinks,
    int            UpwardJumpLinks,
    byte[]         CompressedData,
    int            UncompressedBytes
);
