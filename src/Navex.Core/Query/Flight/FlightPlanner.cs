using System.Numerics;
using Navex.Core.Data;
using Navex.Core.Data.Flight;
using Navex.Core.Navigation.Enums;
using Navex.Core.Plan;

namespace Navex.Core.Query.Flight;

public sealed class FlightPlanner : IFlightPlanner
{
    private const int MAX_HIGH_LEVEL_ITERATIONS = 32768;

    private const int MAX_LOCAL_VOXEL_ITERATIONS = 16384;

    private const int LOCAL_SEARCH_MARGIN_VOXELS = 16;

    private const float AVOIDANCE_PENALTY_SCALE = 12f;

    private static readonly Vector3 SnapHalfExtents = new(8f, 12f, 8f);

    private static readonly int[] NeighborDX = [1, -1, 0, 0, 0, 0];
    private static readonly int[] NeighborDY = [0, 0, 1, -1, 0, 0];
    private static readonly int[] NeighborDZ = [0, 0, 0, 0, 1, -1];

    private readonly record struct VoxelCoord
    (
        int X,
        int Y,
        int Z
    );

    private sealed class HighLevelNode
    (
        int     parentNodeIndex,
        Vector3 incomingPortalPoint,
        float   g
    )
    {
        public int ParentNodeIndex { get; set; } = parentNodeIndex;

        public Vector3 IncomingPortalPoint { get; set; } = incomingPortalPoint;

        public float G { get; set; } = g;

        public bool Closed { get; set; }
    }

    private sealed class LocalVoxelNode
    (
        VoxelCoord parent,
        bool       hasParent,
        float      g
    )
    {
        public VoxelCoord Parent { get; set; } = parent;

        public bool HasParent { get; set; } = hasParent;

        public float G { get; set; } = g;

        public bool Closed { get; set; }
    }

    public NavigationPath Plan
    (
        FlightNavData      data,
        FlightQueryRequest request,
        CancellationToken  cancel = default
    )
    {
        ArgumentNullException.ThrowIfNull(data);

        var volume = data.Volume;
        var graph  = data.Graph;

        var startOpt = FlightSpatialQuery.FindNearestOpenPoint(volume, request.Start,       SnapHalfExtents);
        var endOpt   = FlightSpatialQuery.FindNearestOpenPoint(volume, request.Destination, SnapHalfExtents);

        if (startOpt is not { } start ||
            endOpt is not { } end)
        {
            return NavigationPath.Failed(NavigationMode.Flight, request.Destination, request.DestinationTolerance);
        }

        if (request.DestinationTolerance                 > 0f &&
            Vector3.Distance(start, request.Destination) <= request.DestinationTolerance)
        {
            return new
            (
                PathfindStatus.ReachedWithinRange,
                NavigationMode.Flight,
                request.Destination,
                start,
                request.DestinationTolerance,
                [new(NavigationActionKind.Fly, start, start, request.DestinationTolerance)]
            );
        }

        if (FlightSpatialQuery.HasLineOfSight(volume, start, end, request.Avoidance))
        {
            return BuildResult(start, end, request.Destination, request.DestinationTolerance, [start, end], true);
        }

        if (!graph.TryFindNode(volume, start, out var startNode) ||
            !graph.TryFindNode(volume, end,   out var endNode)   ||
            !graph.AreConnected(startNode, endNode))
        {
            return NavigationPath.Failed(NavigationMode.Flight, request.Destination, request.DestinationTolerance);
        }

        var anchors = FindHighLevelAnchors(volume, graph, start, end, startNode, endNode, request.Avoidance, cancel);

        if (anchors.Count < 2)
        {
            return NavigationPath.Failed(NavigationMode.Flight, request.Destination, request.DestinationTolerance);
        }

        var rawWaypoints = new List<Vector3>(anchors.Count * 4)
        {
            anchors[0]
        };

        var fullyConnected = true;

        for (var i = 0; i < anchors.Count - 1; ++i)
        {
            cancel.ThrowIfCancellationRequested();

            var segStart = anchors[i];
            var segEnd   = anchors[i + 1];

            if (FlightSpatialQuery.HasLineOfSight(volume, segStart, segEnd, request.Avoidance))
            {
                AppendWaypoint(rawWaypoints, segEnd);
                continue;
            }

            if (TryFindLocalVoxelPath(volume, segStart, segEnd, request.Avoidance, cancel, out var localPath))
            {
                foreach (var pt in localPath)
                {
                    AppendWaypoint(rawWaypoints, pt);
                }
            }
            else
            {
                fullyConnected = false;
                break;
            }
        }

        var smoothed = SmoothByLineOfSight(volume, rawWaypoints, request.Avoidance, cancel);

        return smoothed.Count < 2 ?
                   NavigationPath.Failed(NavigationMode.Flight, request.Destination, request.DestinationTolerance) :
                   BuildResult(start, smoothed[^1], request.Destination, request.DestinationTolerance, smoothed, fullyConnected);
    }

