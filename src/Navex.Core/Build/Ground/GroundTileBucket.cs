using Navex.Core.Data;

namespace Navex.Core.Build.Ground;

public sealed record GroundTileBucket
(
    int                 TileIndex,
    int                 TileX,
    int                 TileZ,
    ContentHash         Hash,
    List<GroundTileJob> Jobs
);
