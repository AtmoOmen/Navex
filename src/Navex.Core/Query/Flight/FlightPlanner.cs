using System.Numerics;
using System.Runtime.CompilerServices;
using Navex.Core.Data;
using Navex.Core.Data.Flight;
using Navex.Core.Navigation.Enums;
using Navex.Core.Plan;

namespace Navex.Core.Query.Flight;

public sealed class FlightPlanner : IFlightPlanner
{
    private const int MAX_HIGH_LEVEL_ITERATIONS = 32768;

    private const int MAX_LOCAL_VOXEL_ITERATIONS = 65536;

    private const int LOCAL_SEARCH_MARGIN_VOXELS = 128;

    private const float LOCAL_HEURISTIC_WEIGHT = 1.25f;

    private const float AVOIDANCE_PENALTY_SCALE = 12f;

    private const int TIGHTEN_MAX_PASSES = 2;

    private const int TIGHTEN_BINARY_SEARCH_STEPS = 6;

    private const float CORNER_SAFETY_MARGIN = 0.75f;

    private const float MIN_CORNER_PULL_SQ = 0.25f;

    private const float MIN_CUT_SEGMENT_LENGTH = 4f;

    private const float MAX_CUT_COS_ANGLE = 0.96f;

    private const float MIN_CUT_SAVINGS = 1f;

    private static readonly Vector3 SnapHalfExtents = new(8f, 12f, 8f);

    private static readonly Vector3 PortalSnapHalfExtents = new(8f, 16f, 8f);

    private static readonly int[] NeighborDX = [1, -1, 0, 0, 0, 0];
    private static readonly int[] NeighborDY = [0, 0, 1, -1, 0, 0];
    private static readonly int[] NeighborDZ = [0, 0, 0, 0, 1, -1];

    [ThreadStatic]
    private static HighLevelSearchScratch? HighLevelScratch;

    [ThreadStatic]
    private static LocalVoxelSearchScratch? LocalVoxelScratch;

    [ThreadStatic]
    private static LocalVoxelSearchScratch? BackwardLocalVoxelScratch;

    private readonly record struct AnchorPoint
    (
        Vector3 Position,
        bool    NeedsLocalBridge
    );

    private struct HighLevelNodeState
    {
        public int ParentNodeIndex;

        public Vector3 Position;

        public Vector3 BridgePortalPoint;

        public float G;

        public bool Closed;

        public bool NeedsLocalBridge;
    }

    private sealed class HighLevelSearchScratch
    {
        public HighLevelNodeState[] States { get; private set; } = [];

        public uint[] Generations { get; private set; } = [];

        public uint CurrentGeneration { get; private set; }

        public PriorityQueue<int, float> OpenSet { get; } = new(256);

        public List<AnchorPoint> Anchors { get; } = new(32);

        public void Prepare
        (
            int nodeCount
        )
        {
            if (States.Length < nodeCount)
            {
                var newSize = Math.Max(nodeCount, States.Length * 2);
                States      = new HighLevelNodeState[newSize];
                Generations = new uint[newSize];
            }

            CurrentGeneration++;

            if (CurrentGeneration == 0)
            {
                Array.Clear(Generations);
                CurrentGeneration = 1;
            }

            OpenSet.Clear();
            Anchors.Clear();
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool IsVisited
        (
            int nodeIndex
        ) =>
            Generations[nodeIndex] == CurrentGeneration;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void MarkVisited
        (
            int nodeIndex
        ) =>
            Generations[nodeIndex] = CurrentGeneration;
    }

    private struct LocalVoxelNodeState
    {
        public long Key;

        public int ParentIndex;

        public float G;

        public bool Closed;
    }

    private sealed class LocalVoxelSearchScratch
    {
        private const int INITIAL_NODE_CAPACITY = 2048;

        private const int INITIAL_BUCKET_CAPACITY = 4096;

        private int[]  buckets           = new int[INITIAL_BUCKET_CAPACITY];
        private uint[] bucketGenerations = new uint[INITIAL_BUCKET_CAPACITY];
        private uint   currentGeneration;

        public LocalVoxelNodeState[] Nodes { get; private set; } = new LocalVoxelNodeState[INITIAL_NODE_CAPACITY];

        public int NodeCount { get; private set; }

        public PriorityQueue<int, float> OpenSet { get; } = new(1024);

