using Navex.Core.Navigation.Enums;
using Navex.Movement.Planning;

namespace Navex.Movement.Execution;

internal readonly record struct SegmentDriverUpdate
(
    MovementFrameCommand    Command,
    int?                    ActiveWaypointIndex = null,
    MovementFailureContext? Failure             = null
);
