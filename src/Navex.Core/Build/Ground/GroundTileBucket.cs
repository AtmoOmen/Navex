namespace Navex.Core.Build.Ground;

public sealed record GroundTileBucket
(
    int                 TileIndex,
    int                 TileX,
    int                 TileZ,
    GroundTileHash      Hash,
    List<GroundTileJob> Jobs
);
