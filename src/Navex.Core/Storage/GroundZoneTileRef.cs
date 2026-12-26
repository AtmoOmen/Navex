using Navex.Core.Data;

namespace Navex.Core.Storage;

public readonly record struct GroundZoneTileRef
(
    int         TileX,
    int         TileZ,
    ContentHash Hash
);
