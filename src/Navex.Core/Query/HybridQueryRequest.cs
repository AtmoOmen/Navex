using System.Numerics;
using Navex.Core.Navigation.Enums;

namespace Navex.Core.Query;

public readonly record struct HybridQueryRequest
(
    Vector3              Start,
    Vector3              Destination,
    NavigationMode       Mode                 = NavigationMode.Hybrid,
    bool                 AllowFlight          = true,
    bool                 AllowDive            = true,
    float                DestinationTolerance = 0f,
    AvoidanceConstraint? Avoidance            = null,
    uint                 ActiveConditionMask  = 0,
    bool?                StartInDive          = null,
    bool?                StartInFlight        = null
);
