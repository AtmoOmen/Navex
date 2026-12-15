using System.Numerics;
using Navex.Core.Navigation.Enums;

namespace Navex.Movement.Planning;

internal readonly record struct MovementFailureContext
(
    MovementFailureReason Reason,
    NavigationMode          RequestedMode,
    NavigationSegmentKind   CurrentSegmentKind,
    Vector3               RequestedDestination,
    float                 DestinationTolerance,
    Vector3               FinalActiveWaypoint
);