        public void Prepare()
        {
            NodeCount = 0;
            currentGeneration++;

            if (currentGeneration == 0)
            {
                Array.Clear(bucketGenerations);
                currentGeneration = 1;
            }

            OpenSet.Clear();
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool TryFindNode
        (
            long    key,
            out int nodeIndex
        )
        {
            var mask = buckets.Length - 1;
            var slot = HashVoxelKey(key) & mask;

            while (bucketGenerations[slot] == currentGeneration)
            {
                var idx = buckets[slot];

                if (Nodes[idx].Key == key)
                {
                    nodeIndex = idx;
                    return true;
                }

                slot = (slot + 1) & mask;
            }

            nodeIndex = -1;
            return false;
        }

        public int AddNode
        (
            long  key,
            int   parentIndex,
            float g
        )
        {
            if ((NodeCount + 1) * 10 >= buckets.Length * 6)
            {
                GrowBuckets();
            }

            if (NodeCount == Nodes.Length)
            {
                var expanded = new LocalVoxelNodeState[Nodes.Length * 2];
                Array.Copy(Nodes, expanded, NodeCount);
                Nodes = expanded;
            }

            var     nodeIndex = NodeCount++;
            ref var node      = ref Nodes[nodeIndex];
            node.Key         = key;
            node.ParentIndex = parentIndex;
            node.G           = g;
            node.Closed      = false;

            InsertBucket(key, nodeIndex);
            return nodeIndex;
        }

        private void GrowBuckets()
        {
            var newCapacity = buckets.Length * 2;
            buckets           = new int[newCapacity];
            bucketGenerations = new uint[newCapacity];
            currentGeneration = 1;

            for (var i = 0; i < NodeCount; ++i)
            {
                InsertBucket(Nodes[i].Key, i);
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void InsertBucket
        (
            long key,
            int  nodeIndex
        )
        {
            var mask = buckets.Length - 1;
            var slot = HashVoxelKey(key) & mask;

            while (bucketGenerations[slot] == currentGeneration)
            {
                slot = (slot + 1) & mask;
            }

            bucketGenerations[slot] = currentGeneration;
            buckets[slot]           = nodeIndex;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static int HashVoxelKey
        (
            long key
        )
        {
            var hash = (ulong)key;
            hash ^= hash >> 33;
            hash *= 0xff51afd7ed558ccdUL;
            hash ^= hash >> 33;
            return (int)hash;
        }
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
            !graph.TryFindNode(volume, end,   out var endNode))
        {
            return NavigationPath.Failed(NavigationMode.Flight, request.Destination, request.DestinationTolerance);
        }

        if (!graph.AreConnected(startNode, endNode))
        {
            if (!TryReconcileDisconnectedEndpoints(volume, graph, request.Start, request.Destination, ref start, ref startNode, ref end, ref endNode))
            {
                return NavigationPath.Failed(NavigationMode.Flight, request.Destination, request.DestinationTolerance);
            }

            if (FlightSpatialQuery.HasLineOfSight(volume, start, end, request.Avoidance))
            {
                return BuildResult(start, end, request.Destination, request.DestinationTolerance, [start, end], true);
            }
        }

        var anchors = FindHighLevelAnchors(volume, graph, start, end, startNode, endNode, request.Avoidance, cancel);

        if (anchors.Count < 2)
        {
            return NavigationPath.Failed(NavigationMode.Flight, request.Destination, request.DestinationTolerance);
        }

        var rawWaypoints = new List<Vector3>(anchors.Count * 2)
        {
            anchors[0].Position
        };

        var fullyConnected = true;
        var currentIndex   = 0;

        while (currentIndex < anchors.Count - 1)
        {
            cancel.ThrowIfCancellationRequested();

            var nextAnchor = anchors[currentIndex + 1];

            if (!nextAnchor.NeedsLocalBridge)
            {
                AppendWaypoint(rawWaypoints, nextAnchor.Position);
                currentIndex++;
                continue;
            }

            var segStart  = rawWaypoints[^1];
            var connected = false;
            var maxLook   = Math.Min(anchors.Count - 1, currentIndex + 3);

            for (var targetIndex = maxLook; targetIndex >= currentIndex + 1; --targetIndex)
            {
                var segEnd = anchors[targetIndex].Position;

                if (!FlightSpatialQuery.HasLineOfSight(volume, segStart, segEnd, request.Avoidance))
                {
                    continue;
                }

                AppendWaypoint(rawWaypoints, segEnd);
                currentIndex = targetIndex;
                connected    = true;
                break;
            }

            if (!connected)
            {
                for (var targetIndex = currentIndex + 1; targetIndex <= maxLook; ++targetIndex)
                {
                    var segEnd = anchors[targetIndex].Position;

                    if (!TryFindLocalVoxelPath(volume, segStart, segEnd, request.Avoidance, cancel, out var localPath))
                    {
                        continue;
                    }

                    foreach (var pt in localPath)
                    {
                        AppendWaypoint(rawWaypoints, pt);
                    }

                    currentIndex = targetIndex;
                    connected    = true;
                    break;
                }
            }

            if (!connected)
            {
                fullyConnected = false;
                break;
            }
        }

        var smoothed  = SmoothByLineOfSight(volume, rawWaypoints, request.Avoidance, cancel);
        var tightened = TightenPath(volume, smoothed, request.Avoidance, cancel);

        return tightened.Count < 2 ?
                   NavigationPath.Failed(NavigationMode.Flight, request.Destination, request.DestinationTolerance) :
                   BuildResult(start, tightened[^1], request.Destination, request.DestinationTolerance, tightened, fullyConnected);
    }

    private static List<AnchorPoint> FindHighLevelAnchors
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
        var scratch = HighLevelScratch ??= new();
        scratch.Prepare(graph.Nodes.Length);

        var anchors = scratch.Anchors;

        if (startNode == endNode)
        {
            anchors.Add(new(start, false));
            anchors.Add(new(end, true));
            return anchors;
        }

        var states  = scratch.States;
        var openSet = scratch.OpenSet;

        scratch.MarkVisited(startNode);
        ref var startState = ref states[startNode];
        startState.ParentNodeIndex   = FlightGraph.NO_NODE;
        startState.Position          = start;
        startState.BridgePortalPoint = start;
        startState.G                 = 0f;
        startState.Closed            = false;
        startState.NeedsLocalBridge  = false;
        openSet.Enqueue(startNode, Vector3.Distance(start, end));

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

            if (states[currentIdx].Closed)
            {
                continue;
            }

            if (currentIdx != startNode)
            {
                ResolveLazyParent(volume, graph, scratch, currentIdx, avoidance);
            }

            ref var current = ref states[currentIdx];
            current.Closed = true;

            if (currentIdx == endNode)
            {
                reached = true;
                break;
            }

            if (currentIdx       != startNode &&
                (iterations & 7) == 0         &&
                FlightSpatialQuery.HasLineOfSight(volume, current.Position, end, avoidance))
            {
                var directEndG = current.G + Vector3.Distance(current.Position, end);
                var endVisited = scratch.IsVisited(endNode);

                if (!endVisited ||
                    directEndG < states[endNode].G)
                {
                    if (!endVisited)
                    {
                        scratch.MarkVisited(endNode);
                    }

                    ref var endState = ref states[endNode];
                    endState.ParentNodeIndex   = currentIdx;
                    endState.Position          = end;
                    endState.BridgePortalPoint = end;
                    endState.G                 = directEndG;
                    endState.Closed            = false;
                    endState.NeedsLocalBridge  = false;
                    openSet.Enqueue(endNode, directEndG);
                }
            }

            var candidateParent = current.ParentNodeIndex != FlightGraph.NO_NODE &&
                                  !current.NeedsLocalBridge ?
                                      current.ParentNodeIndex :
                                      currentIdx;
            var parentPos = states[candidateParent].Position;
            var parentG   = states[candidateParent].G;
            var portals   = graph.GetPortals(currentIdx);

            foreach (ref readonly var portal in portals)
            {
                var nextIdx = portal.TargetNodeIndex;
                var visited = scratch.IsVisited(nextIdx);

                if (visited &&
                    states[nextIdx].Closed)
                {
                    continue;
                }

                var nextPos = visited ?
                                  states[nextIdx].Position :
                                  ResolveNodePosition(volume, graph, nextIdx, endNode, end, portal.PortalPoint);
                var avoidPenalty = ComputeAvoidancePenalty(parentPos, nextPos, avoidance);
                var tentativeG   = parentG + Vector3.Distance(parentPos, nextPos) + avoidPenalty;

                if (visited)
                {
                    if (tentativeG >= states[nextIdx].G)
                    {
                        continue;
                    }
                }
                else
                {
                    scratch.MarkVisited(nextIdx);
                }

                ref var nextState = ref states[nextIdx];
                nextState.ParentNodeIndex   = candidateParent;
                nextState.Position          = nextPos;
                nextState.BridgePortalPoint = portal.PortalPoint;
                nextState.G                 = tentativeG;
                nextState.Closed            = false;
                nextState.NeedsLocalBridge  = false;
                openSet.Enqueue(nextIdx, tentativeG + Vector3.Distance(nextPos, end));
            }
        }

        if (!reached)
        {
            return anchors;
        }

        var cursor = endNode;

        while (cursor != FlightGraph.NO_NODE)
        {
            ref readonly var state = ref states[cursor];
            anchors.Add(new(state.Position, state.NeedsLocalBridge));

            if (cursor == startNode)
            {
                break;
            }

            if (state.NeedsLocalBridge)
            {
                var portalPt = !volume.IsSolidWorld(state.BridgePortalPoint) ?
                                   state.BridgePortalPoint :
                                   FlightSpatialQuery.FindNearestOpenPoint(volume, state.BridgePortalPoint, PortalSnapHalfExtents);

                if (portalPt is { } openPortalPt)
                {
                    anchors.Add(new(openPortalPt, true));
                }
            }

            cursor = state.ParentNodeIndex;
        }

        anchors.Reverse();
        return anchors;
    }

