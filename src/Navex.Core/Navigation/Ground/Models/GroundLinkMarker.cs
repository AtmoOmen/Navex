using System.Numerics;
using Navex.Core.Build.Ground;
using Navex.Core.Build.Ground.Enums;
using Navex.Core.Build.Ground.Models;

namespace Navex.Core.Navigation.Ground.Models;

public readonly record struct GroundLinkMarker
(
    int                          CornerIndex,
    Vector3                      Position,
    long                         PolyRef,
    NavmeshOffMeshKind           Kind,
    NavmeshLinkTraversalProfile? TraversalProfile       = null,
    float                        EstimatedTraversalCost = 0f
);
