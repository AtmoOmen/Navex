using System.Numerics;
using Navex.Core.Build.Ground;
using Navex.Core.Build.Ground.Models;

namespace Navex.Core.Build.Models;

public readonly record struct OffMeshConnection
(
    Vector3                      Start,
    Vector3                      End,
    float                        Radius,
    bool                         Bidirectional,
    int                          UserId,
    int                          Area,
    int                          Flags,
    int                          Kind,
    NavmeshLinkTraversalProfile? TraversalProfile = null
);