    private static void ResolveLazyParent
    (
        FlightVolume           volume,
        FlightGraph            graph,
        HighLevelSearchScratch scratch,
        int                    currentIdx,
        AvoidanceConstraint?   avoidance
    )
    {
        var     states    = scratch.States;
        ref var current   = ref states[currentIdx];
        var     parentIdx = current.ParentNodeIndex;

        if (parentIdx == FlightGraph.NO_NODE)
        {
            return;
        }

        var parentPos = states[parentIdx].Position;

        if (FlightSpatialQuery.HasLineOfSight(volume, parentPos, current.Position, avoidance))
        {
            current.NeedsLocalBridge = false;
            return;
        }

        var bestDirectParent = FlightGraph.NO_NODE;
        var bestDirectG      = float.PositiveInfinity;
        var bestBridgeParent = FlightGraph.NO_NODE;
        var bestBridgeG      = float.PositiveInfinity;
        var bestBridgePortal = current.BridgePortalPoint;
        var portals          = graph.GetPortals(currentIdx);

        foreach (ref readonly var portal in portals)
        {
            var neighborIdx = portal.TargetNodeIndex;

            if (!scratch.IsVisited(neighborIdx) ||
                !states[neighborIdx].Closed)
            {
                continue;
            }

            var neighborPos = states[neighborIdx].Position;
            var neighborG   = states[neighborIdx].G;

            if (FlightSpatialQuery.HasLineOfSight(volume, neighborPos, current.Position, avoidance))
            {
                var directG = neighborG                                       +
                              Vector3.Distance(neighborPos, current.Position) +
                              ComputeAvoidancePenalty(neighborPos, current.Position, avoidance);

                if (directG < bestDirectG)
                {
                    bestDirectG      = directG;
                    bestDirectParent = neighborIdx;
                }

                continue;
            }

            var bridgeG = neighborG                                                                  +
                          Vector3.Distance(neighborPos,        portal.PortalPoint)                   +
                          Vector3.Distance(portal.PortalPoint, current.Position)                     +
                          ComputeAvoidancePenalty(neighborPos,        portal.PortalPoint, avoidance) +
                          ComputeAvoidancePenalty(portal.PortalPoint, current.Position,   avoidance);

            if (bridgeG < bestBridgeG)
            {
                bestBridgeG      = bridgeG;
                bestBridgeParent = neighborIdx;
                bestBridgePortal = portal.PortalPoint;
            }
        }

        if (bestDirectParent != FlightGraph.NO_NODE)
        {
            current.ParentNodeIndex  = bestDirectParent;
            current.G                = bestDirectG;
            current.NeedsLocalBridge = false;
            return;
        }

        if (bestBridgeParent != FlightGraph.NO_NODE)
        {
            current.ParentNodeIndex   = bestBridgeParent;
            current.G                 = bestBridgeG;
            current.BridgePortalPoint = bestBridgePortal;
        }

        current.NeedsLocalBridge = true;
    }

