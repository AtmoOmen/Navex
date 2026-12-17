using Navex.Core.Plan;
using Navex.Movement;

namespace Navex.Runtime;

public readonly record struct NavigationMoveDiagnostics
(
    NavigationMoveState   State,
    bool                  MovementAllowed,
    int                   CurrentStepIndex,
    int                   TotalStepCount,
    int                   RemainingWaypointCount,
    NavigationActionKind? CurrentAction,
    string                JumpPhase,
    int                   StuckRetryCount,
    int                   TakeoffFailCount,
    int                   JumpFailCount,
    double                StuckElapsedSeconds,
    float                 StuckThresholdSeconds
);
