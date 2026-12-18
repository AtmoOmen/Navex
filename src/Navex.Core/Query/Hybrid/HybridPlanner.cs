using System.Numerics;
using Navex.Core.Data;
using Navex.Core.Data.Ground;
using Navex.Core.Extensions;
using Navex.Core.Navigation.Enums;
using Navex.Core.Plan;
using Navex.Core.Query.Flight;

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

    private const float LAND_APPROACH_Y = 2.0f;

    private const float DIVE_ENTRY_CLEARANCE_Y = 1.0f;

    private const float DIVE_EXIT_APPROACH_OFFSET_Y = 1.5f;

    private const float DIVE_TRANSITION_SEARCH_RADIUS = 160f;

    private static readonly Vector3 OpenProbeHalfExtents = new(2.5f, 1.5f, 2.5f);

    public NavigationPath Plan
    (
        NavData            data,
        HybridQueryRequest request,
        CancellationToken  cancel = default
    )
    {
        ArgumentNullException.ThrowIfNull(data);

        if (!request.Start.IsFinite() ||
            !request.Destination.IsFinite())
        {
            return NavigationPath.Failed
            (
                request.PreferFlight ?
                    NavigationMode.Flight :
                    NavigationMode.Ground,
                request.Destination,
                request.DestinationTolerance
            );
        }

        cancel.ThrowIfCancellationRequested();

        var ground    = data.Ground;
        var flight    = data.Flight;
        var diveLayer = ground?.DiveLayer ?? DiveLayerData.Empty;

        var startUnderwater = request.StartInDive ||
                              diveLayer.IsUnderwater(request.Start);
        var endUnderwater = diveLayer.IsUnderwater(request.Destination);

        return (startUnderwater, endUnderwater) switch
        {
            (true, true)   => PlanUnderwaterToUnderwater(flight, request, cancel),
            (false, true)  => PlanSurfaceToUnderwater(ground, flight, data.Links, diveLayer, request, cancel),
            (true, false)  => PlanUnderwaterToSurface(ground, flight, data.Links, diveLayer, request, cancel),
            (false, false) => PlanSurfaceToSurface(ground, flight, data.Links, request, cancel)
        };
    }

    private NavigationPath PlanSurfaceToSurface
    (
        GroundNavData?     ground,
        FlightNavData?     flight,
        LogicalLinkSet     links,
        HybridQueryRequest request,
        CancellationToken  cancel
    )
    {
        if (!request.PreferFlight ||
            flight == null)
        {
            return ground != null ?
                       groundPlanner.Plan(ground, links, ToGroundRequest(request), cancel) :
                       NavigationPath.Failed(NavigationMode.Ground, request.Destination, request.DestinationTolerance);
        }

        if (ground == null)
            return flightPlanner.Plan(flight, ToFlightRequest(request), cancel);

        var delta  = request.Destination - request.Start;
        var distSq = delta.LengthSquared();

        if (distSq             <= SHORT_GROUND_DISTANCE_SQ &&
            MathF.Abs(delta.Y) <= SHORT_GROUND_MAX_DY)
        {
            var shortGround = groundPlanner.Plan(ground, links, ToGroundRequest(request), cancel);

            if (shortGround.Status is PathfindStatus.Complete or PathfindStatus.ReachedWithinRange)
                return shortGround;
        }

        var flightPath = TryPlanFlightWithTransitions(ground, flight, request, null, true, cancel);

        if (flightPath.Succeeded)
            return flightPath;

        cancel.ThrowIfCancellationRequested();
        return groundPlanner.Plan(ground, links, ToGroundRequest(request), cancel);
    }

    private NavigationPath PlanUnderwaterToUnderwater
    (
        FlightNavData?     flight,
        HybridQueryRequest request,
        CancellationToken  cancel
    )
    {
        if (!request.AllowDive ||
            flight == null)
            return NavigationPath.Failed(NavigationMode.Flight, request.Destination, request.DestinationTolerance);

        var rawPath = flightPlanner.Plan(flight, ToFlightRequest(request), cancel);
        return rawPath.Succeeded ?
                   ConvertFlightStepsToDive(rawPath) :
                   rawPath;
    }

    private NavigationPath PlanSurfaceToUnderwater
    (
        GroundNavData?     ground,
        FlightNavData?     flight,
        LogicalLinkSet     links,
        DiveLayerData      diveLayer,
        HybridQueryRequest request,
        CancellationToken  cancel
    )
    {
        if (!request.AllowDive ||
            flight == null     ||
            !diveLayer.HasDiveZones)
            return NavigationPath.Failed(NavigationMode.Flight, request.Destination, request.DestinationTolerance);

        if (!TryResolveDiveTransition(diveLayer, request.Destination, request.Start, out var entryPoint, out var exitPoint))
            return NavigationPath.Failed(NavigationMode.Flight, request.Destination, request.DestinationTolerance);

        var underwaterStart = ResolveUnderwaterTransitionPoint(flight, exitPoint);
        var underwaterPath = flightPlanner.Plan
        (
            flight,
            new(underwaterStart, request.Destination, request.DestinationTolerance, request.Avoidance),
            cancel
        );

        if (!underwaterPath.Succeeded)
            return NavigationPath.Failed(NavigationMode.Flight, request.Destination, request.DestinationTolerance);

        cancel.ThrowIfCancellationRequested();

        NavigationPath surfacePath;

        if (request.PreferFlight)
        {
            var approachTarget = entryPoint + new Vector3(0f, DIVE_ENTRY_CLEARANCE_Y, 0f);
            var surfaceRequest = request with
            {
                Destination = approachTarget,
                DestinationTolerance = 1.0f
            };
            surfacePath = ground != null ?
                              TryPlanFlightWithTransitions(ground, flight, surfaceRequest, null, false, cancel) :
                              flightPlanner.Plan(flight, ToFlightRequest(surfaceRequest), cancel);
        }
        else if (ground != null)
        {
            surfacePath = groundPlanner.Plan
            (
                ground,
                links,
                new(request.Start, entryPoint, 1.5f, request.Avoidance, request.ActiveConditionMask),
                cancel
            );
        }
        else
            return NavigationPath.Failed(NavigationMode.Ground, request.Destination, request.DestinationTolerance);

        if (!surfacePath.Succeeded)
            return NavigationPath.Failed(surfacePath.RequestedMode, request.Destination, request.DestinationTolerance);

        var combinedSteps = new List<NavigationStep>(surfacePath.Steps.Count + underwaterPath.Steps.Count + 1);
        combinedSteps.AddRange(surfacePath.Steps);
        combinedSteps.Add(new(NavigationActionKind.EnterDive, entryPoint, underwaterStart, 0f));

        foreach (var step in underwaterPath.Steps)
            combinedSteps.Add
            (
                step with
                {
                    Action = NavigationActionKind.DiveMove
                }
            );

        return new
        (
            underwaterPath.Status,
            request.PreferFlight ?
                NavigationMode.Flight :
                NavigationMode.Ground,
            request.Destination,
            underwaterPath.FinalDestination,
            request.DestinationTolerance,
            combinedSteps
        );
    }

    private NavigationPath PlanUnderwaterToSurface
    (
        GroundNavData?     ground,
        FlightNavData?     flight,
        LogicalLinkSet     links,
        DiveLayerData      diveLayer,
        HybridQueryRequest request,
        CancellationToken  cancel
    )
    {
        if (!request.AllowDive ||
            flight == null     ||
            !diveLayer.HasDiveZones)
            return NavigationPath.Failed(NavigationMode.Flight, request.Destination, request.DestinationTolerance);

        var primaryRef = request.PreferFlight ?
                             request.Start :
                             request.Destination;
        var secondaryRef = request.PreferFlight ?
                               request.Destination :
                               request.Start;

        if (!TryResolveDiveTransition(diveLayer, primaryRef, secondaryRef, out var entryPoint, out var exitPoint))
            return NavigationPath.Failed(NavigationMode.Flight, request.Destination, request.DestinationTolerance);

        var underwaterExit = ResolveUnderwaterTransitionPoint(flight, exitPoint);
        var underwaterPath = flightPlanner.Plan
        (
            flight,
            new(request.Start, underwaterExit, 0.75f, request.Avoidance),
            cancel
        );

        if (!underwaterPath.Succeeded)
            return NavigationPath.Failed(NavigationMode.Flight, request.Destination, request.DestinationTolerance);

        cancel.ThrowIfCancellationRequested();

        var            surfaceStart = entryPoint + new Vector3(0f, 0.5f, 0f);
        NavigationPath surfacePath;

        if (request.PreferFlight)
        {
            var surfaceRequest = request with
            {
                Start = surfaceStart
            };
            surfacePath = ground != null ?
                              TryPlanFlightWithTransitions(ground, flight, surfaceRequest, false, true, cancel) :
                              flightPlanner.Plan(flight, ToFlightRequest(surfaceRequest), cancel);
        }
        else if (ground != null)
        {
            surfacePath = groundPlanner.Plan
            (
                ground,
                links,
                new(surfaceStart, request.Destination, request.DestinationTolerance, request.Avoidance, request.ActiveConditionMask),
                cancel
            );
        }
        else
            return NavigationPath.Failed(NavigationMode.Ground, request.Destination, request.DestinationTolerance);

        if (!surfacePath.Succeeded)
            return NavigationPath.Failed(surfacePath.RequestedMode, request.Destination, request.DestinationTolerance);

        var combinedSteps = new List<NavigationStep>(underwaterPath.Steps.Count + surfacePath.Steps.Count + 1);

        foreach (var step in underwaterPath.Steps)
            combinedSteps.Add
            (
                step with
                {
                    Action = NavigationActionKind.DiveMove
                }
            );

        combinedSteps.Add(new(NavigationActionKind.ExitDive, underwaterExit, surfaceStart, 0f));
        combinedSteps.AddRange(surfacePath.Steps);

        return new
        (
            surfacePath.Status,
            request.PreferFlight ?
                NavigationMode.Flight :
                NavigationMode.Ground,
            request.Destination,
            surfacePath.FinalDestination,
            request.DestinationTolerance,
            combinedSteps
        );
    }

    private static bool TryResolveDiveTransition
    (
        DiveLayerData diveLayer,
        Vector3       primaryRef,
        Vector3       secondaryRef,
        out Vector3   entryPoint,
        out Vector3   exitPoint
    )
    {
        if (diveLayer.TryFindNearestTransition(primaryRef, DIVE_TRANSITION_SEARCH_RADIUS, out entryPoint, out exitPoint))
            return true;

        var midpoint = (primaryRef + secondaryRef) * 0.5f;
        return diveLayer.TryFindNearestTransition(midpoint,     DIVE_TRANSITION_SEARCH_RADIUS, out entryPoint, out exitPoint) ||
               diveLayer.TryFindNearestTransition(secondaryRef, DIVE_TRANSITION_SEARCH_RADIUS, out entryPoint, out exitPoint);
    }

    private Vector3 ResolveUnderwaterTransitionPoint
    (
        FlightNavData flight,
        Vector3       exitPoint
    )
    {
        var candidate = exitPoint - new Vector3(0f, DIVE_EXIT_APPROACH_OFFSET_Y, 0f);

        if (!flight.Volume.IsSolidWorld(candidate))
            return candidate;

        return flightQuery.FindNearestOpenPoint(flight, candidate, OpenProbeHalfExtents) ?? candidate;
    }

    private static NavigationPath ConvertFlightStepsToDive
    (
        NavigationPath rawPath
    )
    {
        var steps = new List<NavigationStep>(rawPath.Steps.Count);

        foreach (var step in rawPath.Steps)
            steps.Add
            (
                step with
                {
                    Action = NavigationActionKind.DiveMove
                }
            );

        return new
        (
            rawPath.Status,
            rawPath.RequestedMode,
            rawPath.RequestedDestination,
            rawPath.FinalDestination,
            rawPath.DestinationTolerance,
            steps
        );
    }

    private NavigationPath TryPlanFlightWithTransitions
    (
        GroundNavData      ground,
        FlightNavData      flight,
        HybridQueryRequest request,
        bool?              needTakeoffOverride,
        bool               allowLand,
        CancellationToken  cancel
    )
    {
        var needTakeoff = needTakeoffOverride ?? groundQuery.IsPointOnMesh(ground, request.Start, 2f);
        var needLand = allowLand &&
                       groundQuery.IsPointOnMesh(ground, request.Destination, 2f);

        var airStart = request.Start;
        var airEnd   = request.Destination;

        if (needTakeoff)
        {
            if (FindCeilingAwareAirPoint(flight, request.Start, TAKEOFF_CLEARANCE_Y) is { } openTakeoff)
                airStart = openTakeoff;
            else
                needTakeoff = false;
        }

        if (needLand)
        {
            if (FindCeilingAwareAirPoint(flight, request.Destination, LAND_APPROACH_Y) is { } openApproach)
                airEnd = openApproach;
            else
                needLand = false;
        }

        cancel.ThrowIfCancellationRequested();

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
            return airResult;

        var combinedSteps = new List<NavigationStep>(airResult.Steps.Count + 2);

        if (needTakeoff &&
            Vector3.DistanceSquared(request.Start, airStart) > 0.04f)
            combinedSteps.Add(new(NavigationActionKind.Takeoff, request.Start, airStart, 0f));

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

    private Vector3? FindCeilingAwareAirPoint
    (
        FlightNavData flight,
        Vector3       groundPoint,
        float         desiredClearanceY
    )
    {
        var volume    = flight.Volume;
        var stepY     = volume.LeafCellHeight;
        var foundOpen = false;
        var bestPoint = Vector3.Zero;

        for (var dy = stepY; dy <= desiredClearanceY + 1e-3f; dy += stepY)
        {
            var candidate = groundPoint + new Vector3(0f, MathF.Min(dy, desiredClearanceY), 0f);

            if (!volume.IsSolidWorld(candidate))
            {
                bestPoint = candidate;
                foundOpen = true;
            }
            else if (foundOpen)
                break;
        }

        if (foundOpen)
            return bestPoint;

        var fallbackProbe = groundPoint + new Vector3(0f, MathF.Min(1.5f, desiredClearanceY), 0f);
        var fallbackPoint = flightQuery.FindNearestOpenPoint(flight, fallbackProbe, OpenProbeHalfExtents);

        if (fallbackPoint is not { } validFallback ||
            validFallback.Y < groundPoint.Y        ||
            !FlightSpatialQuery.CanExitSolidToPoint(volume, groundPoint, validFallback))
            return null;

        return validFallback;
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