    private static Vector3 ResolveNodePosition
    (
        FlightVolume volume,
        FlightGraph  graph,
        int          nodeIndex,
        int          endNode,
        Vector3      end,
        Vector3      fallbackPortalPoint
    )
    {
        if (nodeIndex == endNode)
        {
            return end;
        }

        var center = graph.Nodes[nodeIndex].Center;

        if (graph.TryFindNode(volume, center, out var centerNode) &&
            centerNode == nodeIndex)
        {
            return center;
        }

        var componentId = graph.Nodes[nodeIndex].ComponentId;

        if (graph.TryFindNode(volume, fallbackPortalPoint, out var portalNode) &&
            graph.Nodes[portalNode].ComponentId == componentId)
        {
            return fallbackPortalPoint;
        }

        return FlightSpatialQuery.FindNearestOpenPointInComponent(volume, graph, fallbackPortalPoint, PortalSnapHalfExtents, componentId) ??
               fallbackPortalPoint;
    }

    private static bool TryReconcileDisconnectedEndpoints
    (
        FlightVolume volume,
        FlightGraph  graph,
        Vector3      requestedStart,
        Vector3      requestedEnd,
        ref Vector3  start,
        ref int      startNode,
        ref Vector3  end,
        ref int      endNode
    )
    {
        var endComponent   = graph.Nodes[endNode].ComponentId;
        var startComponent = graph.Nodes[startNode].ComponentId;
        var altStart       = FlightSpatialQuery.FindNearestOpenPointInComponent(volume, graph, requestedStart, SnapHalfExtents, endComponent);
        var altEnd         = FlightSpatialQuery.FindNearestOpenPointInComponent(volume, graph, requestedEnd,   SnapHalfExtents, startComponent);

        var altStartNode = FlightGraph.NO_NODE;
        var altEndNode   = FlightGraph.NO_NODE;
        var hasAltStart = altStart is { } s                              &&
                          graph.TryFindNode(volume, s, out altStartNode) &&
                          graph.AreConnected(altStartNode, endNode);
        var hasAltEnd = altEnd is { } e                              &&
                        graph.TryFindNode(volume, e, out altEndNode) &&
                        graph.AreConnected(startNode, altEndNode);

        if (hasAltStart &&
            (!hasAltEnd ||
             Vector3.DistanceSquared(requestedStart, altStart!.Value) <= Vector3.DistanceSquared(requestedEnd, altEnd!.Value)))
        {
            start     = altStart!.Value;
            startNode = altStartNode;
            return true;
        }

        if (!hasAltEnd)
        {
            return false;
        }

        end     = altEnd!.Value;
        endNode = altEndNode;
        return true;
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
            !volume.TryWorldToVoxel(end,   out var ex, out var ey, out var ez) ||
            volume.IsSolidVoxel(sx, sy, sz)                                    ||
            volume.IsSolidVoxel(ex, ey, ez))
        {
            return false;
        }

        var startKey = PackVoxelKey(sx, sy, sz);
        var endKey   = PackVoxelKey(ex, ey, ez);

        if (startKey == endKey)
        {
            path.Add(end);
            return true;
        }

        var startBlockX = sx >> FlightVolume.BLOCK_SHIFT;
        var startBlockY = sy >> FlightVolume.BLOCK_SHIFT;
        var startBlockZ = sz >> FlightVolume.BLOCK_SHIFT;
        var endBlockX   = ex >> FlightVolume.BLOCK_SHIFT;
        var endBlockY   = ey >> FlightVolume.BLOCK_SHIFT;
        var endBlockZ   = ez >> FlightVolume.BLOCK_SHIFT;
        var cellSize    = volume.LeafCellSize;
        var cellHeight  = volume.LeafCellHeight;
        var hasAvoid    = avoidance is { IsActive: true };

