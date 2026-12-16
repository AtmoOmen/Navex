using DotRecast.Detour;
using Navex.Core.Build.Ground.Models;

namespace Navex.Core.Build;

public sealed class Navmesh
(
    DtNavMesh mesh
)
{
    public DtNavMesh Mesh { get; } = mesh;

    public List<NavmeshLink> Links { get; } = [];

    public void RegisterOffMeshLink
    (
        long        _,
        NavmeshLink link,
        bool        __ = false
    ) =>
        Links.Add(link);
}
