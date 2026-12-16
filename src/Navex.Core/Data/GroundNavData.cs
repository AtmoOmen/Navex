using DotRecast.Detour;

namespace Navex.Core.Data;

public sealed class GroundNavData
(
    NavDataMetadata metadata,
    DtNavMesh       mesh,
    int             generatedClimbDownLinkCount  = 0,
    int             generatedEdgeJumpLinkCount   = 0,
    int             generatedUpwardJumpLinkCount = 0
)
{
    public NavDataMetadata Metadata { get; } = metadata;

    public DtNavMesh Mesh { get; } = mesh;

    public int GeneratedClimbDownLinkCount { get; } = generatedClimbDownLinkCount;

    public int GeneratedEdgeJumpLinkCount { get; } = generatedEdgeJumpLinkCount;

    public int GeneratedUpwardJumpLinkCount { get; } = generatedUpwardJumpLinkCount;

    public void Release() =>
        Mesh.Release();
}
