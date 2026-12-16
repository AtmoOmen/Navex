using System.Numerics;
using Navex.Core.Data;
using Navex.Core.Navigation.Enums;
using Navex.Core.Plan;

namespace Navex.Core.Query.Hybrid;

public sealed class HybridPlanner
(
    IGroundPlanner      groundPlanner,
    IFlightPlanner      flightPlanner,
    IGroundSpatialQuery groundQuery,
    IFlightSpatialQuery flightQuery
) : IHybridPlanner
{
    private const float SHORT_GROUND_DISTANCE_SQ = 12f * 12f;

    private const float SHORT_GROUND_MAX_DY = 2f;

    private const float TAKEOFF_CLEARANCE_Y = 2.5f;

    private const float LAND_APPROACH_Y = 1.5f;

    private static readonly Vector3 OpenProbeHalfExtents = new(4f, 6f, 4f);

    public NavigationPath Plan
    (
        NavData            data,
        HybridQueryRequest request,
        CancellationToken  cancel = default
    )
    {
        ArgumentNullException.ThrowIfNull(data);

        var ground = data.Ground;
        var flight = data.Flight;

        if (!request.PreferFlight ||
            flight == null)
        {
            return ground != null ?
                       groundPlanner.Plan(ground, data.Links, ToGroundRequest(request), cancel) :
                       NavigationPath.Failed(NavigationMode.Ground, request.Destination, request.DestinationTolerance);
        }

        if (ground == null)
        {
            return flightPlanner.Plan(flight, ToFlightRequest(request), cancel);
        }

        var delta  = request.Destination - request.Start;
        var distSq = delta.LengthSquared();

        if (distSq             <= SHORT_GROUND_DISTANCE_SQ &&
            MathF.Abs(delta.Y) <= SHORT_GROUND_MAX_DY)
        {
            var shortGround = groundPlanner.Plan(ground, data.Links, ToGroundRequest(request), cancel);

            if (shortGround.Status is PathfindStatus.Complete or PathfindStatus.ReachedWithinRange)
            {
                return shortGround;
            }
        }

        var flightPath = TryPlanFlightWithTransitions(ground, flight, request, cancel);

        return flightPath.Succeeded ?
                   flightPath :
                   groundPlanner.Plan(ground, data.Links, ToGroundRequest(request), cancel);
    }

    private NavigationPath TryPlanFlightWithTransitions
    (
        GroundNavData      ground,
        FlightNavData      flight,
        HybridQueryRequest request,
        CancellationToken  cancel
    )
    {
        var needTakeoff = groundQuery.IsPointOnMesh(ground, request.Start,       2f);
        var needLand    = groundQuery.IsPointOnMesh(ground, request.Destination, 2f);

        var airStart = request.Start;
        var airEnd   = request.Destination;

        if (needTakeoff)
        {
            var lifted = request.Start + new Vector3(0f, TAKEOFF_CLEARANCE_Y, 0f);

            if (flightQuery.FindNearestOpenPoint(flight, lifted, OpenProbeHalfExtents) is { } openTakeoff)
            {
                airStart = openTakeoff;
            }
            else
            {
                needTakeoff = false;
            }
        }

        if (needLand)
        {
            var approach = request.Destination + new Vector3(0f, LAND_APPROACH_Y, 0f);

            if (flightQuery.FindNearestOpenPoint(flight, approach, OpenProbeHalfExtents) is { } openApproach)
            {
                airEnd = openApproach;
            }
            else
            {
                needLand = false;
            }
        }

        var airTolerance = needLand ?
                               0f :
                               request.DestinationTolerance;
        var airResult = flightPlanner.Plan
        (
            flight,
            new(airStart, airEnd, airTolerance, request.Avoidance),
            cancel
        );

        if (!airResult.Succeeded)
        {
            return airResult;
        }

        var combinedSteps = new List<NavigationStep>(airResult.Steps.Count + 2);

        if (needTakeoff &&
            Vector3.DistanceSquared(request.Start, airStart) > 0.04f)
        {
            combinedSteps.Add(new(NavigationActionKind.Takeoff, request.Start, airStart, 0f));
        }

        combinedSteps.AddRange(airResult.Steps);

        var finalDestination = airResult.FinalDestination;

        if (needLand                                                                                  &&
            airResult.Status                                               == PathfindStatus.Complete &&
            Vector3.DistanceSquared(finalDestination, request.Destination) > 0.04f)
        {
            combinedSteps.Add(new(NavigationActionKind.Land, finalDestination, request.Destination, request.DestinationTolerance));
            finalDestination = request.Destination;
        }

        return new
        (
            airResult.Status,
            NavigationMode.Flight,
            request.Destination,
            finalDestination,
            request.DestinationTolerance,
            combinedSteps
        );
    }

    private static GroundQueryRequest ToGroundRequest
    (
        HybridQueryRequest request
    ) =>
        new
        (
            request.Start,
            request.Destination,
            request.DestinationTolerance,
            request.Avoidance,
            request.ActiveConditionMask
        );

    private static FlightQueryRequest ToFlightRequest
    (
        HybridQueryRequest request
    ) =>
        new
        (
            request.Start,
            request.Destination,
            request.DestinationTolerance,
            request.Avoidance
        );
}
