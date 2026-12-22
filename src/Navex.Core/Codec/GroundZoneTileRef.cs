using Navex.Core.Build.Ground;

namespace Navex.Core.Codec;

public readonly record struct GroundZoneTileRef
(
    int            TileX,
    int            TileZ,
    GroundTileHash Hash
);
