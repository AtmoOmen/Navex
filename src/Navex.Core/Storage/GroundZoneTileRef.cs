using Navex.Core.Build.Ground;

namespace Navex.Core.Storage;

public readonly record struct GroundZoneTileRef
(
    int            TileX,
    int            TileZ,
    GroundTileHash Hash
);
