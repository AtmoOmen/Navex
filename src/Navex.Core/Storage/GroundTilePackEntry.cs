using Navex.Core.Data;

namespace Navex.Core.Storage;

public readonly record struct GroundTilePackEntry
(
    ContentHash Hash,
    long        Offset,
    int         CompressedBytes,
    int         UncompressedBytes,
    int         DropDownLinks,
    int         UpwardJumpLinks
);
