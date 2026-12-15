using System.Runtime.InteropServices;
using Navex.Core.Build.Enums;
using Navex.Core.Geometry;

namespace Navex.Core.Build.Models;

public sealed class Mesh
{
    public List<MeshPart>     Parts     = [];
    public List<MeshInstance> Instances = [];
    public MeshType           MeshType;
    public AABB               LocalBounds;

    public Span<MeshPart> PartSpan => CollectionsMarshal.AsSpan(Parts);
}