    private static List<Vector3> FindHighLevelAnchors
    (
        FlightVolume         volume,
        FlightGraph          graph,
        Vector3              start,
        Vector3              end,
        int                  startNode,
        int                  endNode,
        AvoidanceConstraint? avoidance,
        CancellationToken    cancel
    )
    {
        if (startNode == endNode)
        {
            return [start, end];
        }

        var openSet = new PriorityQueue<int, float>();
        var nodes = new Dictionary<int, HighLevelNode>(256)
        {
            [startNode] = new(FlightGraph.NO_NODE, start, 0f)
        };
        var startH = Vector3.Distance(graph.Nodes[startNode].Center, end);
        openSet.Enqueue(startNode, startH);

        var reached    = false;
        var iterations = 0;

        while (openSet.Count > 0 &&
               iterations    < MAX_HIGH_LEVEL_ITERATIONS)
        {
            if ((iterations & 255) == 0)
            {
                cancel.ThrowIfCancellationRequested();
            }

            iterations++;

            var currentIdx = openSet.Dequeue();
            var current    = nodes[currentIdx];

            if (current.Closed)
            {
                continue;
            }

            current.Closed = true;

            if (currentIdx == endNode)
            {
                reached = true;
                break;
            }

            var portals = graph.GetPortals(currentIdx);

            foreach (ref readonly var portal in portals)
            {
                var nextIdx = portal.TargetNodeIndex;

                if (nodes.TryGetValue(nextIdx, out var existing) &&
                    existing.Closed)
                {
                    continue;
                }

                var avoidPenalty = ComputeAvoidancePenalty(current.IncomingPortalPoint, portal.PortalPoint, avoidance);
                var tentativeG   = current.G + portal.Cost + avoidPenalty;

                if (existing   != null &&
                    tentativeG >= existing.G)
                {
                    continue;
                }

                var f = tentativeG + Vector3.Distance(graph.Nodes[nextIdx].Center, end);

                if (existing == null)
                {
                    nodes[nextIdx] = new(currentIdx, portal.PortalPoint, tentativeG);
                }
                else
                {
                    existing.ParentNodeIndex     = currentIdx;
                    existing.IncomingPortalPoint = portal.PortalPoint;
                    existing.G                   = tentativeG;
                }

                openSet.Enqueue(nextIdx, f);
            }
        }

        if (!reached)
        {
            return [];
        }

        var portalPoints = new List<Vector3>();
        var cursor       = endNode;

        while (cursor != startNode &&
               cursor != FlightGraph.NO_NODE)
        {
            var node     = nodes[cursor];
            var portalPt = node.IncomingPortalPoint;
            var openPt   = FlightSpatialQuery.FindNearestOpenPoint(volume, portalPt, new(4f, 4f, 4f)) ?? portalPt;
            portalPoints.Add(openPt);
            cursor = node.ParentNodeIndex;
        }

        portalPoints.Reverse();

        var anchors = new List<Vector3>(portalPoints.Count + 2)
        {
            start
        };
        anchors.AddRange(portalPoints);
        anchors.Add(end);
        return anchors;
    }

