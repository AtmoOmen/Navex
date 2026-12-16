using System.Numerics;
using Navex.Core.Navigation.Enums;

namespace Navex.Core.Plan;

public sealed record NavigationPath
(
    PathfindStatus                Status,
    NavigationMode                RequestedMode,
    Vector3                       RequestedDestination,
    Vector3                       FinalDestination,
    float                         DestinationTolerance,
    IReadOnlyList<NavigationStep> Steps
)
{
    public bool Succeeded =>
        Status is PathfindStatus.Complete or PathfindStatus.ReachedWithinRange && Steps.Count > 0;

    public static NavigationPath Failed
    (
        NavigationMode requestedMode,
        Vector3        requestedDestination,
        float          destinationTolerance = 0f
    ) =>
        new
        (
            PathfindStatus.Failed,
            requestedMode,
            requestedDestination,
            requestedDestination,
            destinationTolerance,
            []
        );
}
