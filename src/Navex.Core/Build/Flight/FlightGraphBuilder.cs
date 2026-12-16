using System.Numerics;
using Navex.Core.Build.Abstractions;
using Navex.Core.Data.Flight;

namespace Navex.Core.Build.Flight;

internal static class FlightGraphBuilder
{
    private readonly record struct PortalAccumulator
    (
        Vector3 SumPoint,
        int     SampleCount
    );

    private readonly record struct NodePairKey
    (
        int NodeA,
        int NodeB
    );

    private readonly record struct TempNode
    (
        int     L0Index,
        Vector3 Center
    );

    private static readonly int[] NeighborDX = [1, -1, 0, 0, 0, 0];
    private static readonly int[] NeighborDY = [0, 0, 1, -1, 0, 0];
    private static readonly int[] NeighborDZ = [0, 0, 0, 0, 1, -1];

    public static FlightGraph Build
    (
        FlightVolume            volume,
        IBuildProgressReporter? progress,
        CancellationToken       cancel
    )
    {
        var l0Total      = volume.L0Cells.Length;
        var l0NodeLookup = new int[l0Total];
        var l1NodeBlocks = new List<int[]>();
        var tempNodes    = new List<TempNode>(l0Total);
        var bfsQueue     = new int[FlightVolume.BLOCK_CELL_COUNT];
        var localNodeMap = new int[FlightVolume.BLOCK_CELL_COUNT];

        Array.Fill(l0NodeLookup, FlightGraph.NO_NODE);

        for (var l0Y = 0; l0Y < volume.L0CountY; ++l0Y)
        {
            cancel.ThrowIfCancellationRequested();

            for (var l0Z = 0; l0Z < volume.L0CountZ; ++l0Z)
            {
                for (var l0X = 0; l0X < volume.L0CountX; ++l0X)
                {
                    var l0Index = volume.GetL0Index(l0X, l0Y, l0Z);
                    var l0Val   = volume.L0Cells[l0Index];

                    switch (l0Val)
                    {
                        case FlightVolume.CELL_SOLID:
                            continue;

                        case FlightVolume.CELL_EMPTY:
                        {
                            var nodeIdx = tempNodes.Count;
                            tempNodes.Add(new(l0Index, volume.L0ToWorldCenter(l0X, l0Y, l0Z)));
                            l0NodeLookup[l0Index] = nodeIdx;
                            continue;
                        }
                    }

                    ExtractMixedRegionNodes
                    (
                        volume,
                        l0X,
                        l0Y,
                        l0Z,
                        l0Index,
                        l0Val,
                        l0NodeLookup,
                        l1NodeBlocks,
                        tempNodes,
                        bfsQueue,
                        localNodeMap
                    );
                }
            }
        }

        progress?.Report(0.85d);

        var l1NodeLookup = new int[l1NodeBlocks.Count * FlightVolume.BLOCK_CELL_COUNT];

        for (var i = 0; i < l1NodeBlocks.Count; ++i)
        {
            Array.Copy(l1NodeBlocks[i], 0, l1NodeLookup, i * FlightVolume.BLOCK_CELL_COUNT, FlightVolume.BLOCK_CELL_COUNT);
        }

        var portalAcc = BuildCrossRegionPortals(volume, l0NodeLookup, l1NodeLookup, cancel);
        progress?.Report(0.93d);

        var nodeCount   = tempNodes.Count;
        var portalLists = new List<FlightPortal>[nodeCount];

        for (var i = 0; i < nodeCount; ++i)
        {
            portalLists[i] = [];
        }

        foreach (var (pair, acc) in portalAcc)
        {
            var portalPoint = acc.SumPoint / acc.SampleCount;
            var cost        = Vector3.Distance(tempNodes[pair.NodeA].Center, tempNodes[pair.NodeB].Center);
            portalLists[pair.NodeA].Add(new(pair.NodeB, portalPoint, cost));
            portalLists[pair.NodeB].Add(new(pair.NodeA, portalPoint, cost));
        }

        var componentIds   = new int[nodeCount];
        var componentCount = ComputeConnectedComponents(portalLists, componentIds);

        var totalPortals = 0;

        for (var i = 0; i < nodeCount; ++i)
        {
            totalPortals += portalLists[i].Count;
        }

        var finalNodes   = new FlightNode[nodeCount];
        var finalPortals = new FlightPortal[totalPortals];
        var cursor       = 0;

        for (var i = 0; i < nodeCount; ++i)
        {
            var list  = portalLists[i];
            var start = cursor;

            foreach (var portal in list)
            {
                finalPortals[cursor++] = portal;
            }

            finalNodes[i] = new
            (
                tempNodes[i].L0Index,
                tempNodes[i].Center,
                componentIds[i],
                start,
                list.Count
            );
        }

        progress?.Report(1d);
        return new(finalNodes, finalPortals, l0NodeLookup, l1NodeLookup, componentCount);
    }

