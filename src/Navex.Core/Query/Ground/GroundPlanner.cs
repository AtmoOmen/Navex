using System.Buffers;
using System.Numerics;
using System.Runtime.InteropServices;
using DotRecast.Core.Numerics;
using DotRecast.Detour;
using Navex.Core.Build.Ground.Enums;
using Navex.Core.Data;
using Navex.Core.Extensions;
using Navex.Core.Navigation.Enums;
using Navex.Core.Plan;

namespace Navex.Core.Query.Ground;

using static DtDetour;

public sealed class GroundPlanner : IGroundPlanner
{
    private readonly record struct OverlayEdge
    (
        long        TargetPolyRef,
        Vector3     EntryPoint,
        Vector3     ExitPoint,
        LogicalLink Link,
        float       Cost
    );

    private struct SearchNode
    {
        public long PolyRef;

        public Vector3 Position;

        public int ParentIndex;

        public OverlayEdge? IncomingOverlay;

        public float G;

        public bool Closed;
    }

    private readonly record struct PathTraceItem
    (
        long         PolyRef,
        OverlayEdge? IncomingOverlay
    );

    public NavigationPath Plan
    (
        GroundNavData      data,
        LogicalLinkSet     links,
        GroundQueryRequest request,
        CancellationToken  cancel = default
    )
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(links);

        if (!request.Start.IsFinite() ||
            !request.Destination.IsFinite())
            return NavigationPath.Failed(NavigationMode.Ground, request.Destination, request.DestinationTolerance);

        cancel.ThrowIfCancellationRequested();

        var mesh  = data.Mesh;
        var query = new DtNavMeshQuery(mesh);

        if (!TrySnapGround(query, request.Start,       out var startRef, out var startPos) ||
            !TrySnapGround(query, request.Destination, out var endRef,   out var endPos))
            return NavigationPath.Failed(NavigationMode.Ground, request.Destination, request.DestinationTolerance);

        var startSys = startPos.ToSystem();
        var endSys   = endPos.ToSystem();

        if (request.DestinationTolerance                    > 0f &&
            Vector3.Distance(startSys, request.Destination) <= request.DestinationTolerance)
        {
            return new
            (
                PathfindStatus.ReachedWithinRange,
                NavigationMode.Ground,
                request.Destination,
                startSys,
                request.DestinationTolerance,
                [new(NavigationActionKind.Walk, startSys, startSys, request.DestinationTolerance)]
            );
        }

        var overlayMap = BuildOverlayAdjacency(query, links, cancel);

        var openSet     = new PriorityQueue<int, float>();
        var nodes       = new List<SearchNode>(512);
        var nodeIndices = new Dictionary<long, int>(512);
        var startH      = Vector3.Distance(startSys, endSys);

        nodes.Add
        (
            new()
            {
                PolyRef     = startRef,
                Position    = startSys,
                ParentIndex = -1,
                G           = 0f
            }
        );
        nodeIndices[startRef] = 0;
        openSet.Enqueue(0, startH);

        var bestNodeIndex  = 0;
        var bestDistToGoal = Vector3.DistanceSquared(startSys, endSys);
        var reachedGoal    = false;
        var iterations     = 0;
        var dequeueCount   = 0;

        while (openSet.Count > 0 &&
               iterations    < MAX_SEARCH_ITERATIONS)
        {
            if ((dequeueCount++ & 255) == 0)
                cancel.ThrowIfCancellationRequested();

            var currentIndex = openSet.Dequeue();
            var nodesSpan    = CollectionsMarshal.AsSpan(nodes);

            if (nodesSpan[currentIndex].Closed)
                continue;

            iterations++;
            nodesSpan[currentIndex].Closed = true;

            var current = nodesSpan[currentIndex];

            if (current.PolyRef == endRef)
            {
                bestNodeIndex = currentIndex;
                reachedGoal   = true;
                break;
            }

            var distSq = Vector3.DistanceSquared(current.Position, endSys);

            if (distSq < bestDistToGoal)
            {
                bestDistToGoal = distSq;
                bestNodeIndex  = currentIndex;
            }

            ExpandPhysicalNeighbors
            (
                mesh,
                query,
                currentIndex,
                current,
                endRef,
                endSys,
                request.Avoidance,
                nodes,
                nodeIndices,
                openSet
            );

            if (overlayMap.TryGetValue(current.PolyRef, out var overlayEdges))
            {
                ExpandOverlayNeighbors
                (
                    currentIndex,
                    current,
                    overlayEdges,
                    endSys,
                    nodes,
                    nodeIndices,
                    openSet
                );
            }
        }

