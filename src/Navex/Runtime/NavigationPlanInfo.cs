using System.Numerics;
using Navex.Core.Navigation.Enums;
using Navex.Core.Plan;

namespace Navex.Runtime;

public readonly record struct NavigationPlanInfo
(
    NavigationPlanState   State,
    PathfindStatus?       PathStatus,
    int                   CurrentStep,
    int                   TotalSteps,
    NavigationActionKind? CurrentAction,
    Vector3?              Destination,
    List<Vector3>         Waypoints
)
{
    public static NavigationPlanInfo Invalid =>
        new(NavigationPlanState.Invalid, null, 0, 0, null, null, []);
}
