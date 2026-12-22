using Navex.Core.Build.Ground;

namespace Navex.Core.Storage;

public readonly record struct GroundTilePackEntry
(
    GroundTileHash Hash,
    long           Offset,
    int            CompressedBytes,
    int            UncompressedBytes,
    int            DropDownLinks,
    int            UpwardJumpLinks
);