        cancel.ThrowIfCancellationRequested();

        var trace = ReconstructTrace(nodes, bestNodeIndex);
        var targetPos = reachedGoal ?
                            endSys :
                            nodes[bestNodeIndex].Position;
        var steps = BuildSteps
        (
            mesh,
            query,
            startSys,
            targetPos,
            trace,
            request.Avoidance,
            request.DestinationTolerance,
            cancel
        );

        if (steps.Count == 0)
            return NavigationPath.Failed(NavigationMode.Ground, request.Destination, request.DestinationTolerance);

        var finalDest = steps[^1].End;
        var status = ResolveStatus
        (
            reachedGoal,
            finalDest,
            request.Destination,
            request.DestinationTolerance
        );

        return new
        (
            status,
            NavigationMode.Ground,
            request.Destination,
            finalDest,
            request.DestinationTolerance,
            steps
        );
    }

    private static void ExpandPhysicalNeighbors
    (
        DtNavMesh                 mesh,
        DtNavMeshQuery            query,
        int                       currentIndex,
        SearchNode                current,
        long                      endRef,
        Vector3                   endPos,
        AvoidanceConstraint?      avoidance,
        List<SearchNode>          nodes,
        Dictionary<long, int>     nodeIndices,
        PriorityQueue<int, float> openSet
    )
    {
        var parentPolyRef = current.ParentIndex >= 0 ?
                                nodes[current.ParentIndex].PolyRef :
                                0;

        mesh.GetTileAndPolyByRefUnsafe(current.PolyRef, out var tile, out var poly);

        for (var linkIdx = poly.firstLink; linkIdx != DT_NULL_LINK; linkIdx = tile.links[linkIdx].next)
        {
            var neighborRef = tile.links[linkIdx].refs;

            if (neighborRef == 0 ||
                neighborRef == parentPolyRef)
                continue;

            mesh.GetTileAndPolyByRefUnsafe(neighborRef, out var nextTile, out var nextPoly);

            if (!TraversableFilter.PassFilter(neighborRef, nextTile, nextPoly))
                continue;

            if (!TryGetTransitionPosition(query, current.PolyRef, neighborRef, current.Position, endPos, out var nextPos))
                continue;

            var nextArea   = (NavmeshArea)nextPoly.GetArea();
            var areaWeight = GetAreaCostWeight(nextArea);
            var stepCost   = (Vector3.Distance(current.Position, nextPos) * areaWeight) + GetAreaFixedPenalty(nextArea);
            var avoidCost  = ComputeAvoidancePenalty(current.Position, nextPos, avoidance);
            var tentativeG = current.G + stepCost + avoidCost;

            float f;

            if (neighborRef == endRef)
            {
                tentativeG += Vector3.Distance(nextPos, endPos) * areaWeight;
                f          =  tentativeG;
            }
            else
                f = tentativeG + Vector3.Distance(nextPos, endPos);

            if (nodeIndices.TryGetValue(neighborRef, out var existingIndex))
            {
                var nodesSpan = CollectionsMarshal.AsSpan(nodes);

                if (tentativeG + REOPEN_EPSILON >= nodesSpan[existingIndex].G)
                    continue;

                nodesSpan[existingIndex].Position        = nextPos;
                nodesSpan[existingIndex].ParentIndex     = currentIndex;
                nodesSpan[existingIndex].IncomingOverlay = null;
                nodesSpan[existingIndex].G               = tentativeG;
                nodesSpan[existingIndex].Closed          = false;
                openSet.Enqueue(existingIndex, f);
            }
            else
            {
                var newIndex = nodes.Count;
                nodes.Add
                (
                    new()
                    {
                        PolyRef     = neighborRef,
                        Position    = nextPos,
                        ParentIndex = currentIndex,
                        G           = tentativeG
                    }
                );
                nodeIndices[neighborRef] = newIndex;
                openSet.Enqueue(newIndex, f);
            }
        }
    }

    private static void ExpandOverlayNeighbors
    (
        int                       currentIndex,
        SearchNode                current,
        List<OverlayEdge>         edges,
        Vector3                   endPos,
        List<SearchNode>          nodes,
        Dictionary<long, int>     nodeIndices,
        PriorityQueue<int, float> openSet
    )
    {
        foreach (var edge in edges)
        {
            var approachCost = Vector3.Distance(current.Position, edge.EntryPoint);
            var tentativeG   = current.G  + approachCost + edge.Cost;
            var f            = tentativeG + Vector3.Distance(edge.ExitPoint, endPos);

            if (nodeIndices.TryGetValue(edge.TargetPolyRef, out var existingIndex))
            {
                var nodesSpan = CollectionsMarshal.AsSpan(nodes);

                if (tentativeG + REOPEN_EPSILON >= nodesSpan[existingIndex].G)
                    continue;

                nodesSpan[existingIndex].Position        = edge.ExitPoint;
                nodesSpan[existingIndex].ParentIndex     = currentIndex;
                nodesSpan[existingIndex].IncomingOverlay = edge;
                nodesSpan[existingIndex].G               = tentativeG;
                nodesSpan[existingIndex].Closed          = false;
                openSet.Enqueue(existingIndex, f);
            }
            else
            {
                var newIndex = nodes.Count;
                nodes.Add
                (
                    new()
                    {
                        PolyRef         = edge.TargetPolyRef,
                        Position        = edge.ExitPoint,
                        ParentIndex     = currentIndex,
                        IncomingOverlay = edge,
                        G               = tentativeG
                    }
                );
                nodeIndices[edge.TargetPolyRef] = newIndex;
                openSet.Enqueue(newIndex, f);
            }
        }
    }

    private static Dictionary<long, List<OverlayEdge>> BuildOverlayAdjacency
    (
        DtNavMeshQuery    query,
        LogicalLinkSet    links,
        CancellationToken cancel
    )
    {
        var map = new Dictionary<long, List<OverlayEdge>>();

        if (links.Count == 0)
            return map;

        var checkedCount = 0;

        foreach (var link in links.Links)
        {
            if ((checkedCount++ & 63) == 0)
                cancel.ThrowIfCancellationRequested();

            if ((link.Domains & NavigationDomainMask.Ground) == 0)
                continue;

            if (!TrySnapGround(query, link.Start, out var startRef, out var startPt) ||
                !TrySnapGround(query, link.End,   out var endRef,   out var endPt))
                continue;

            var startSys = startPt.ToSystem();
            var endSys   = endPt.ToSystem();
            var cost     = MathF.Max(0.01f, link.EstimateCost());

            AddEdge(map, startRef, new(endRef, startSys, endSys, link, cost));

            if (link.Bidirectional)
                AddEdge(map, endRef, new(startRef, endSys, startSys, link, cost));
        }

        return map;

        static void AddEdge
        (
            Dictionary<long, List<OverlayEdge>> target,
            long                                fromRef,
            OverlayEdge                         edge
        )
        {
            if (!target.TryGetValue(fromRef, out var list))
            {
                list            = [];
                target[fromRef] = list;
            }

            list.Add(edge);
        }
    }

    private static List<PathTraceItem> ReconstructTrace
    (
        List<SearchNode> nodes,
        int              goalIndex
    )
    {
        var trace         = new List<PathTraceItem>();
        var currIndex     = goalIndex;
        var maxTraceSteps = nodes.Count + 1;

        while (currIndex   >= 0 &&
               trace.Count < maxTraceSteps)
        {
            var curr = nodes[currIndex];
            trace.Add(new(curr.PolyRef, curr.IncomingOverlay));
            currIndex = curr.ParentIndex;
        }

        trace.Reverse();
        return trace;
    }

    private static List<NavigationStep> BuildSteps
    (
        DtNavMesh            mesh,
        DtNavMeshQuery       query,
        Vector3              startPos,
        Vector3              endPos,
        List<PathTraceItem>  trace,
        AvoidanceConstraint? avoidance,
        float                destinationTolerance,
        CancellationToken    cancel
    )
    {
        var steps        = new List<NavigationStep>();
        var corridor     = new List<long>();
        var segmentStart = startPos;

        foreach (var item in trace)
        {
            cancel.ThrowIfCancellationRequested();

            if (item.IncomingOverlay is { } overlay)
            {
                if (corridor.Count > 0)
                {
                    AppendCorridorSteps(mesh, query, segmentStart, overlay.EntryPoint, corridor, avoidance, 0f, steps);
                    corridor.Clear();
                }

                steps.Add
                (
                    new
                    (
                        MapLogicalAction(overlay.Link.Kind),
                        overlay.EntryPoint,
                        overlay.ExitPoint,
                        0f,
                        overlay.Link.ID
                    )
                );

                segmentStart = overlay.ExitPoint;
            }

            corridor.Add(item.PolyRef);
        }

        if (corridor.Count > 0)
            AppendCorridorSteps(mesh, query, segmentStart, endPos, corridor, avoidance, destinationTolerance, steps);

        return steps;
    }

    private static void AppendCorridorSteps
    (
        DtNavMesh            mesh,
        DtNavMeshQuery       query,
        Vector3              startPos,
        Vector3              endPos,
        List<long>           corridor,
        AvoidanceConstraint? avoidance,
        float                finalTolerance,
        List<NavigationStep> steps
    )
    {
        var straightPath = new DtStraightPath[MAX_STRAIGHT_PATH_POINTS];
        var status = query.FindStraightPath
        (
            startPos.ToRecast(),
            endPos.ToRecast(),
            CollectionsMarshal.AsSpan(corridor),
            corridor.Count,
            straightPath,
            out var count,
            straightPath.Length,
            DtStraightPathOptions.DT_STRAIGHTPATH_AREA_CROSSINGS
        );

        if (status.Failed() ||
            count <= 0)
        {
            if (Vector3.DistanceSquared(startPos, endPos) > MIN_STEP_DISTANCE_SQ)
                steps.Add(new(NavigationActionKind.Walk, startPos, endPos, finalTolerance));

            return;
        }

        var rayBuffer = ArrayPool<long>.Shared.Rent(RAYCAST_MAX_PATH);

        try
        {
            var i = 0;

            while (i < count - 1)
            {
                if (!IsPureGroundWalk(mesh, straightPath[i].refs))
                {
                    AppendSingleStep(mesh, straightPath[i], straightPath[i + 1], i + 1 == count - 1, finalTolerance, steps);
                    i++;
                    continue;
                }

                var runEnd = i + 1;

                while (runEnd < count - 1 &&
                       IsPureGroundWalk(mesh, straightPath[runEnd].refs))
                    runEnd++;

                if (runEnd - i <= 1)
                {
                    AppendSingleStep(mesh, straightPath[i], straightPath[i + 1], i + 1 == count - 1, finalTolerance, steps);
                    i++;
                    continue;
                }

                var anchor = i;

                while (anchor < runEnd)
                {
                    var nextIndex = anchor + 1;

                    for (var candidate = runEnd; candidate >= anchor + 2; --candidate)
                    {
                        if (!CanDirectWalk(query, straightPath[anchor].refs, straightPath[anchor].pos, straightPath[candidate].pos, avoidance, rayBuffer))
                            continue;

                        nextIndex = candidate;
                        break;
                    }

                    AppendSingleStep(mesh, straightPath[anchor], straightPath[nextIndex], nextIndex == count - 1, finalTolerance, steps);
                    anchor = nextIndex;
                }

                i = runEnd;
            }
        }
        finally
        {
            ArrayPool<long>.Shared.Return(rayBuffer);
        }
    }

    private static void AppendSingleStep
    (
        DtNavMesh            mesh,
        DtStraightPath       from,
        DtStraightPath       to,
        bool                 isLast,
        float                finalTolerance,
        List<NavigationStep> steps
    )
    {
        var fromPos = from.pos.ToSystem();
        var toPos   = to.pos.ToSystem();

        if (Vector3.DistanceSquared(fromPos, toPos) <= MIN_STEP_DISTANCE_SQ)
            return;

        var action = ResolveStepAction(mesh, from.refs);
        var tolerance = isLast ?
                            finalTolerance :
                            0f;
        steps.Add(new(action, fromPos, toPos, tolerance));
    }

    private static bool IsPureGroundWalk
    (
        DtNavMesh mesh,
        long      polyRef
    )
    {
        if (polyRef == 0)
            return false;

        mesh.GetTileAndPolyByRefUnsafe(polyRef, out _, out var poly);
        return poly.GetPolyType() != DtPolyTypes.DT_POLYTYPE_OFFMESH_CONNECTION &&
               (NavmeshArea)poly.GetArea() is NavmeshArea.Ground or NavmeshArea.UnlandableGround;
    }

    private static bool CanDirectWalk
    (
        DtNavMeshQuery       query,
        long                 startRef,
        RcVec3f              startPos,
        RcVec3f              endPos,
        AvoidanceConstraint? avoidance,
        long[]               rayBuffer
    )
    {
        if (avoidance is { IsActive: true } &&
            ComputeAvoidancePenalty(startPos.ToSystem(), endPos.ToSystem(), avoidance) > 0f)
            return false;

        var hit = new DtRaycastHit
        {
            path    = rayBuffer,
            maxPath = rayBuffer.Length
        };
        var status = query.Raycast(startRef, startPos, endPos, GroundOnlyFilter, 0, ref hit, 0);

        if (status.Failed()    ||
            hit.t         < 1f ||
            hit.pathCount <= 0)
            return false;

        var lastPolyRef = rayBuffer[hit.pathCount - 1];

        if (query.GetPolyHeight(lastPolyRef, endPos, out var resolvedY).Failed())
            return false;

        return MathF.Abs(resolvedY - endPos.Y) <= RAYCAST_MAX_END_DY;
    }

    private static NavigationActionKind ResolveStepAction
    (
        DtNavMesh mesh,
        long      polyRef
    )
    {
        if (polyRef == 0)
            return NavigationActionKind.Walk;

        mesh.GetTileAndPolyByRefUnsafe(polyRef, out _, out var poly);
        return (NavmeshArea)poly.GetArea() switch
        {
            NavmeshArea.GeneratedUpwardJump => NavigationActionKind.Jump,
            NavmeshArea.GeneratedDropDown   => NavigationActionKind.Drop,
            NavmeshArea.Teleport            => NavigationActionKind.Teleport,
            NavmeshArea.ClientPath          => NavigationActionKind.ClientPath,
            _                               => NavigationActionKind.Walk
        };
    }

    private static NavigationActionKind MapLogicalAction
    (
        LogicalLinkKind kind
    ) =>
        kind switch
        {
            LogicalLinkKind.Teleport   => NavigationActionKind.Teleport,
            LogicalLinkKind.ClientPath => NavigationActionKind.ClientPath,
            LogicalLinkKind.Jump       => NavigationActionKind.Jump,
            LogicalLinkKind.Drop       => NavigationActionKind.Drop,
            _                          => NavigationActionKind.Walk
        };

    private static float GetAreaCostWeight
    (
        NavmeshArea area
    ) =>
        area switch
        {
            NavmeshArea.Ground              => 1.0f,
            NavmeshArea.Water               => 3.5f,
            NavmeshArea.GeneratedDropDown   => 1.25f,
            NavmeshArea.GeneratedUpwardJump => 1.50f,
            NavmeshArea.Shortcut            => 1.15f,
            _                               => 1.0f
        };

    private static float GetAreaFixedPenalty
    (
        NavmeshArea area
    ) =>
        area switch
        {
            NavmeshArea.Water               => 4.0f,
            NavmeshArea.GeneratedDropDown   => 2.0f,
            NavmeshArea.GeneratedUpwardJump => 12.0f,
            _                               => 0f
        };

    private static float ComputeAvoidancePenalty
    (
        Vector3              a,
        Vector3              b,
        AvoidanceConstraint? avoidance
    )
    {
        if (avoidance is not { IsActive: true } avoid)
            return 0f;

        var ab    = b - a;
        var lenSq = ab.LengthSquared();
        var t = lenSq > 1e-6f ?
                    Math.Clamp(Vector3.Dot(avoid.Center - a, ab) / lenSq, 0f, 1f) :
                    0f;
        var closest = a + (ab * t);
        var dist    = Vector3.Distance(closest, avoid.Center);

        if (dist >= avoid.Radius)
            return 0f;

        var depth = avoid.Radius - dist;
        return depth * AVOIDANCE_PENALTY_SCALE;
    }

    private static bool TryGetTransitionPosition
    (
        DtNavMeshQuery query,
        long           fromRef,
        long           toRef,
        Vector3        fromPos,
        Vector3        targetPos,
        out Vector3    position
    )
    {
        position = Vector3.Zero;

        if (query.GetPortalPoints(fromRef, toRef, out var left, out var right, out _, out _).Failed())
            return false;

        var t = 0.5f;

        if (DtUtils.IntersectSegSeg2D(fromPos.ToRecast(), targetPos.ToRecast(), left, right, out _, out var t2))
            t = Math.Clamp(t2, PORTAL_INTERSECT_MIN_T, PORTAL_INTERSECT_MAX_T);

        position = RcVec3f.Lerp(left, right, t).ToSystem();
        return true;
    }

    private static bool TrySnapGround
    (
        DtNavMeshQuery query,
        Vector3        point,
        out long       polyRef,
        out RcVec3f    nearestPt
    )
    {
        var recastPt = point.ToRecast();

        var nearStatus = query.FindNearestPoly
        (
            recastPt,
            new(2f, 5f, 2f),
            GroundSnapFilter,
            out polyRef,
            out nearestPt,
            out _
        );

        if (nearStatus.Succeeded() &&
            polyRef != 0)
            return true;

        var wideStatus = query.FindNearestPoly
        (
            recastPt,
            new(5f, 32f, 5f),
            GroundSnapFilter,
            out polyRef,
            out nearestPt,
            out _
        );

        return wideStatus.Succeeded() && polyRef != 0;
    }

    private static PathfindStatus ResolveStatus
    (
        bool    reachedGoal,
        Vector3 finalDestination,
        Vector3 requestedDestination,
        float   tolerance
    )
    {
        if (reachedGoal)
            return PathfindStatus.Complete;

        if (tolerance                                                > 0f &&
            Vector3.Distance(finalDestination, requestedDestination) <= tolerance)
            return PathfindStatus.ReachedWithinRange;

        return PathfindStatus.Partial;
    }

    #region 常量

    private const int MAX_SEARCH_ITERATIONS = 262144;

    private const int MAX_STRAIGHT_PATH_POINTS = 2048;

    private const int RAYCAST_MAX_PATH = 512;

    private const float AVOIDANCE_PENALTY_SCALE = 8f;

    private const float REOPEN_EPSILON = 1e-3f;

    private const float PORTAL_INTERSECT_MIN_T = 0.1f;

    private const float PORTAL_INTERSECT_MAX_T = 0.9f;

    private const float MIN_STEP_DISTANCE_SQ = 1e-4f;

    private const float RAYCAST_MAX_END_DY = 0.5f;

    private static readonly DtQueryDefaultFilter GroundSnapFilter = new
    (
        (int)(NavmeshPolyFlags.Ground | NavmeshPolyFlags.Water),
        (int)NavmeshPolyFlags.Unreachable,
        []
    );

    private static readonly DtQueryDefaultFilter GroundOnlyFilter = new
    (
        (int)NavmeshPolyFlags.Ground,
        (int)NavmeshPolyFlags.Unreachable,
        []
    );

    private static readonly DtQueryDefaultFilter TraversableFilter = new
    (
        (int)NavmeshPolyFlags.AllTraversable,
        (int)NavmeshPolyFlags.Unreachable,
        []
    );

    #endregion
}
