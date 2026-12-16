using DotRecast.Detour;

namespace Navex.Core.Data;

public sealed class GroundNavData
(
    NavDataMetadata metadata,
    DtNavMesh       mesh,
    int             generatedDropDownLinkCount   = 0,
    int             generatedUpwardJumpLinkCount = 0
)
{
    public NavDataMetadata Metadata { get; } = metadata;

    public DtNavMesh Mesh { get; } = mesh;

    public int GeneratedDropDownLinkCount { get; } = generatedDropDownLinkCount;

    public int GeneratedUpwardJumpLinkCount { get; } = generatedUpwardJumpLinkCount;

    public void Release() =>
        Mesh.Release();
}