    private static bool TryFindLocalVoxelPath
    (
        FlightVolume         volume,
        Vector3              start,
        Vector3              end,
        AvoidanceConstraint? avoidance,
        CancellationToken    cancel,
        out List<Vector3>    path
    )
    {
        path = [];

        if (!volume.TryWorldToVoxel(start, out var sx, out var sy, out var sz) ||
            !volume.TryWorldToVoxel(end,   out var ex, out var ey, out var ez))
        {
            return false;
        }

        var startCoord = new VoxelCoord(sx, sy, sz);
        var endCoord   = new VoxelCoord(ex, ey, ez);

        var minX = Math.Max(0, Math.Min(sx, ex) - LOCAL_SEARCH_MARGIN_VOXELS);
        var maxX = Math.Min(volume.TotalVoxelsX - 1, Math.Max(sx, ex) + LOCAL_SEARCH_MARGIN_VOXELS);
        var minY = Math.Max(0, Math.Min(sy, ey) - LOCAL_SEARCH_MARGIN_VOXELS);
        var maxY = Math.Min(volume.TotalVoxelsY - 1, Math.Max(sy, ey) + LOCAL_SEARCH_MARGIN_VOXELS);
        var minZ = Math.Max(0, Math.Min(sz, ez) - LOCAL_SEARCH_MARGIN_VOXELS);
        var maxZ = Math.Min(volume.TotalVoxelsZ - 1, Math.Max(sz, ez) + LOCAL_SEARCH_MARGIN_VOXELS);

        var openSet = new PriorityQueue<VoxelCoord, float>();
        var nodes = new Dictionary<VoxelCoord, LocalVoxelNode>(1024)
        {
            [startCoord] = new(default, false, 0f)
        };
        openSet.Enqueue(startCoord, Heuristic(startCoord, endCoord, volume));

        var reached    = false;
        var iterations = 0;

        while (openSet.Count > 0 &&
               iterations    < MAX_LOCAL_VOXEL_ITERATIONS)
        {
            if ((iterations & 255) == 0)
            {
                cancel.ThrowIfCancellationRequested();
            }

            iterations++;

            var currentCoord = openSet.Dequeue();
            var current      = nodes[currentCoord];

            if (current.Closed)
            {
                continue;
            }

            current.Closed = true;

            if (currentCoord == endCoord)
            {
                reached = true;
                break;
            }

            var currentPos = volume.VoxelToWorldCenter(currentCoord.X, currentCoord.Y, currentCoord.Z);

            for (var dir = 0; dir < 6; ++dir)
            {
                var nx = currentCoord.X + NeighborDX[dir];
                var ny = currentCoord.Y + NeighborDY[dir];
                var nz = currentCoord.Z + NeighborDZ[dir];

                if (nx < minX ||
                    nx > maxX ||
                    ny < minY ||
                    ny > maxY ||
                    nz < minZ ||
                    nz > maxZ)
                {
                    continue;
                }

                if (volume.IsSolidVoxel(nx, ny, nz))
                {
                    continue;
                }

                var nextCoord = new VoxelCoord(nx, ny, nz);

                if (nodes.TryGetValue(nextCoord, out var existing) &&
                    existing.Closed)
                {
                    continue;
                }

                var stepDist = NeighborDY[dir] != 0 ?
                                   volume.LeafCellHeight :
                                   volume.LeafCellSize;
                var nextPos      = volume.VoxelToWorldCenter(nx, ny, nz);
                var avoidPenalty = ComputeAvoidancePenalty(currentPos, nextPos, avoidance);
                var tentativeG   = current.G + stepDist + avoidPenalty;

                if (existing   != null &&
                    tentativeG >= existing.G)
                {
                    continue;
                }

                var f = tentativeG + Heuristic(nextCoord, endCoord, volume);

                if (existing == null)
                {
                    nodes[nextCoord] = new(currentCoord, true, tentativeG);
                }
                else
                {
                    existing.Parent    = currentCoord;
                    existing.HasParent = true;
                    existing.G         = tentativeG;
                }

                openSet.Enqueue(nextCoord, f);
            }
        }

        if (!reached)
        {
            return false;
        }

        var cursor = endCoord;

        while (true)
        {
            var node = nodes[cursor];

            if (!node.HasParent)
            {
                break;
            }

            path.Add
            (
                cursor == endCoord ?
                    end :
                    volume.VoxelToWorldCenter(cursor.X, cursor.Y, cursor.Z)
            );
            cursor = node.Parent;
        }

        path.Reverse();
        return true;
    }