    private static void ExtractMixedRegionNodes
    (
        FlightVolume   volume,
        int            l0X,
        int            l0Y,
        int            l0Z,
        int            l0Index,
        int            l0Val,
        int[]          l0NodeLookup,
        List<int[]>    l1NodeBlocks,
        List<TempNode> tempNodes,
        int[]          bfsQueue,
        int[]          localNodeMap
    )
    {
        var l1Base = (l0Val - 1) * FlightVolume.BLOCK_CELL_COUNT;
        Array.Fill(localNodeMap, FlightGraph.NO_NODE);

        var firstNode  = FlightGraph.NO_NODE;
        var multiNodes = false;

        for (var seed = 0; seed < FlightVolume.BLOCK_CELL_COUNT; ++seed)
        {
            if (localNodeMap[seed] != FlightGraph.NO_NODE ||
                !volume.HasAnyEmptyVoxelInL1(volume.L1Cells[l1Base + seed]))
            {
                continue;
            }

            var nodeIdx = tempNodes.Count;

            if (firstNode == FlightGraph.NO_NODE)
            {
                firstNode = nodeIdx;
            }
            else
            {
                multiNodes = true;
            }

            var head      = 0;
            var tail      = 0;
            var centerSum = Vector3.Zero;
            var cellCount = 0;

            bfsQueue[tail++]   = seed;
            localNodeMap[seed] = nodeIdx;

            while (head < tail)
            {
                var curr = bfsQueue[head++];
                var cx   = curr                               & FlightVolume.BLOCK_MASK;
                var cz   = (curr >> FlightVolume.BLOCK_SHIFT) & FlightVolume.BLOCK_MASK;
                var cy   = curr >> (FlightVolume.BLOCK_SHIFT * 2);

                centerSum += volume.L1ToWorldCenter(l0X, l0Y, l0Z, cx, cy, cz);
                cellCount++;

                for (var dir = 0; dir < 6; ++dir)
                {
                    var nx = cx + NeighborDX[dir];
                    var ny = cy + NeighborDY[dir];
                    var nz = cz + NeighborDZ[dir];

                    if ((uint)nx >= FlightVolume.BLOCK_DIM ||
                        (uint)ny >= FlightVolume.BLOCK_DIM ||
                        (uint)nz >= FlightVolume.BLOCK_DIM)
                    {
                        continue;
                    }

                    var next = FlightVolume.GetLocalIndex(nx, ny, nz);

                    if (localNodeMap[next] != FlightGraph.NO_NODE ||
                        !volume.HasAnyEmptyVoxelInL1(volume.L1Cells[l1Base + next]))
                    {
                        continue;
                    }

                    localNodeMap[next] = nodeIdx;
                    bfsQueue[tail++]   = next;
                }
            }

            tempNodes.Add(new(l0Index, centerSum / cellCount));
        }

        if (firstNode == FlightGraph.NO_NODE)
        {
            return;
        }

        if (!multiNodes &&
            AllL1BelongToSingleNode(localNodeMap, firstNode))
        {
            l0NodeLookup[l0Index] = firstNode;
            return;
        }

        var blockIndex = l1NodeBlocks.Count;
        var blockCopy  = new int[FlightVolume.BLOCK_CELL_COUNT];
        Array.Copy(localNodeMap, blockCopy, FlightVolume.BLOCK_CELL_COUNT);
        l1NodeBlocks.Add(blockCopy);
        l0NodeLookup[l0Index] = -blockIndex - 2;
    }

    private static bool AllL1BelongToSingleNode
    (
        int[] localNodeMap,
        int   nodeIdx
    )
    {
        for (var i = 0; i < FlightVolume.BLOCK_CELL_COUNT; ++i)
        {
            if (localNodeMap[i] != nodeIdx)
            {
                return false;
            }
        }

        return true;
    }

