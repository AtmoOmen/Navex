using System.Numerics;
using Navex.Core.Build.Ground;
using Navex.Core.Build.Ground.Models;

namespace Navex.Build.Custom.Editor;

public sealed class DraftMeshLinkPatch
{
    public bool                         Enabled = true;
    public DraftMeshLinkKind            Kind;
    public string                       Note = "";
    public Vector3                      Start;
    public Vector3                      End;
    public bool                         Bidirectional;
    public NavmeshLinkTraversalProfile? TraversalProfile;
}