    private static List<Vector3> SmoothByLineOfSight
    (
        FlightVolume         volume,
        List<Vector3>        waypoints,
        AvoidanceConstraint? avoidance,
        CancellationToken    cancel
    )
    {
        if (waypoints.Count <= 2)
        {
            return waypoints;
        }

        var smoothed = new List<Vector3>(waypoints.Count)
        {
            waypoints[0]
        };

        var anchorIndex = 0;

        while (anchorIndex < waypoints.Count - 1)
        {
            cancel.ThrowIfCancellationRequested();

            var anchor   = waypoints[anchorIndex];
            var furthest = anchorIndex + 1;

            for (var candidate = waypoints.Count - 1; candidate > anchorIndex + 1; --candidate)
            {
                if (FlightSpatialQuery.HasLineOfSight(volume, anchor, waypoints[candidate], avoidance))
                {
                    furthest = candidate;
                    break;
                }
            }

            AppendWaypoint(smoothed, waypoints[furthest]);
            anchorIndex = furthest;
        }

        return smoothed;
    }

    private static NavigationPath BuildResult
    (
        Vector3       start,
        Vector3       finalDestination,
        Vector3       requestedDestination,
        float         tolerance,
        List<Vector3> waypoints,
        bool          reachedGoal
    )
    {
        var steps = new List<NavigationStep>(waypoints.Count - 1);

        for (var i = 0; i < waypoints.Count - 1; ++i)
        {
            var isLast = i == waypoints.Count - 2;
            steps.Add
            (
                new
                (
                    NavigationActionKind.Fly,
                    waypoints[i],
                    waypoints[i + 1],
                    isLast ?
                        tolerance :
                        0f
                )
            );
        }

        if (steps.Count == 0)
        {
            steps.Add(new(NavigationActionKind.Fly, start, finalDestination, tolerance));
        }

        var status = ResolveStatus(reachedGoal, finalDestination, requestedDestination, tolerance);
        return new
        (
            status,
            NavigationMode.Flight,
            requestedDestination,
            finalDestination,
            tolerance,
            steps
        );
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
        {
            return PathfindStatus.Complete;
        }

        if (tolerance                                                > 0f &&
            Vector3.Distance(finalDestination, requestedDestination) <= tolerance)
        {
            return PathfindStatus.ReachedWithinRange;
        }

        return PathfindStatus.Partial;
    }

    private static float Heuristic
    (
        VoxelCoord   a,
        VoxelCoord   b,
        FlightVolume volume
    )
    {
        var dx = (a.X - b.X) * volume.LeafCellSize;
        var dy = (a.Y - b.Y) * volume.LeafCellHeight;
        var dz = (a.Z - b.Z) * volume.LeafCellSize;
        return MathF.Sqrt((dx * dx) + (dy * dy) + (dz * dz));
    }

    private static float ComputeAvoidancePenalty
    (
        Vector3              a,
        Vector3              b,
        AvoidanceConstraint? avoidance
    )
    {
        if (avoidance is not { IsActive: true } avoid)
        {
            return 0f;
        }

        if (!FlightSpatialQuery.SegmentIntersectsSphere(a, b, avoid.Center, avoid.Radius))
        {
            return 0f;
        }

        return avoid.Radius * AVOIDANCE_PENALTY_SCALE;
    }

    private static void AppendWaypoint
    (
        List<Vector3> list,
        Vector3       point
    )
    {
        if (list.Count                               == 0 ||
            Vector3.DistanceSquared(list[^1], point) > 1e-4f)
        {
            list.Add(point);
        }
    }
}
