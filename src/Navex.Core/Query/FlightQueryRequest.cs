using System.Numerics;

namespace Navex.Core.Query;

public readonly record struct FlightQueryRequest
(
    Vector3              Start,
    Vector3              Destination,
    float                DestinationTolerance = 0f,
    AvoidanceConstraint? Avoidance            = null,
    uint                 ActiveConditionMask  = 0
);