        var minX = Math.Max(0, Math.Min(sx, ex) - LOCAL_SEARCH_MARGIN_VOXELS);
        var maxX = Math.Min(volume.TotalVoxelsX - 1, Math.Max(sx, ex) + LOCAL_SEARCH_MARGIN_VOXELS);
        var minY = Math.Max(0, Math.Min(sy, ey) - LOCAL_SEARCH_MARGIN_VOXELS);
        var maxY = Math.Min(volume.TotalVoxelsY - 1, Math.Max(sy, ey) + LOCAL_SEARCH_MARGIN_VOXELS);
        var minZ = Math.Max(0, Math.Min(sz, ez) - LOCAL_SEARCH_MARGIN_VOXELS);
        var maxZ = Math.Min(volume.TotalVoxelsZ - 1, Math.Max(sz, ez) + LOCAL_SEARCH_MARGIN_VOXELS);

        var forwardScratch  = LocalVoxelScratch ??= new();
        var backwardScratch = BackwardLocalVoxelScratch ??= new();
        forwardScratch.Prepare();
        backwardScratch.Prepare();

        var initialH   = Heuristic(sx, sy, sz, ex, ey, ez, cellSize, cellHeight) * LOCAL_HEURISTIC_WEIGHT;
        var startIndex = forwardScratch.AddNode(startKey, -1, 0f);
        var endIndex   = backwardScratch.AddNode(endKey, -1, 0f);
        forwardScratch.OpenSet.Enqueue(startIndex, initialH);
        backwardScratch.OpenSet.Enqueue(endIndex, initialH);

        var lastForwardIndex  = startIndex;
        var lastBackwardIndex = endIndex;
        var lastForwardPos    = volume.VoxelToWorldCenter(sx, sy, sz);
        var lastBackwardPos   = volume.VoxelToWorldCenter(ex, ey, ez);

        var meetForwardIndex  = -1;
        var meetBackwardIndex = -1;
        var iterations        = 0;

        while (forwardScratch.OpenSet.Count  > 0 &&
               backwardScratch.OpenSet.Count > 0 &&
               iterations                    < MAX_LOCAL_VOXEL_ITERATIONS)
        {
            if ((iterations & 255) == 0)
            {
                cancel.ThrowIfCancellationRequested();
            }

            iterations++;

            var expandForward = forwardScratch.OpenSet.Count <= backwardScratch.OpenSet.Count;

            if (expandForward)
            {
                if (ExpandLocalVoxelStep
                    (
                        volume,
                        forwardScratch,
                        backwardScratch,
                        ex,
                        ey,
                        ez,
                        endBlockX,
                        endBlockY,
                        endBlockZ,
                        minX,
                        maxX,
                        minY,
                        maxY,
                        minZ,
                        maxZ,
                        cellSize,
                        cellHeight,
                        hasAvoid,
                        avoidance,
                        ref lastForwardIndex,
                        ref lastForwardPos,
                        out meetForwardIndex,
                        out meetBackwardIndex
                    ))
                {
                    break;
                }
            }
            else if (ExpandLocalVoxelStep
                     (
                         volume,
                         backwardScratch,
                         forwardScratch,
                         sx,
                         sy,
                         sz,
                         startBlockX,
                         startBlockY,
                         startBlockZ,
                         minX,
                         maxX,
                         minY,
                         maxY,
                         minZ,
                         maxZ,
                         cellSize,
                         cellHeight,
                         hasAvoid,
                         avoidance,
                         ref lastBackwardIndex,
                         ref lastBackwardPos,
                         out meetBackwardIndex,
                         out meetForwardIndex
                     ))
            {
                break;
            }

            if ((iterations & 31) == 0 &&
                FlightSpatialQuery.HasLineOfSight(volume, lastForwardPos, lastBackwardPos, avoidance))
            {
                meetForwardIndex  = lastForwardIndex;
                meetBackwardIndex = lastBackwardIndex;
                break;
            }
        }

        if (meetForwardIndex  < 0 ||
            meetBackwardIndex < 0)
        {
            return false;
        }

        BuildBidirectionalVoxelPath(volume, forwardScratch, backwardScratch, meetForwardIndex, meetBackwardIndex, endKey, end, path);
        return true;
    }