    private static Dictionary<NodePairKey, PortalAccumulator> BuildCrossRegionPortals
    (
        FlightVolume      volume,
        int[]             l0NodeLookup,
        int[]             l1NodeLookup,
        CancellationToken cancel
    )
    {
        var portals = new Dictionary<NodePairKey, PortalAccumulator>();

        for (var y = 0; y < volume.L0CountY; ++y)
        {
            cancel.ThrowIfCancellationRequested();

            for (var z = 0; z < volume.L0CountZ; ++z)
            {
                for (var x = 0; x < volume.L0CountX; ++x)
                {
                    var idxA   = volume.GetL0Index(x, y, z);
                    var entryA = l0NodeLookup[idxA];

                    if (entryA == FlightGraph.NO_NODE)
                    {
                        continue;
                    }

                    if (x + 1 < volume.L0CountX)
                    {
                        ConnectFaceX(volume, x, y, z, entryA, l0NodeLookup[volume.GetL0Index(x + 1, y, z)], l1NodeLookup, portals);
                    }

                    if (y + 1 < volume.L0CountY)
                    {
                        ConnectFaceY(volume, x, y, z, entryA, l0NodeLookup[volume.GetL0Index(x, y + 1, z)], l1NodeLookup, portals);
                    }

                    if (z + 1 < volume.L0CountZ)
                    {
                        ConnectFaceZ(volume, x, y, z, entryA, l0NodeLookup[volume.GetL0Index(x, y, z + 1)], l1NodeLookup, portals);
                    }
                }
            }
        }

        return portals;
    }

    private static void ConnectFaceX
    (
        FlightVolume                               volume,
        int                                        l0X,
        int                                        l0Y,
        int                                        l0Z,
        int                                        entryA,
        int                                        entryB,
        int[]                                      l1NodeLookup,
        Dictionary<NodePairKey, PortalAccumulator> portals
    )
    {
        if (entryB == FlightGraph.NO_NODE)
        {
            return;
        }

        if (entryA >= 0 &&
            entryB >= 0)
        {
            var faceCenter = (volume.L0ToWorldCenter(l0X, l0Y, l0Z) + volume.L0ToWorldCenter(l0X + 1, l0Y, l0Z)) * 0.5f;
            AccumulatePortal(portals, entryA, entryB, faceCenter);
            return;
        }

        for (var l1Y = 0; l1Y < FlightVolume.BLOCK_DIM; ++l1Y)
        {
            for (var l1Z = 0; l1Z < FlightVolume.BLOCK_DIM; ++l1Z)
            {
                var nodeA = ResolveL1Node(entryA, l1NodeLookup, FlightVolume.BLOCK_DIM - 1, l1Y, l1Z);
                var nodeB = ResolveL1Node(entryB, l1NodeLookup, 0,                          l1Y, l1Z);

                if (nodeA < 0 ||
                    nodeB < 0)
                {
                    continue;
                }

                var pt = (volume.L1ToWorldCenter(l0X, l0Y, l0Z, FlightVolume.BLOCK_DIM - 1, l1Y, l1Z) + volume.L1ToWorldCenter(l0X + 1, l0Y, l0Z, 0, l1Y, l1Z)) *
                         0.5f;
                AccumulatePortal(portals, nodeA, nodeB, pt);
            }
        }
    }

    private static void ConnectFaceY
    (
        FlightVolume                               volume,
        int                                        l0X,
        int                                        l0Y,
        int                                        l0Z,
        int                                        entryA,
        int                                        entryB,
        int[]                                      l1NodeLookup,
        Dictionary<NodePairKey, PortalAccumulator> portals
    )
    {
        if (entryB == FlightGraph.NO_NODE)
        {
            return;
        }

        if (entryA >= 0 &&
            entryB >= 0)
        {
            var faceCenter = (volume.L0ToWorldCenter(l0X, l0Y, l0Z) + volume.L0ToWorldCenter(l0X, l0Y + 1, l0Z)) * 0.5f;
            AccumulatePortal(portals, entryA, entryB, faceCenter);
            return;
        }

        for (var l1X = 0; l1X < FlightVolume.BLOCK_DIM; ++l1X)
        {
            for (var l1Z = 0; l1Z < FlightVolume.BLOCK_DIM; ++l1Z)
            {
                var nodeA = ResolveL1Node(entryA, l1NodeLookup, l1X, FlightVolume.BLOCK_DIM - 1, l1Z);
                var nodeB = ResolveL1Node(entryB, l1NodeLookup, l1X, 0,                          l1Z);

                if (nodeA < 0 ||
                    nodeB < 0)
                {
                    continue;
                }

                var pt = (volume.L1ToWorldCenter(l0X, l0Y, l0Z, l1X, FlightVolume.BLOCK_DIM - 1, l1Z) + volume.L1ToWorldCenter(l0X, l0Y + 1, l0Z, l1X, 0, l1Z)) *
                         0.5f;
                AccumulatePortal(portals, nodeA, nodeB, pt);
            }
        }
    }

