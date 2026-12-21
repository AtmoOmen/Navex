using System.Numerics;
using DotRecast.Core.Numerics;
using DotRecast.Detour;
using Navex.Core.Build.Ground.Enums;
using Navex.Core.Data;
using Navex.Core.Data.Flight;
using Navex.Core.Data.Ground;
using Navex.Core.Extensions;
using Navex.Core.World;

namespace Navex.Core.Query.Hybrid;

public sealed class HybridSpatialQuery
(
    IFlightSpatialQuery flightQuery
) : IHybridSpatialQuery
{
    private const int MAX_QUERY_POLYS = 1024;

    private const float DEFAULT_SEARCH_RADIUS = 5f;

    private const float MEDIUM_SEARCH_RADIUS = 15f;

    private const float MAX_SEARCH_RADIUS = 30f;

    private const float MIN_MAJOR_COMPONENT_AREA = 20f;

    private const float MIN_FLIGHT_LANDING_COMPONENT_AREA = 8f;

    private const float OPEN_SKY_START_OFFSET_Y = 2f;

    private const float OPEN_SKY_CHECK_HEIGHT = 24f;

    private const float FLIGHT_FALLBACK_HALF_EXTENT_XZ = 15f;

    private const float FLIGHT_FALLBACK_HALF_EXTENT_Y = 40f;

    private const float CROSS_MEDIUM_PENALTY = 60f;

    private static readonly DtQueryDefaultFilter GroundAndWaterFilter = new
    (
        (int)(NavmeshPolyFlags.Ground | NavmeshPolyFlags.Water),
        (int)NavmeshPolyFlags.Unreachable,
        []
    );

    private readonly record struct GroundCandidate
    (
        Vector3 Position,
        int     Tier,
        float   Score
    );

    public Vector3? ResolveMapPoint
    (
        NavData              data,
        MapPointQueryRequest request
    )
    {
        ArgumentNullException.ThrowIfNull(data);

        if (!float.IsFinite(request.PositionXZ.X) ||
            !float.IsFinite(request.PositionXZ.Y))
            return null;

        var flight        = data.Flight;
        var refUnderwater = data.Ground?.DiveLayer.IsUnderwater(request.ReferencePosition) == true;
        var useFlightContext = (request.PreferFlight || refUnderwater) &&
                               flight != null;

        if (data.Ground is { } ground)
        {
            var resolved = ResolveOnGround(ground, data.Links, flight, request, useFlightContext);

            if (resolved.HasValue)
                return resolved;
        }

        if (useFlightContext &&
            flight != null)
            return FindFlightColumnPoint(flight, request.PositionXZ, request.ReferencePosition);

        return null;
    }

    private Vector3? ResolveOnGround
    (
        GroundNavData        ground,
        LogicalLinkSet       links,
        FlightNavData?       flight,
        MapPointQueryRequest request,
        bool                 useFlightContext
    )
    {
        var query               = new DtNavMeshQuery(ground.Mesh);
        var connectivity        = ground.Connectivity;
        var reachableComponents = BuildReachableComponents(query, connectivity, links, request.ReferencePosition, request.ActiveConditionMask);
        var playerFlightNodeVal = -1;
        var hasPlayerFlightNode = useFlightContext &&
                                  flight != null   &&
                                  TryFindReferenceFlightNode(flight, request.ReferencePosition, out playerFlightNodeVal);

        var firstRadius = MathF.Max(DEFAULT_SEARCH_RADIUS, request.MinSearchRadius);
        var radii       = BuildSearchRadii(firstRadius);
        var polyBuffer  = new long[MAX_QUERY_POLYS];

        GroundCandidate? fallbackTinyCandidate = null;

        foreach (var radius in radii)
        {
            var best = SearchGroundRadius
            (
                ground.Mesh,
                query,
                connectivity,
                ground.DiveLayer,
                reachableComponents,
                flight,
                useFlightContext,
                hasPlayerFlightNode,
                playerFlightNodeVal,
                request,
                radius,
                polyBuffer
            );

            if (best is not { } candidate)
                continue;

            if (candidate.Tier >= 2)
                return candidate.Position;

            if (fallbackTinyCandidate == null                            ||
                candidate.Tier        > fallbackTinyCandidate.Value.Tier ||
                (candidate.Tier  == fallbackTinyCandidate.Value.Tier &&
                 candidate.Score < fallbackTinyCandidate.Value.Score))
                fallbackTinyCandidate = candidate;
        }

        if (useFlightContext &&
            flight != null)
        {
            if (FindFlightColumnPoint(flight, request.PositionXZ, request.ReferencePosition) is { } airPoint)
                return airPoint;
        }

        return fallbackTinyCandidate?.Position;
    }

    private static GroundCandidate? SearchGroundRadius
    (
        DtNavMesh               mesh,
        DtNavMeshQuery          query,
        GroundConnectivityIndex connectivity,
        DiveLayerData           diveLayer,
        HashSet<int>?           reachableComponents,
        FlightNavData?          flight,
        bool                    useFlightContext,
        bool                    hasPlayerFlightNode,
        int                     playerFlightNode,
        MapPointQueryRequest    request,
        float                   halfExtentXZ,
        long[]                  polyBuffer
    )
    {
        const float CENTER_Y = (WorldBounds.MIN + WorldBounds.MAX) * 0.5f;
        const float HALF_Y   = (WorldBounds.MAX - WorldBounds.MIN) * 0.5f;

        var status = query.QueryPolygons
        (
            new(request.PositionXZ.X, CENTER_Y, request.PositionXZ.Y),
            new(halfExtentXZ, HALF_Y, halfExtentXZ),
            GroundAndWaterFilter,
            polyBuffer,
            out var polyCount,
            polyBuffer.Length
        );

        if (status.Failed() ||
            polyCount == 0)
            return null;

        var probeY        = Math.Clamp(request.ReferencePosition.Y, WorldBounds.MIN, WorldBounds.MAX);
        var probe         = new RcVec3f(request.PositionXZ.X, probeY, request.PositionXZ.Y);
        var refUnderwater = diveLayer.IsUnderwater(request.ReferencePosition);

        GroundCandidate? best = null;

        for (var i = 0; i < polyCount; ++i)
        {
            var polyRef = polyBuffer[i];

            if (query.ClosestPointOnPoly(polyRef, probe, out var closest, out var posOverPoly).Failed())
                continue;

            if (query.GetPolyHeight(polyRef, closest, out var exactY).Succeeded())
                closest.Y = exactY;

            var candidate = closest.ToSystem();
            var dx        = candidate.X - request.PositionXZ.X;
            var dz        = candidate.Z - request.PositionXZ.Y;
            var horizDist = MathF.Sqrt((dx * dx) + (dz * dz));

            if (!posOverPoly &&
                horizDist > halfExtentXZ + 0.5f)
                continue;

            var hasComp = connectivity.TryGetComponent(polyRef, out var componentID, out var componentArea, out _);
            var isReachable = hasComp                     &&
                              reachableComponents != null &&
                              reachableComponents.Contains(componentID);

            var isOpenSky         = false;
            var isFlightConnected = false;

            if (useFlightContext &&
                flight != null)
            {
                isOpenSky = CheckOpenSky(flight.Volume, candidate);

                if (hasPlayerFlightNode)
                {
                    var approachPoint = candidate + new Vector3(0f, OPEN_SKY_START_OFFSET_Y, 0f);
                    isFlightConnected = flight.Graph.TryFindNode(flight.Volume, approachPoint, out var targetNode) &&
                                        flight.Graph.AreConnected(playerFlightNode, targetNode);
                }
            }

            var isLandable = !mesh.GetPolyFlags(polyRef, out var polyFlags).Succeeded() ||
                             (polyFlags & (int)NavmeshPolyFlags.Unlandable) == 0;

            int tier;

            if (isReachable)
                tier = 3;
            else if (useFlightContext    &&
                     hasPlayerFlightNode &&
                     isFlightConnected   &&
                     isLandable          &&
                     componentArea >= MIN_FLIGHT_LANDING_COMPONENT_AREA)
                tier = 2;
            else if (componentArea >= MIN_MAJOR_COMPONENT_AREA)
                tier = 1;
            else
                tier = 0;

            var score = ComputeCandidateScore
            (
                candidate,
                posOverPoly,
                horizDist,
                componentArea,
                request.ReferencePosition.Y,
                useFlightContext,
                isOpenSky,
                hasPlayerFlightNode,
                isFlightConnected
            );

            if (diveLayer.HasDiveZones &&
                diveLayer.IsUnderwater(candidate) != refUnderwater)
                score += CROSS_MEDIUM_PENALTY;

            if (best == null           ||
                tier > best.Value.Tier ||
                (tier  == best.Value.Tier &&
                 score < best.Value.Score))
                best = new(candidate, tier, score);
        }

        return best;
    }

    private static float ComputeCandidateScore
    (
        Vector3 candidate,
        bool    posOverPoly,
        float   horizDist,
        float   componentArea,
        float   referenceY,
        bool    useFlightContext,
        bool    isOpenSky,
        bool    hasPlayerFlightNode,
        bool    isFlightConnected
    )
    {
        var score = posOverPoly ?
                        0f :
                        (horizDist * 3.5f) + 2f;

        var dy = MathF.Abs(candidate.Y - referenceY);

        if (useFlightContext)
        {
            if (!isOpenSky)
                score += 45f;

            if (hasPlayerFlightNode &&
                !isFlightConnected)
                score += 30f;

            score += dy * 0.12f;
        }
        else
            score += dy;

        score -= MathF.Min(componentArea, 200f) * 0.002f;
        return score;
    }

    private static HashSet<int>? BuildReachableComponents
    (
        DtNavMeshQuery          query,
        GroundConnectivityIndex connectivity,
        LogicalLinkSet          links,
        Vector3                 referencePosition,
        uint                    activeConditionMask
    )
    {
        if (!TrySnapReferencePoly(query, referencePosition, out var refPolyRef) ||
            !connectivity.TryGetComponent(refPolyRef, out var refComponentID, out _, out _))
            return null;

        var reachable = new HashSet<int>
        {
            refComponentID
        };

        if (links.Count == 0)
            return reachable;

        var adjacency = new Dictionary<int, List<int>>();

        foreach (var link in links.Links)
        {
            if ((link.ConditionMask & ~activeConditionMask) != 0)
                continue;

            if (!TrySnapReferencePoly(query, link.Start, out var startRef) ||
                !TrySnapReferencePoly(query, link.End,   out var endRef))
                continue;

            if (!connectivity.TryGetComponent(startRef, out var startComp, out _, out _) ||
                !connectivity.TryGetComponent(endRef,   out var endComp,   out _, out _) ||
                startComp == endComp)
                continue;

            AddComponentEdge(adjacency, startComp, endComp);

            if (link.Bidirectional)
                AddComponentEdge(adjacency, endComp, startComp);
        }

        if (adjacency.Count == 0)
            return reachable;

        var queue = new Queue<int>();
        queue.Enqueue(refComponentID);

        while (queue.Count > 0)
        {
            var current = queue.Dequeue();

            if (!adjacency.TryGetValue(current, out var neighbors))
                continue;

            foreach (var next in neighbors)
            {
                if (reachable.Add(next))
                    queue.Enqueue(next);
            }
        }

        return reachable;

        static void AddComponentEdge
        (
            Dictionary<int, List<int>> graph,
            int                        from,
            int                        to
        )
        {
            if (!graph.TryGetValue(from, out var list))
            {
                list        = [];
                graph[from] = list;
            }

            list.Add(to);
        }
    }

    private static bool TrySnapReferencePoly
    (
        DtNavMeshQuery query,
        Vector3        point,
        out long       polyRef
    )
    {
        var recastPt = point.ToRecast();

        var nearStatus = query.FindNearestPoly
        (
            recastPt,
            new(2f, 5f, 2f),
            GroundAndWaterFilter,
            out polyRef,
            out _,
            out _
        );

        if (nearStatus.Succeeded() &&
            polyRef != 0)
            return true;

        var wideStatus = query.FindNearestPoly
        (
            recastPt,
            new(5f, 24f, 5f),
            GroundAndWaterFilter,
            out polyRef,
            out _,
            out _
        );

        return wideStatus.Succeeded() &&
               polyRef != 0;
    }

    private static bool CheckOpenSky
    (
        FlightVolume volume,
        Vector3      groundPoint
    )
    {
        var start = groundPoint + new Vector3(0f, OPEN_SKY_START_OFFSET_Y, 0f);

        if (!volume.TryWorldToVoxel(start, out var vx, out var startVy, out var vz))
            return false;

        var maxCheckY = MathF.Min(volume.BoundsMax.Y - 0.1f, groundPoint.Y + OPEN_SKY_CHECK_HEIGHT);
        var endVy = Math.Clamp
        (
            (int)MathF.Floor((maxCheckY - volume.BoundsMin.Y) * volume.InvLeafCellHeight),
            startVy,
            volume.TotalVoxelsY - 1
        );

        for (var vy = startVy; vy <= endVy; ++vy)
            if (volume.IsSolidVoxel(vx, vy, vz))
                return false;

        return true;
    }

    private static bool TryFindReferenceFlightNode
    (
        FlightNavData flight,
        Vector3       referencePosition,
        out int       nodeIndex
    )
    {
        if (flight.Graph.TryFindNode(flight.Volume, referencePosition, out nodeIndex))
            return true;

        var lifted = referencePosition + new Vector3(0f, OPEN_SKY_START_OFFSET_Y, 0f);
        return flight.Graph.TryFindNode(flight.Volume, lifted, out nodeIndex);
    }

    private Vector3? FindFlightColumnPoint
    (
        FlightNavData flight,
        Vector2       positionXZ,
        Vector3       referencePosition
    )
    {
        var volume        = flight.Volume;
        var probe         = new Vector3(positionXZ.X, Math.Clamp(referencePosition.Y, volume.BoundsMin.Y, volume.BoundsMax.Y), positionXZ.Y);
        var hasPlayerNode = TryFindReferenceFlightNode(flight, referencePosition, out var playerNode);

        if (volume.TryWorldToVoxel(probe, out var vx, out _, out var vz))
        {
            Vector3? bestConnected   = null;
            var      bestConnectedDy = float.MaxValue;
            Vector3? bestOpen        = null;
            var      bestOpenDy      = float.MaxValue;
            var      totalVoxelsY    = volume.TotalVoxelsY;

            for (var vy = 0; vy < totalVoxelsY; ++vy)
            {
                if (volume.IsSolidVoxel(vx, vy, vz))
                    continue;

                var center = volume.VoxelToWorldCenter(vx, vy, vz);
                var dy     = MathF.Abs(center.Y - referencePosition.Y);

                if (dy < bestOpenDy)
                {
                    bestOpenDy = dy;
                    bestOpen   = center;
                }

                if (hasPlayerNode                                          &&
                    dy < bestConnectedDy                                   &&
                    flight.Graph.TryFindNode(volume, center, out var node) &&
                    flight.Graph.AreConnected(playerNode, node))
                {
                    bestConnectedDy = dy;
                    bestConnected   = center;
                }
            }

            if (bestConnected.HasValue)
                return bestConnected;

            if (bestOpen.HasValue)
                return bestOpen;
        }

        return flightQuery.FindNearestOpenPoint
        (
            flight,
            probe,
            new(FLIGHT_FALLBACK_HALF_EXTENT_XZ, FLIGHT_FALLBACK_HALF_EXTENT_Y, FLIGHT_FALLBACK_HALF_EXTENT_XZ)
        );
    }

    private static List<float> BuildSearchRadii
    (
        float firstRadius
    )
    {
        var radii = new List<float>(3)
        {
            firstRadius
        };

        if (firstRadius < MEDIUM_SEARCH_RADIUS)
            radii.Add(MEDIUM_SEARCH_RADIUS);

        if (firstRadius < MAX_SEARCH_RADIUS)
            radii.Add(MAX_SEARCH_RADIUS);

        return radii;
    }
}
