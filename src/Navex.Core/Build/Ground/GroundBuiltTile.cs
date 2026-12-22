using DotRecast.Detour;

namespace Navex.Core.Build.Ground;

public sealed record GroundBuiltTile
(
    int            TileX,
    int            TileZ,
    GroundTileHash Hash,
    DtMeshData?    MeshData,
    int            DropDownLinks,
    int            UpwardJumpLinks
);