    private static bool ExpandLocalVoxelStep
    (
        FlightVolume            volume,
        LocalVoxelSearchScratch activeScratch,
        LocalVoxelSearchScratch otherScratch,
        int                     goalX,
        int                     goalY,
        int                     goalZ,
        int                     goalBlockX,
        int                     goalBlockY,
        int                     goalBlockZ,
        int                     minX,
        int                     maxX,
        int                     minY,
        int                     maxY,
        int                     minZ,
        int                     maxZ,
        float                   cellSize,
        float                   cellHeight,
        bool                    hasAvoid,
        AvoidanceConstraint?    avoidance,
        ref int                 lastExpandedIndex,
        ref Vector3             lastExpandedPos,
        out int                 meetActiveIndex,
        out int                 meetOtherIndex
    )
    {
        meetActiveIndex = -1;
        meetOtherIndex  = -1;

        var     currentIndex = activeScratch.OpenSet.Dequeue();
        ref var current      = ref activeScratch.Nodes[currentIndex];

        if (current.Closed)
        {
            return false;
        }

        current.Closed = true;

        var currentKey = current.Key;
        var currentG   = current.G;

        UnpackVoxelKey(currentKey, out var cx, out var cy, out var cz);
        var currentPos = volume.VoxelToWorldCenter(cx, cy, cz);
        lastExpandedIndex = currentIndex;
        lastExpandedPos   = currentPos;

        if (otherScratch.TryFindNode(currentKey, out var otherIndex))
        {
            meetActiveIndex = currentIndex;
            meetOtherIndex  = otherIndex;
            return true;
        }

        var curBlockX = cx >> FlightVolume.BLOCK_SHIFT;
        var curBlockY = cy >> FlightVolume.BLOCK_SHIFT;
        var curBlockZ = cz >> FlightVolume.BLOCK_SHIFT;
        var canSkipL1 = (curBlockX != goalBlockX ||
                         curBlockY != goalBlockY ||
                         curBlockZ != goalBlockZ) &&
                        IsEmptyL1Block(volume, cx, cy, cz);

        for (var dir = 0; dir < 6; ++dir)
        {
            var dx = NeighborDX[dir];
            var dy = NeighborDY[dir];
            var dz = NeighborDZ[dir];

            int  nx;
            int  ny;
            int  nz;
            bool knownEmpty;

            if (canSkipL1)
            {
                var jumpX = dx switch
                {
                    > 0 => (cx & ~FlightVolume.BLOCK_MASK) + FlightVolume.BLOCK_DIM,
                    < 0 => (cx & ~FlightVolume.BLOCK_MASK) - 1,
                    _   => cx
                };
                var jumpY = dy switch
                {
                    > 0 => (cy & ~FlightVolume.BLOCK_MASK) + FlightVolume.BLOCK_DIM,
                    < 0 => (cy & ~FlightVolume.BLOCK_MASK) - 1,
                    _   => cy
                };
                var jumpZ = dz switch
                {
                    > 0 => (cz & ~FlightVolume.BLOCK_MASK) + FlightVolume.BLOCK_DIM,
                    < 0 => (cz & ~FlightVolume.BLOCK_MASK) - 1,
                    _   => cz
                };

                if (jumpX >= minX &&
                    jumpX <= maxX &&
                    jumpY >= minY &&
                    jumpY <= maxY &&
                    jumpZ >= minZ &&
                    jumpZ <= maxZ &&
                    IsEmptyL1Block(volume, jumpX, jumpY, jumpZ))
                {
                    nx         = jumpX;
                    ny         = jumpY;
                    nz         = jumpZ;
                    knownEmpty = true;
                }
                else
                {
                    nx         = cx + dx;
                    ny         = cy + dy;
                    nz         = cz + dz;
                    knownEmpty = false;
                }
            }
            else
            {
                nx         = cx + dx;
                ny         = cy + dy;
                nz         = cz + dz;
                knownEmpty = false;
            }

            if (nx < minX ||
                nx > maxX ||
                ny < minY ||
                ny > maxY ||
                nz < minZ ||
                nz > maxZ)
            {
                continue;
            }

            if (!knownEmpty &&
                volume.IsSolidVoxel(nx, ny, nz))
            {
                continue;
            }

            var nextKey = PackVoxelKey(nx, ny, nz);
            var exists  = activeScratch.TryFindNode(nextKey, out var existingIndex);

            if (exists &&
                activeScratch.Nodes[existingIndex].Closed)
            {
                continue;
            }

            var stepCount = Math.Abs(nx - cx) + Math.Abs(ny - cy) + Math.Abs(nz - cz);
            var stepDist = dy != 0 ?
                               cellHeight * stepCount :
                               cellSize   * stepCount;
            var avoidPenalty = hasAvoid ?
                                   ComputeAvoidancePenalty(currentPos, volume.VoxelToWorldCenter(nx, ny, nz), avoidance) :
                                   0f;
            var tentativeG = currentG + stepDist + avoidPenalty;

            if (exists &&
                tentativeG >= activeScratch.Nodes[existingIndex].G)
            {
                continue;
            }

            int nextIndex;

            if (exists)
            {
                ref var existing = ref activeScratch.Nodes[existingIndex];
                existing.ParentIndex = currentIndex;
                existing.G           = tentativeG;
                nextIndex            = existingIndex;
            }
            else
            {
                nextIndex = activeScratch.AddNode(nextKey, currentIndex, tentativeG);
            }

            if (otherScratch.TryFindNode(nextKey, out var hitOtherIndex))
            {
                meetActiveIndex = nextIndex;
                meetOtherIndex  = hitOtherIndex;
                return true;
            }

            var f = tentativeG + (Heuristic(nx, ny, nz, goalX, goalY, goalZ, cellSize, cellHeight) * LOCAL_HEURISTIC_WEIGHT);
            activeScratch.OpenSet.Enqueue(nextIndex, f);
        }

        return false;
    }

    private static void BuildBidirectionalVoxelPath
    (
        FlightVolume            volume,
        LocalVoxelSearchScratch forwardScratch,
        LocalVoxelSearchScratch backwardScratch,
        int                     meetForwardIndex,
        int                     meetBackwardIndex,
        long                    endKey,
        Vector3                 end,
        List<Vector3>           path
    )
    {
        var cursor = meetForwardIndex;

        while (cursor >= 0)
        {
            ref readonly var node = ref forwardScratch.Nodes[cursor];

            if (node.ParentIndex < 0)
            {
                break;
            }

            if (node.Key == endKey)
            {
                path.Add(end);
            }
            else
            {
                UnpackVoxelKey(node.Key, out var vx, out var vy, out var vz);
                path.Add(volume.VoxelToWorldCenter(vx, vy, vz));
            }

            cursor = node.ParentIndex;
        }

        path.Reverse();

        var backCursor = forwardScratch.Nodes[meetForwardIndex].Key == backwardScratch.Nodes[meetBackwardIndex].Key ?
                             backwardScratch.Nodes[meetBackwardIndex].ParentIndex :
                             meetBackwardIndex;

        while (backCursor >= 0)
        {
            ref readonly var node = ref backwardScratch.Nodes[backCursor];

            if (node.Key == endKey)
            {
                path.Add(end);
            }
            else
            {
                UnpackVoxelKey(node.Key, out var vx, out var vy, out var vz);
                path.Add(volume.VoxelToWorldCenter(vx, vy, vz));
            }

            backCursor = node.ParentIndex;
        }
    }