    private static void ConnectFaceZ
    (
        FlightVolume                               volume,
        int                                        l0X,
        int                                        l0Y,
        int                                        l0Z,
        int                                        entryA,
        int                                        entryB,
        int[]                                      l1NodeLookup,
        Dictionary<NodePairKey, PortalAccumulator> portals
    )
    {
        if (entryB == FlightGraph.NO_NODE)
        {
            return;
        }

        if (entryA >= 0 &&
            entryB >= 0)
        {
            var faceCenter = (volume.L0ToWorldCenter(l0X, l0Y, l0Z) + volume.L0ToWorldCenter(l0X, l0Y, l0Z + 1)) * 0.5f;
            AccumulatePortal(portals, entryA, entryB, faceCenter);
            return;
        }

        for (var l1Y = 0; l1Y < FlightVolume.BLOCK_DIM; ++l1Y)
        {
            for (var l1X = 0; l1X < FlightVolume.BLOCK_DIM; ++l1X)
            {
                var nodeA = ResolveL1Node(entryA, l1NodeLookup, l1X, l1Y, FlightVolume.BLOCK_DIM - 1);
                var nodeB = ResolveL1Node(entryB, l1NodeLookup, l1X, l1Y, 0);

                if (nodeA < 0 ||
                    nodeB < 0)
                {
                    continue;
                }

                var pt = (volume.L1ToWorldCenter(l0X, l0Y, l0Z, l1X, l1Y, FlightVolume.BLOCK_DIM - 1) + volume.L1ToWorldCenter(l0X, l0Y, l0Z + 1, l1X, l1Y, 0)) *
                         0.5f;
                AccumulatePortal(portals, nodeA, nodeB, pt);
            }
        }
    }

    private static int ResolveL1Node
    (
        int   l0Entry,
        int[] l1NodeLookup,
        int   l1X,
        int   l1Y,
        int   l1Z
    )
    {
        if (l0Entry >= 0)
        {
            return l0Entry;
        }

        var blockIndex = -l0Entry                                        - 2;
        return l1NodeLookup[(blockIndex * FlightVolume.BLOCK_CELL_COUNT) + FlightVolume.GetLocalIndex(l1X, l1Y, l1Z)];
    }

    private static void AccumulatePortal
    (
        Dictionary<NodePairKey, PortalAccumulator> portals,
        int                                        nodeA,
        int                                        nodeB,
        Vector3                                    point
    )
    {
        var key = nodeA < nodeB ?
                      new NodePairKey(nodeA, nodeB) :
                      new NodePairKey(nodeB, nodeA);

        if (portals.TryGetValue(key, out var existing))
        {
            portals[key] = new(existing.SumPoint + point, existing.SampleCount + 1);
        }
        else
        {
            portals[key] = new(point, 1);
        }
    }

    private static int ComputeConnectedComponents
    (
        List<FlightPortal>[] portalLists,
        int[]                componentIds
    )
    {
        Array.Fill(componentIds, -1);
        var queue       = new Queue<int>();
        var componentId = 0;

        for (var seed = 0; seed < portalLists.Length; ++seed)
        {
            if (componentIds[seed] >= 0)
            {
                continue;
            }

            componentIds[seed] = componentId;
            queue.Enqueue(seed);

            while (queue.Count > 0)
            {
                var curr  = queue.Dequeue();
                var edges = portalLists[curr];

                foreach (var edge in edges)
                {
                    var next = edge.TargetNodeIndex;

                    if (componentIds[next] >= 0)
                    {
                        continue;
                    }

                    componentIds[next] = componentId;
                    queue.Enqueue(next);
                }
            }

            componentId++;
        }

        return componentId;
    }
}
