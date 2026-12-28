using DotRecast.Detour;
using Navex.Core.Extensions;
using Navex.Core.World;

namespace Navex.Core.Build.Ground;

using static DtDetour;

public readonly record struct GroundTileGridSpec
(
    int   TilesPerAxis,
    float TileWorldSize,
    float InvTileWorldSize,
    int   WalkableClimbVoxels,
    int   WalkableHeightVoxels,
    int   LowObstacleBridgeWidthVoxels,
    float WalkableNormalThresholdSq,
    float WalkableSlopeTan,
    int   BorderSizeVoxels,
    float BorderSizeWorld,
    int   TileSizeXVoxels,
    int   TileSizeZVoxels
)
{
    public static GroundTileGridSpec Create()
    {
        var         tilesPerAxis                 = Math.Max(1, (int)MathF.Ceiling(WorldBounds.EXTENT / TILE_WORLD_SIZE));
        var         tileWorldSize                = WorldBounds.EXTENT / tilesPerAxis;
        var         walkableClimbVoxels          = (int)MathF.Floor(WorldCharacterPhysics.MAX_CLIMB_HEIGHT          / CELL_HEIGHT);
        var         walkableHeightVoxels         = (int)MathF.Floor(WorldCharacterPhysics.CHARACTER_HEIGHT          / CELL_HEIGHT);
        var         walkableRadiusVoxels         = (int)MathF.Ceiling(WorldCharacterPhysics.COLLISION_SPHERE_RADIUS / CELL_SIZE);
        var         lowObstacleBridgeWidthVoxels = Math.Max(1, (int)MathF.Floor((WorldCharacterPhysics.COLLISION_SPHERE_RADIUS - 0.01f) / CELL_SIZE));
        const float SLOPE_RADIANS                = WorldCharacterPhysics.MAX_WALKABLE_SLOPE_DEG * (MathF.PI / 180f);
        var         normalCos                    = MathF.Cos(SLOPE_RADIANS);
        var         walkableSlopeTan             = MathF.Tan(SLOPE_RADIANS);
        var         borderSizeVoxels             = 3 + walkableRadiusVoxels + BOUNDARY_EROSION_VOXELS;
        var         borderSizeWorld              = borderSizeVoxels * CELL_SIZE;
        var         tileSizeVoxels               = (int)MathF.Ceiling(tileWorldSize / CELL_SIZE) + (2 * borderSizeVoxels);

        return new
        (
            tilesPerAxis,
            tileWorldSize,
            1.0f / tileWorldSize,
            walkableClimbVoxels,
            walkableHeightVoxels,
            lowObstacleBridgeWidthVoxels,
            normalCos * normalCos,
            walkableSlopeTan,
            borderSizeVoxels,
            borderSizeWorld,
            tileSizeVoxels,
            tileSizeVoxels
        );
    }

    public DtNavMeshParams CreateNavMeshParams() =>
        new()
        {
            orig       = WorldBounds.MinVector.ToRecast(),
            tileWidth  = TileWorldSize,
            tileHeight = TileWorldSize,
            maxTiles   = TilesPerAxis * TilesPerAxis,
            maxPolys   = 1 << DT_POLY_BITS
        };

    #region 常量

    public const float CELL_SIZE = 0.2f;

    public const float CELL_HEIGHT = 0.02f;

    public const float TILE_WORLD_SIZE = 64f;

    public const int POLY_MAX_VERTS = 6;

    public const int BOUNDARY_EROSION_VOXELS = 1;

    #endregion
}