    private static bool IsEmptyL1Block
    (
        FlightVolume volume,
        int          vx,
        int          vy,
        int          vz
    )
    {
        var l0Val = volume.L0Cells[volume.GetL0Index
                                       (vx >> FlightVolume.REGION_VOXEL_SHIFT, vy >> FlightVolume.REGION_VOXEL_SHIFT, vz >> FlightVolume.REGION_VOXEL_SHIFT)];

        return l0Val switch
        {
            FlightVolume.CELL_EMPTY => true,
            FlightVolume.CELL_SOLID => false,
            _ => volume.L1Cells[((l0Val - 1) * FlightVolume.BLOCK_CELL_COUNT) +
                                FlightVolume.GetLocalIndex
                                (
                                    (vx >> FlightVolume.BLOCK_SHIFT) & FlightVolume.BLOCK_MASK,
                                    (vy >> FlightVolume.BLOCK_SHIFT) & FlightVolume.BLOCK_MASK,
                                    (vz >> FlightVolume.BLOCK_SHIFT) & FlightVolume.BLOCK_MASK
                                )] ==
                 FlightVolume.CELL_EMPTY
        };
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

    private static List<Vector3> TightenPath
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

        var current = waypoints;

        for (var pass = 0; pass < TIGHTEN_MAX_PASSES; ++pass)
        {
            cancel.ThrowIfCancellationRequested();

            var changed = PullCornersTowardChord(volume, current, avoidance, cancel);
            var cut     = CutWideCorners(volume, current, avoidance, cancel, out var didCut);

            if (didCut)
            {
                current = cut;
                changed = true;
            }

            if (!changed)
            {
                break;
            }

            current = SmoothByLineOfSight(volume, current, avoidance, cancel);

            if (current.Count <= 2)
            {
                break;
            }
        }

        return current;
    }

    private static bool PullCornersTowardChord
    (
        FlightVolume         volume,
        List<Vector3>        waypoints,
        AvoidanceConstraint? avoidance,
        CancellationToken    cancel
    )
    {
        var changed = false;
        var index   = 1;

        while (index < waypoints.Count - 1)
        {
            cancel.ThrowIfCancellationRequested();

            var a = waypoints[index - 1];
            var b = waypoints[index];
            var c = waypoints[index + 1];

            if (FlightSpatialQuery.HasLineOfSight(volume, a, c, avoidance))
            {
                waypoints.RemoveAt(index);
                changed = true;
                continue;
            }

            var ac    = c - a;
            var lenSq = ac.LengthSquared();

            if (lenSq <= 1e-4f)
            {
                index++;
                continue;
            }

            var projT = Math.Clamp(Vector3.Dot(b - a, ac) / lenSq, 0f, 1f);
            var chord = a + (ac * projT);

            if (Vector3.DistanceSquared(b, chord) <= MIN_CORNER_PULL_SQ)
            {
                index++;
                continue;
            }

            var lo    = 0f;
            var hi    = 1f;
            var bestT = 0f;

            for (var step = 0; step < TIGHTEN_BINARY_SEARCH_STEPS; ++step)
            {
                var mid       = (lo + hi) * 0.5f;
                var candidate = Vector3.Lerp(b, chord, mid);

                if (CanPassCorner(volume, a, candidate, c, avoidance))
                {
                    bestT = mid;
                    lo    = mid;
                }
                else
                {
                    hi = mid;
                }
            }

            if (bestT > 0f)
            {
                var pulled = ApplyCornerSafetyMargin(volume, a, b, chord, c, bestT, avoidance);

                if (Vector3.DistanceSquared(b, pulled) > 1e-4f)
                {
                    waypoints[index] = pulled;
                    changed          = true;
                }
            }

            index++;
        }

        return changed;
    }

