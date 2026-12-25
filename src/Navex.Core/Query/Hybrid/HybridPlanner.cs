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

    private const float SURFACE_CROSSING_SAMPLE_STEP = 2.0f;

    private const float SURFACE_CROSSING_MARGIN_Y = 0.5f;

    private static readonly Vector3 OpenProbeHalfExtents = new(2.5f, 1.5f, 2.5f);

    private static readonly Vector3 UnlandableLandingSearchExtents = new(16f, 8f, 16f);

    private readonly record struct SurfaceCrossing
    (
        int     StepIndex,
        Vector3 UnderwaterPoint,
        Vector3 EntryPoint,
        Vector3 ExitPoint
    );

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
            return NavigationPath.Failed(request.Mode, request.Destination, request.DestinationTolerance);

        cancel.ThrowIfCancellationRequested();

        var ground    = data.Ground;
        var flight    = data.Flight;
        var diveLayer = ground?.DiveLayer ?? DiveLayerData.Empty;

        var startUnderwater = request.StartInDive ?? diveLayer.IsUnderwater(request.Start);
        var endUnderwater   = diveLayer.IsUnderwater(request.Destination);

        if (request.Mode == NavigationMode.Ground)
        {
            return !startUnderwater && ground != null ?
                       groundPlanner.Plan(ground, data.Links, ToGroundRequest(request), cancel) :
                       NavigationPath.Failed(NavigationMode.Ground, request.Destination, request.DestinationTolerance);
        }

        // A submerged interactable may be solid and have no transition cell directly above it.
        // Only infer depth near a valid dive transition, never from altitude alone.
        if (!endUnderwater && request.StartInDive == true && request.AllowDive && flight != null &&
            !diveLayer.TryGetTransitionAt(request.Destination.X, request.Destination.Z, out _, out _) &&
            diveLayer.TryFindNearestTransition(request.Destination, 10f, out _, out var nearbyExit) &&
            Vector2.DistanceSquared(new(nearbyExit.X, nearbyExit.Z), new(request.Destination.X, request.Destination.Z)) <= 100f &&
            request.Destination.Y <= nearbyExit.Y - 3f &&
            flightQuery.FindNearestOpenPoint(flight, request.Destination, new(2f, 1.9f, 2f)) is { } approach &&
            Vector3.DistanceSquared(approach, request.Destination) <= 4f &&
            MathF.Abs(approach.Y - request.Destination.Y) <= 1.9f &&
            flightQuery.IsConnected(flight, request.Start, approach))
        {
            var dive = PlanUnderwaterToUnderwater(flight, data.Links, request with { Destination = approach }, cancel);
            if (dive.Status is PathfindStatus.Complete or PathfindStatus.ReachedWithinRange &&
                dive.Steps.Count > 0 && Vector3.DistanceSquared(dive.FinalDestination, approach) <= 0.0625f)
                return dive with { RequestedDestination = request.Destination };
        }

        return (startUnderwater, endUnderwater) switch
        {
            (true, true)   => PlanUnderwaterToUnderwater(flight, data.Links, request, cancel),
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
        var useFlight           = request.AllowFlight && flight != null;
        var allowGroundFallback = request.Mode == NavigationMode.Hybrid;

        if (!useFlight)
        {
            return allowGroundFallback && ground != null ?
                       WithMode(groundPlanner.Plan(ground, links, ToGroundRequest(request), cancel), request.Mode) :
                       NavigationPath.Failed(request.Mode, request.Destination, request.DestinationTolerance);
        }

        if (ground == null)
            return WithMode(flightPlanner.Plan(flight!, links, ToFlightRequest(request), cancel), request.Mode);

        var delta  = request.Destination - request.Start;
        var distSq = delta.LengthSquared();

        if (allowGroundFallback                               &&
            request.StartInFlight != true                     &&
            distSq                <= SHORT_GROUND_DISTANCE_SQ &&
            MathF.Abs(delta.Y)    <= SHORT_GROUND_MAX_DY)
        {
            var shortGround = groundPlanner.Plan(ground, links, ToGroundRequest(request), cancel);

            if (shortGround.Status is PathfindStatus.Complete or PathfindStatus.ReachedWithinRange)
                return WithMode(shortGround, request.Mode);
        }

        var flightPath = TryPlanFlightWithTransitions(ground, flight!, links, request, null, true, cancel);

        if (flightPath.Succeeded ||
            !allowGroundFallback)
            return WithMode(flightPath, request.Mode);

        cancel.ThrowIfCancellationRequested();
        return WithMode(groundPlanner.Plan(ground, links, ToGroundRequest(request), cancel), request.Mode);
    }

    private NavigationPath PlanUnderwaterToUnderwater
    (
        FlightNavData?     flight,
        LogicalLinkSet     links,
        HybridQueryRequest request,
        CancellationToken  cancel
    )
    {
        if (!request.AllowDive ||
            flight == null)
            return NavigationPath.Failed(request.Mode, request.Destination, request.DestinationTolerance);

        var rawPath = flightPlanner.Plan(flight, links, ToFlightRequest(request), cancel);
        return rawPath.Succeeded ?
                   ConvertFlightStepsToDive(rawPath, request.Mode) :
                   WithMode(rawPath, request.Mode);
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
        var useFlight           = request.AllowFlight;
        var allowGroundFallback = request.Mode == NavigationMode.Hybrid;

        if (flight == null          ||
            !diveLayer.HasDiveZones ||
            (!useFlight && !allowGroundFallback))
            return NavigationPath.Failed(request.Mode, request.Destination, request.DestinationTolerance);

        if (useFlight &&
            TryPlanDirectSurfaceToUnderwater(ground, flight, links, diveLayer, request, cancel, out var directResult))
            return directResult;

        if (!request.AllowDive)
            return NavigationPath.Failed(request.Mode, request.Destination, request.DestinationTolerance);

        if (!TryResolveDiveTransition(diveLayer, request.Destination, request.Start, out var entryPoint, out var exitPoint))
            return NavigationPath.Failed(request.Mode, request.Destination, request.DestinationTolerance);

        var underwaterStart = ResolveUnderwaterTransitionPoint(flight, exitPoint);
        var underwaterPath = flightPlanner.Plan
        (
            flight,
            links,
            new(underwaterStart, request.Destination, request.DestinationTolerance, request.Avoidance, request.ActiveConditionMask),
            cancel
        );

        if (!underwaterPath.Succeeded)
            return NavigationPath.Failed(request.Mode, request.Destination, request.DestinationTolerance);

        cancel.ThrowIfCancellationRequested();

        var surfacePath = NavigationPath.Failed(request.Mode, request.Destination, request.DestinationTolerance);

        if (useFlight)
        {
            var approachTarget = entryPoint + new Vector3(0f, DIVE_ENTRY_CLEARANCE_Y, 0f);
            var surfaceRequest = request with
            {
                Destination = approachTarget,
                DestinationTolerance = 1.0f
            };
            surfacePath = ground != null ?
                              TryPlanFlightWithTransitions(ground, flight, links, surfaceRequest, null, false, cancel) :
                              flightPlanner.Plan(flight, links, ToFlightRequest(surfaceRequest), cancel);
        }

        if (!surfacePath.Succeeded &&
            allowGroundFallback    &&
            ground != null)
        {
            cancel.ThrowIfCancellationRequested();
            surfacePath = groundPlanner.Plan
            (
                ground,
                links,
                new(request.Start, entryPoint, 1.5f, request.Avoidance, request.ActiveConditionMask),
                cancel
            );
        }

        return !surfacePath.Succeeded ?
                   NavigationPath.Failed(request.Mode, request.Destination, request.DestinationTolerance) :
                   CombineSurfaceToUnderwater(surfacePath, underwaterPath, entryPoint, underwaterStart, request);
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
        var useFlight           = request.AllowFlight;
        var allowGroundFallback = request.Mode == NavigationMode.Hybrid;

        if (flight == null          ||
            !diveLayer.HasDiveZones ||
            (!useFlight && !allowGroundFallback))
            return NavigationPath.Failed(request.Mode, request.Destination, request.DestinationTolerance);

        if (useFlight &&
            TryPlanDirectUnderwaterToSurface(ground, flight, links, diveLayer, request, cancel, out var directResult))
            return directResult;

        if (!request.AllowDive)
            return NavigationPath.Failed(request.Mode, request.Destination, request.DestinationTolerance);

        var primaryRef = useFlight ?
                             request.Start :
                             request.Destination;
        var secondaryRef = useFlight ?
                               request.Destination :
                               request.Start;

        if (!TryResolveDiveTransition(diveLayer, primaryRef, secondaryRef, out var entryPoint, out var exitPoint))
            return NavigationPath.Failed(request.Mode, request.Destination, request.DestinationTolerance);

        var underwaterExit = ResolveUnderwaterTransitionPoint(flight, exitPoint);
        var underwaterPath = flightPlanner.Plan
        (
            flight,
            links,
            new(request.Start, underwaterExit, 0.75f, request.Avoidance, request.ActiveConditionMask),
            cancel
        );

        if (!underwaterPath.Succeeded)
            return NavigationPath.Failed(request.Mode, request.Destination, request.DestinationTolerance);

        cancel.ThrowIfCancellationRequested();

        var surfaceStart = entryPoint + new Vector3(0f, 0.5f, 0f);
        var surfacePath  = NavigationPath.Failed(request.Mode, request.Destination, request.DestinationTolerance);

        if (useFlight)
        {
            var surfaceRequest = request with
            {
                Start = surfaceStart
            };
            surfacePath = ground != null ?
                              TryPlanFlightWithTransitions(ground, flight, links, surfaceRequest, false, true, cancel) :
                              flightPlanner.Plan(flight, links, ToFlightRequest(surfaceRequest), cancel);
        }

        if (!surfacePath.Succeeded &&
            allowGroundFallback    &&
            ground != null)
        {
            cancel.ThrowIfCancellationRequested();
            surfacePath = groundPlanner.Plan
            (
                ground,
                links,
                new(surfaceStart, request.Destination, request.DestinationTolerance, request.Avoidance, request.ActiveConditionMask),
                cancel
            );
        }

        return !surfacePath.Succeeded ?
                   NavigationPath.Failed(request.Mode, request.Destination, request.DestinationTolerance) :
                   CombineUnderwaterToSurface(underwaterPath.Steps, surfacePath, underwaterExit, surfaceStart, request);
    }

    private bool TryPlanDirectSurfaceToUnderwater
    (
        GroundNavData?     ground,
        FlightNavData      flight,
        LogicalLinkSet     links,
        DiveLayerData      diveLayer,
        HybridQueryRequest request,
        CancellationToken  cancel,
        out NavigationPath result
    )
    {
        result = null!;

        var directPath = ground != null ?
                             TryPlanFlightWithTransitions(ground, flight, links, request, null, true, cancel) :
                             flightPlanner.Plan(flight, links, ToFlightRequest(request), cancel);

        if (!directPath.Succeeded)
            return false;

        if (!TryFindSurfaceCrossing(directPath.Steps, diveLayer, false, out var crossing))
        {
            result = WithMode(directPath, request.Mode);
            return true;
        }

        if (!request.AllowDive)
        {
            result = NavigationPath.Failed(request.Mode, request.Destination, request.DestinationTolerance);
            return true;
        }

        cancel.ThrowIfCancellationRequested();

        var approachTarget  = crossing.EntryPoint + new Vector3(0f, DIVE_ENTRY_CLEARANCE_Y, 0f);
        var underwaterStart = ResolveUnderwaterTransitionPoint(flight, crossing.ExitPoint);
        var surfaceRequest = request with
        {
            Destination = approachTarget,
            DestinationTolerance = 1.0f
        };
        var surfacePath = ground != null ?
                              TryPlanFlightWithTransitions(ground, flight, links, surfaceRequest, null, false, cancel) :
                              flightPlanner.Plan(flight, links, ToFlightRequest(surfaceRequest), cancel);

        if (!surfacePath.Succeeded)
            return false;

        cancel.ThrowIfCancellationRequested();

        var underwaterPath = flightPlanner.Plan
        (
            flight,
            links,
            new(underwaterStart, request.Destination, request.DestinationTolerance, request.Avoidance, request.ActiveConditionMask),
            cancel
        );

        if (!underwaterPath.Succeeded)
            return false;

        result = CombineSurfaceToUnderwater(surfacePath, underwaterPath, crossing.EntryPoint, underwaterStart, request);
        return true;
    }

    private bool TryPlanDirectUnderwaterToSurface
    (
        GroundNavData?     ground,
        FlightNavData      flight,
        LogicalLinkSet     links,
        DiveLayerData      diveLayer,
        HybridQueryRequest request,
        CancellationToken  cancel,
        out NavigationPath result
    )
    {
        result = null!;

        bool? takeoffOverride = request.StartInDive == true ?
                                    false :
                                    null;
        var directPath = ground != null ?
                             TryPlanFlightWithTransitions(ground, flight, links, request, takeoffOverride, true, cancel) :
                             flightPlanner.Plan(flight, links, ToFlightRequest(request), cancel);

        if (!directPath.Succeeded)
            return false;

        if (!TryFindSurfaceCrossing(directPath.Steps, diveLayer, true, out var crossing))
        {
            if (request.StartInDive == true)
                return false;

            result = WithMode(directPath, request.Mode);
            return true;
        }

        if (!request.AllowDive)
        {
            result = NavigationPath.Failed(request.Mode, request.Destination, request.DestinationTolerance);
            return true;
        }

        cancel.ThrowIfCancellationRequested();

        var underwaterExit = !flight.Volume.IsSolidWorld(crossing.UnderwaterPoint) ?
                                 crossing.UnderwaterPoint :
                                 ResolveUnderwaterTransitionPoint(flight, crossing.ExitPoint);
        var underwaterSteps = BuildUnderwaterPrefixSteps(directPath.Steps, crossing.StepIndex, underwaterExit);

        if (underwaterSteps.Count == 0)
            return false;

        var surfaceStart = crossing.EntryPoint + new Vector3(0f, 0.5f, 0f);
        var surfaceRequest = request with
        {
            Start = surfaceStart
        };
        var surfacePath = ground != null ?
                              TryPlanFlightWithTransitions(ground, flight, links, surfaceRequest, false, true, cancel) :
                              flightPlanner.Plan(flight, links, ToFlightRequest(surfaceRequest), cancel);

        if (!surfacePath.Succeeded)
            return false;

        result = CombineUnderwaterToSurface(underwaterSteps, surfacePath, underwaterExit, surfaceStart, request);
        return true;
    }

    private static bool TryFindSurfaceCrossing
    (
        IReadOnlyList<NavigationStep> steps,
        DiveLayerData                 diveLayer,
        bool                          exitingWater,
        out SurfaceCrossing           crossing
    )
    {
        crossing = default;

        for (var i = 0; i < steps.Count; ++i)
        {
            var step = steps[i];

            if (step.Action is NavigationActionKind.Teleport or NavigationActionKind.ClientPath)
                continue;

            var len = Vector3.Distance(step.Start, step.End);

            if (len <= 1e-3f)
                continue;

            var sampleCount = Math.Max(1, (int)MathF.Ceiling(len / SURFACE_CROSSING_SAMPLE_STEP));
            var prev        = step.Start;

            for (var s = 1; s <= sampleCount; ++s)
            {
                var cur = s == sampleCount ?
                              step.End :
                              Vector3.Lerp(step.Start, step.End, (float)s / sampleCount);
                var hasTrans = diveLayer.TryGetTransitionAt(cur.X,  cur.Z,  out var entryY, out var exitY) ||
                               diveLayer.TryGetTransitionAt(prev.X, prev.Z, out entryY,     out exitY);

                if (hasTrans)
                {
                    var threshold = exitY + SURFACE_CROSSING_MARGIN_Y;
                    var crossed = exitingWater ?
                                      prev.Y <= threshold && cur.Y > threshold :
                                      prev.Y > threshold  && cur.Y <= threshold;

                    if (crossed)
                    {
                        var dy = cur.Y - prev.Y;
                        var t = MathF.Abs(dy) > 1e-4f ?
                                    Math.Clamp((exitY - prev.Y) / dy, 0f, 1f) :
                                    0.5f;
                        var cross = Vector3.Lerp(prev, cur, t);

                        if (diveLayer.TryGetTransitionAt(cross.X, cross.Z, out var cEntryY, out var cExitY))
                        {
                            entryY = cEntryY;
                            exitY  = cExitY;
                        }

                        var targetUnderY = exitY      - DIVE_EXIT_APPROACH_OFFSET_Y;
                        var segDy        = step.End.Y - step.Start.Y;
                        var underPt = cross with
                        {
                            Y = targetUnderY
                        };

                        if (exitingWater                &&
                            step.Start.Y < targetUnderY &&
                            segDy        > 1e-4f)
                        {
                            var segT      = Math.Clamp((targetUnderY - step.Start.Y) / segDy, 0f, 1f);
                            var candidate = Vector3.Lerp(step.Start, step.End, segT);

                            if (diveLayer.TryGetTransitionAt(candidate.X, candidate.Z, out var aEntryY, out var aExitY))
                            {
                                underPt = candidate;
                                entryY  = aEntryY;
                                exitY   = aExitY;
                                cross   = candidate;
                            }
                        }

                        crossing = new
                        (
                            i,
                            underPt,
                            cross with
                            {
                                Y = entryY
                            },
                            cross with
                            {
                                Y = exitY
                            }
                        );
                        return true;
                    }
                }

                prev = cur;
            }
        }

        return false;
    }

    private static List<NavigationStep> BuildUnderwaterPrefixSteps
    (
        IReadOnlyList<NavigationStep> directSteps,
        int                           crossingStepIndex,
        Vector3                       underwaterExit
    )
    {
        var steps = new List<NavigationStep>(crossingStepIndex + 1);

        for (var i = 0; i < crossingStepIndex; ++i)
        {
            var step = directSteps[i];

            if (step.Action == NavigationActionKind.Takeoff)
                continue;

            steps.Add
            (
                step.Action == NavigationActionKind.Fly ?
                    step with
                    {
                        Action = NavigationActionKind.DiveMove
                    } :
                    step
            );
        }

        var crossStart = steps.Count > 0 ?
                             steps[^1].End :
                             directSteps[crossingStepIndex].Start;

        if (Vector3.DistanceSquared(crossStart, underwaterExit) > 0.04f)
            steps.Add(new(NavigationActionKind.DiveMove, crossStart, underwaterExit, 0.75f));
        else if (steps.Count > 0)
        {
            steps[^1] = steps[^1] with
            {
                End = underwaterExit,
                Tolerance = 0.75f
            };
        }

        return steps;
    }

    private static NavigationPath CombineSurfaceToUnderwater
    (
        NavigationPath     surfacePath,
        NavigationPath     underwaterPath,
        Vector3            entryPoint,
        Vector3            underwaterStart,
        HybridQueryRequest request
    )
    {
        var combinedSteps = new List<NavigationStep>(surfacePath.Steps.Count + underwaterPath.Steps.Count + 1);
        combinedSteps.AddRange(surfacePath.Steps);
        combinedSteps.Add(new(NavigationActionKind.EnterDive, entryPoint, underwaterStart, 0f));

        foreach (var step in underwaterPath.Steps)
            combinedSteps.Add
            (
                step.Action == NavigationActionKind.Fly ?
                    step with
                    {
                        Action = NavigationActionKind.DiveMove
                    } :
                    step
            );

        return new
        (
            underwaterPath.Status,
            request.Mode,
            request.Destination,
            underwaterPath.FinalDestination,
            request.DestinationTolerance,
            combinedSteps
        );
    }

    private static NavigationPath CombineUnderwaterToSurface
    (
        IReadOnlyList<NavigationStep> underwaterSteps,
        NavigationPath                surfacePath,
        Vector3                       underwaterExit,
        Vector3                       surfaceStart,
        HybridQueryRequest            request
    )
    {
        var combinedSteps = new List<NavigationStep>(underwaterSteps.Count + surfacePath.Steps.Count + 1);

        foreach (var step in underwaterSteps)
            combinedSteps.Add
            (
                step.Action == NavigationActionKind.Fly ?
                    step with
                    {
                        Action = NavigationActionKind.DiveMove
                    } :
                    step
            );

        combinedSteps.Add(new(NavigationActionKind.ExitDive, underwaterExit, surfaceStart, 0f));
        combinedSteps.AddRange(surfacePath.Steps);

        return new
        (
            surfacePath.Status,
            request.Mode,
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
        NavigationPath rawPath,
        NavigationMode mode
    )
    {
        var steps = new List<NavigationStep>(rawPath.Steps.Count);

        foreach (var step in rawPath.Steps)
            steps.Add
            (
                step.Action == NavigationActionKind.Fly ?
                    step with
                    {
                        Action = NavigationActionKind.DiveMove
                    } :
                    step
            );

        return new
        (
            rawPath.Status,
            mode,
            rawPath.RequestedDestination,
            rawPath.FinalDestination,
            rawPath.DestinationTolerance,
            steps
        );
    }

    private static NavigationPath WithMode
    (
        NavigationPath path,
        NavigationMode mode
    ) =>
        path.RequestedMode == mode ?
            path :
            path with
            {
                RequestedMode = mode
            };

    private NavigationPath TryPlanFlightWithTransitions
    (
        GroundNavData      ground,
        FlightNavData      flight,
        LogicalLinkSet     links,
        HybridQueryRequest request,
        bool?              needTakeoffOverride,
        bool               allowLand,
        CancellationToken  cancel
    )
    {
        var needTakeoff = needTakeoffOverride ??
                          (request.StartInFlight != true &&
                           groundQuery.IsPointOnMesh(ground, request.Start, 2f));
        var             needLand   = false;
        var             landPoint  = request.Destination;
        NavigationPath? groundTail = null;

        if (allowLand)
        {
            if (groundQuery.IsPointLandable(ground, request.Destination, 2f))
            {
                needLand = true;
            }
            else if (groundQuery.IsPointOnMesh(ground, request.Destination, 2f)                                                              &&
                     groundQuery.FindNearestLandablePoint(ground, request.Destination, UnlandableLandingSearchExtents) is { } nearbyLandable &&
                     groundQuery.IsConnected(ground, nearbyLandable, request.Destination))
            {
                var tailPath = groundPlanner.Plan
                (
                    ground,
                    links,
                    new(nearbyLandable, request.Destination, request.DestinationTolerance, request.Avoidance, request.ActiveConditionMask),
                    cancel
                );

                if (tailPath.Succeeded)
                {
                    needLand   = true;
                    landPoint  = nearbyLandable;
                    groundTail = tailPath;
                }
            }
        }

        var airStart = request.Start;
        var airEnd   = landPoint;

        if (needTakeoff)
        {
            if (FindCeilingAwareAirPoint(flight, request.Start, TAKEOFF_CLEARANCE_Y) is { } openTakeoff)
                airStart = openTakeoff;
            else
                needTakeoff = false;
        }

        if (needLand)
        {
            if (FindCeilingAwareAirPoint(flight, landPoint, LAND_APPROACH_Y) is { } openApproach)
                airEnd = openApproach;
            else
            {
                needLand   = false;
                groundTail = null;
                airEnd     = request.Destination;
            }
        }

        cancel.ThrowIfCancellationRequested();

        var airTolerance = needLand ?
                               0f :
                               request.DestinationTolerance;
        var airResult = flightPlanner.Plan
        (
            flight,
            links,
            new(airStart, airEnd, airTolerance, request.Avoidance, request.ActiveConditionMask),
            cancel
        );

        if (!airResult.Succeeded)
            return airResult;

        var tailCount     = groundTail?.Steps.Count ?? 0;
        var combinedSteps = new List<NavigationStep>(airResult.Steps.Count + tailCount + 2);

        if (needTakeoff &&
            Vector3.DistanceSquared(request.Start, airStart) > 0.04f)
            combinedSteps.Add(new(NavigationActionKind.Takeoff, request.Start, airStart, 0f));

        combinedSteps.AddRange(airResult.Steps);

        var finalDestination = airResult.FinalDestination;
        var finalStatus      = airResult.Status;

        if (needLand &&
            airResult.Status == PathfindStatus.Complete)
        {
            if (Vector3.DistanceSquared(finalDestination, landPoint) > 0.04f)
            {
                var landTolerance = groundTail != null ?
                                        0f :
                                        request.DestinationTolerance;
                combinedSteps.Add(new(NavigationActionKind.Land, finalDestination, landPoint, landTolerance));
                finalDestination = landPoint;
            }

            if (groundTail != null)
            {
                combinedSteps.AddRange(groundTail.Steps);
                finalDestination = groundTail.FinalDestination;
                finalStatus      = groundTail.Status;
            }
        }

        return new
        (
            finalStatus,
            request.Mode,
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
            request.Avoidance,
            request.ActiveConditionMask
        );
}
