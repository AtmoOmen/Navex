using DotRecast.Detour;
using Navex.Core.Data;

namespace Navex.Core.Build.Ground;

public sealed record GroundBuiltTile
(
    int         TileX,
    int         TileZ,
    ContentHash Hash,
    DtMeshData? MeshData,
    int         DropDownLinks,
    int         UpwardJumpLinks
);