    private static List<Vector3> CutWideCorners
    (
        FlightVolume         volume,
        List<Vector3>        waypoints,
        AvoidanceConstraint? avoidance,
        CancellationToken    cancel,
        out bool             didCut
    )
    {
        didCut = false;

        if (waypoints.Count <= 2)
        {
            return waypoints;
        }

        List<Vector3>? result = null;
        var            lastA  = waypoints[0];

        for (var i = 1; i < waypoints.Count - 1; ++i)
        {
            cancel.ThrowIfCancellationRequested();

            var a    = lastA;
            var b    = waypoints[i];
            var c    = waypoints[i + 1];
            var ab   = b - a;
            var bc   = c - b;
            var lenA = ab.Length();
            var lenC = bc.Length();

            if (lenA <= MIN_CUT_SEGMENT_LENGTH ||
                lenC <= MIN_CUT_SEGMENT_LENGTH)
            {
                if (result != null)
                {
                    AppendWaypoint(result, b);
                }

                lastA = b;
                continue;
            }

            var cosAngle = Vector3.Dot(ab, bc) / (lenA * lenC);

            if (cosAngle >= MAX_CUT_COS_ANGLE)
            {
                if (result != null)
                {
                    AppendWaypoint(result, b);
                }

                lastA = b;
                continue;
            }

            var lo    = 0f;
            var hi    = 0.5f;
            var bestT = 0f;

            for (var step = 0; step < TIGHTEN_BINARY_SEARCH_STEPS; ++step)
            {
                var mid = (lo + hi) * 0.5f;
                var pA  = Vector3.Lerp(b, a, mid);
                var pC  = Vector3.Lerp(b, c, mid);

                if (!volume.IsSolidWorld(pA) &&
                    !volume.IsSolidWorld(pC) &&
                    FlightSpatialQuery.HasLineOfSight(volume, pA, pC, avoidance))
                {
                    bestT = mid;
                    lo    = mid;
                }
                else
                {
                    hi = mid;
                }
            }

            if (bestT <= 0f)
            {
                if (result != null)
                {
                    AppendWaypoint(result, b);
                }

                lastA = b;
                continue;
            }

            var shortLen = MathF.Min(lenA, lenC);
            var cutDist  = shortLen * bestT;

            if (cutDist <= CORNER_SAFETY_MARGIN)
            {
                if (result != null)
                {
                    AppendWaypoint(result, b);
                }

                lastA = b;
                continue;
            }

            var safeT = bestT * ((cutDist - CORNER_SAFETY_MARGIN) / cutDist);
            var cutA  = Vector3.Lerp(b, a, safeT);
            var cutC  = Vector3.Lerp(b, c, safeT);

            if (volume.IsSolidWorld(cutA) ||
                volume.IsSolidWorld(cutC) ||
                !FlightSpatialQuery.HasLineOfSight(volume, cutA, cutC, avoidance))
            {
                if (result != null)
                {
                    AppendWaypoint(result, b);
                }

                lastA = b;
                continue;
            }

            var savings = (lenA * safeT) + (lenC * safeT) - Vector3.Distance(cutA, cutC);

            if (savings < MIN_CUT_SAVINGS)
            {
                if (result != null)
                {
                    AppendWaypoint(result, b);
                }

                lastA = b;
                continue;
            }

            if (result == null)
            {
                result = new(waypoints.Count + 4);

                for (var k = 0; k < i; ++k)
                {
                    result.Add(waypoints[k]);
                }
            }

            AppendWaypoint(result, cutA);
            AppendWaypoint(result, cutC);
            lastA  = result[^1];
            didCut = true;
        }

        if (result == null)
        {
            return waypoints;
        }

        AppendWaypoint(result, waypoints[^1]);
        return result;
    }

    private static bool CanPassCorner
    (
        FlightVolume         volume,
        Vector3              a,
        Vector3              corner,
        Vector3              c,
        AvoidanceConstraint? avoidance
    )
    {
        if (volume.IsSolidWorld(corner))
        {
            return false;
        }

        if (Vector3.DistanceSquared(a, corner) <= Vector3.DistanceSquared(corner, c))
        {
            return FlightSpatialQuery.HasLineOfSight(volume, a,      corner, avoidance) &&
                   FlightSpatialQuery.HasLineOfSight(volume, corner, c,      avoidance);
        }

        return FlightSpatialQuery.HasLineOfSight(volume, corner, c,      avoidance) &&
               FlightSpatialQuery.HasLineOfSight(volume, a,      corner, avoidance);
    }

    private static Vector3 ApplyCornerSafetyMargin
    (
        FlightVolume         volume,
        Vector3              a,
        Vector3              b,
        Vector3              chord,
        Vector3              c,
        float                bestT,
        AvoidanceConstraint? avoidance
    )
    {
        var pulled = Vector3.Lerp(b, chord, bestT);

        if (bestT >= 0.99f)
        {
            return pulled;
        }

        var pullDist = Vector3.Distance(b, chord) * bestT;

        if (pullDist <= CORNER_SAFETY_MARGIN)
        {
            return b;
        }

        var safeT     = bestT * ((pullDist - CORNER_SAFETY_MARGIN) / pullDist);
        var candidate = Vector3.Lerp(b, chord, safeT);
        return CanPassCorner(volume, a, candidate, c, avoidance) ?
                   candidate :
                   pulled;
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

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static long PackVoxelKey
    (
        int vx,
        int vy,
        int vz
    ) =>
        (uint)vx               |
        ((long)(uint)vy << 20) |
        ((long)(uint)vz << 40);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void UnpackVoxelKey
    (
        long    key,
        out int vx,
        out int vy,
        out int vz
    )
    {
        vx = (int)(key         & 0xFFFFFL);
        vy = (int)((key >> 20) & 0xFFFFFL);
        vz = (int)((key >> 40) & 0xFFFFFL);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float Heuristic
    (
        int   ax,
        int   ay,
        int   az,
        int   bx,
        int   by,
        int   bz,
        float cellSize,
        float cellHeight
    )
    {
        var dx = (ax - bx) * cellSize;
        var dy = (ay - by) * cellHeight;
        var dz = (az - bz) * cellSize;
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
