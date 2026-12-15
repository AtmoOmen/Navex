using System.Numerics;
using Navex.Core.Build.Ground;
using Navex.Core.Build.Ground.Enums;
using Navex.Core.Build.Ground.Models;

namespace Navex.Build.Custom.Editor;

public sealed class DraftOffMeshConnectionPatch
{
    public bool                         Enabled = true;
    public string                       Note    = "";
    public Vector3                      Start;
    public Vector3                      End;
    public float                        Radius = 0.5f;
    public bool                         Bidirectional;
    public int                          UserId;
    public NavmeshArea                  Area  = NavmeshArea.ManualOffMesh;
    public NavmeshPolyFlags             Flags = NavmeshPolyFlags.ManualOffMesh;
    public NavmeshOffMeshKind           Kind  = NavmeshOffMeshKind.ManualOffMesh;
    public NavmeshLinkTraversalProfile? TraversalProfile;
}
