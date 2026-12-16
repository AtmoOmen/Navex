using System.Numerics;

namespace Navex.Core.Query;

public readonly record struct MapPointQueryRequest
(
    Vector2 PositionXZ,
    Vector3 ReferencePosition,
    bool    PreferFlight        = false,
    float   MinSearchRadius     = 5f,
    uint    ActiveConditionMask = 0
);
