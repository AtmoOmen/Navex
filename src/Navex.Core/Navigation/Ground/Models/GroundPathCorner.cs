using System.Numerics;
using Navex.Core.Build.Ground;
using Navex.Core.Build.Ground.Enums;

namespace Navex.Core.Navigation.Ground.Models;

public readonly record struct GroundPathCorner
(
    Vector3             Position,
    long                PolyRef,
    byte                StraightPathFlags,
    NavmeshArea         Area,
    NavmeshOffMeshKind? LinkKind,
    int                 SourceIndex
);
