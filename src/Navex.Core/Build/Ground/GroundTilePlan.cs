namespace Navex.Core.Build.Ground;

public sealed record GroundTilePlan
(
    GroundTileGridSpec              Spec,
    IReadOnlyList<GroundTileBucket> Tiles,
    BuildScene                      Scene
);
