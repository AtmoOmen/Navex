using System.Numerics;
using Navex.Core.Build.Abstractions;
using Navex.Core.Data.Flight;

namespace Navex.Core.Build.Flight;

internal static class FlightGraphBuilder
{
    private readonly record struct PortalCandidate
    (
        Vector3 Point,
        bool    IsOpenBlock,
        int     Clearance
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

    private readonly record struct MixedL0Item
    (
        int L0X,
        int L0Y,
        int L0Z,
        int L0Index,
        int L0Val
    );

    private sealed class MixedRegionResult
    (
        int                           l0Index,
        Vector3[]                     nodeCenters,
        int[]?                        l1LocalLookup,
        List<FlightGraph.SplitRange>? l2SplitRanges,
        List<FlightGraph.SplitSeed>?  l2SplitSeeds
    )
    {
        public int L0Index { get; } = l0Index;

        public Vector3[] NodeCenters { get; } = nodeCenters;

        public int[]? L1LocalLookup { get; } = l1LocalLookup;

        public List<FlightGraph.SplitRange>? L2SplitRanges { get; } = l2SplitRanges;

        public List<FlightGraph.SplitSeed>? L2SplitSeeds { get; } = l2SplitSeeds;
    }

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
        var l0Total       = volume.L0Cells.Length;
        var l0NodeLookup  = new int[l0Total];
        var tempNodes     = new List<TempNode>(l0Total);
        var mixedL0Coords = new List<MixedL0Item>();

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

                        default:
                            mixedL0Coords.Add(new(l0X, l0Y, l0Z, l0Index, l0Val));
                            break;
                    }
                }
            }
        }

        var mixedResults = new MixedRegionResult?[mixedL0Coords.Count];

        if (mixedL0Coords.Count > 0)
        {
            var parallelOptions = new ParallelOptions
            {
                MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount),
                CancellationToken      = cancel
            };

            Parallel.For
            (
                0,
                mixedL0Coords.Count,
                parallelOptions,
                i =>
                {
                    var item = mixedL0Coords[i];
                    mixedResults[i] = ExtractMixedRegion(volume, item.L0X, item.L0Y, item.L0Z, item.L0Index, item.L0Val);
                }
            );
        }

        var l1NodeBlocks  = new List<int[]>();
        var l2SplitRanges = new List<FlightGraph.SplitRange>();
        var l2SplitSeeds  = new List<FlightGraph.SplitSeed>();

        foreach (var result in mixedResults)
        {
            if (result                    == null ||
                result.NodeCenters.Length == 0)
            {
                continue;
            }

            var nodeBase = tempNodes.Count;

            foreach (var center in result.NodeCenters)
            {
                tempNodes.Add(new(result.L0Index, center));
            }

            if (result.L1LocalLookup == null)
            {
                l0NodeLookup[result.L0Index] = nodeBase;
                continue;
            }

            var splitRangeBase = l2SplitRanges.Count;

            if (result is { L2SplitRanges: not null, L2SplitSeeds: not null })
            {
                var seedBase = l2SplitSeeds.Count;

                foreach (var seed in result.L2SplitSeeds)
                {
                    l2SplitSeeds.Add(seed with { NodeIndex = seed.NodeIndex + nodeBase });
                }

                foreach (var range in result.L2SplitRanges)
                {
                    l2SplitRanges.Add(range with { Start = range.Start + seedBase });
                }
            }

            var l1Block = result.L1LocalLookup;

            for (var k = 0; k < l1Block.Length; ++k)
            {
                var entry = l1Block[k];
                l1Block[k] = entry switch
                {
                    >= 0  => entry                            + nodeBase,
                    <= -2 => -(splitRangeBase + (-entry - 2)) - 2,
                    _     => entry
                };
            }

            var l1BlockIdx = l1NodeBlocks.Count;
            l1NodeBlocks.Add(l1Block);
            l0NodeLookup[result.L0Index] = -l1BlockIdx - 2;
        }

        progress?.Report(0.85d);

        var l1NodeLookup = new int[l1NodeBlocks.Count * FlightVolume.BLOCK_CELL_COUNT];

        for (var i = 0; i < l1NodeBlocks.Count; ++i)
        {
            Array.Copy(l1NodeBlocks[i], 0, l1NodeLookup, i * FlightVolume.BLOCK_CELL_COUNT, FlightVolume.BLOCK_CELL_COUNT);
        }

        var splitRangeArray = l2SplitRanges.ToArray();
        var splitSeedArray  = l2SplitSeeds.ToArray();

        var portalAcc = BuildCrossRegionPortals(volume, l0NodeLookup, l1NodeLookup, splitRangeArray, splitSeedArray, cancel);
        progress?.Report(0.93d);

        var nodeCount   = tempNodes.Count;
        var portalLists = new List<FlightPortal>[nodeCount];

        for (var i = 0; i < nodeCount; ++i)
        {
            portalLists[i] = [];
        }

        foreach (var (pair, candidate) in portalAcc)
        {
            var portalPoint = candidate.Point;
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
        return new(finalNodes, finalPortals, l0NodeLookup, l1NodeLookup, splitRangeArray, splitSeedArray, componentCount);
    }

    private static MixedRegionResult? ExtractMixedRegion
    (
        FlightVolume volume,
        int          l0X,
        int          l0Y,
        int          l0Z,
        int          l0Index,
        int          l0Val
    )
    {
        var l1Base        = (l0Val - 1) * FlightVolume.BLOCK_CELL_COUNT;
        var l1EmptyCompId = new int[FlightVolume.BLOCK_CELL_COUNT];
        var brickSubIds   = new int[]?[FlightVolume.BLOCK_CELL_COUNT];
        var bfsQueue      = new int[FlightVolume.BLOCK_CELL_COUNT];
        var nextCompId    = 0;

        Array.Fill(l1EmptyCompId, -1);

        for (var l1Local = 0; l1Local < FlightVolume.BLOCK_CELL_COUNT; ++l1Local)
        {
            var l1Val = volume.L1Cells[l1Base + l1Local];

            switch (l1Val)
            {
                case FlightVolume.CELL_SOLID:
                    continue;
                case FlightVolume.CELL_EMPTY:
                    l1EmptyCompId[l1Local] = nextCompId++;
                    continue;
            }

            var wordBase = (l1Val - 1) * FlightVolume.LEAF_WORDS_PER_BRICK;
            var subIds   = new int[FlightVolume.BLOCK_CELL_COUNT];
            Array.Fill(subIds, -1);

            for (var seed = 0; seed < FlightVolume.BLOCK_CELL_COUNT; ++seed)
            {
                if (subIds[seed] >= 0 ||
                    IsBrickBitSolid(volume.L2Bits, wordBase, seed))
                {
                    continue;
                }

                var compId = nextCompId++;
                var head   = 0;
                var tail   = 0;
                bfsQueue[tail++] = seed;
                subIds[seed]     = compId;

                while (head < tail)
                {
                    var curr = bfsQueue[head++];
                    var vx   = curr                               & FlightVolume.BLOCK_MASK;
                    var vz   = (curr >> FlightVolume.BLOCK_SHIFT) & FlightVolume.BLOCK_MASK;
                    var vy   = curr >> (FlightVolume.BLOCK_SHIFT * 2);

                    for (var dir = 0; dir < 6; ++dir)
                    {
                        var nx = vx + NeighborDX[dir];
                        var ny = vy + NeighborDY[dir];
                        var nz = vz + NeighborDZ[dir];

                        if ((uint)nx >= FlightVolume.BLOCK_DIM ||
                            (uint)ny >= FlightVolume.BLOCK_DIM ||
                            (uint)nz >= FlightVolume.BLOCK_DIM)
                        {
                            continue;
                        }

                        var next = FlightVolume.GetLocalIndex(nx, ny, nz);

                        if (subIds[next] >= 0 ||
                            IsBrickBitSolid(volume.L2Bits, wordBase, next))
                        {
                            continue;
                        }

                        subIds[next]     = compId;
                        bfsQueue[tail++] = next;
                    }
                }
            }

            brickSubIds[l1Local] = subIds;
        }

        if (nextCompId == 0)
        {
            return null;
        }

        var ufParent = new int[nextCompId];

        for (var i = 0; i < nextCompId; ++i)
        {
            ufParent[i] = i;
        }

        for (var l1Y = 0; l1Y < FlightVolume.BLOCK_DIM; ++l1Y)
        {
            for (var l1Z = 0; l1Z < FlightVolume.BLOCK_DIM; ++l1Z)
            {
                for (var l1X = 0; l1X < FlightVolume.BLOCK_DIM; ++l1X)
                {
                    var idxA = FlightVolume.GetLocalIndex(l1X, l1Y, l1Z);

                    if (l1EmptyCompId[idxA] < 0 &&
                        brickSubIds[idxA]   == null)
                    {
                        continue;
                    }

                    if (l1X + 1 < FlightVolume.BLOCK_DIM)
                    {
                        UnionL1PairX(ufParent, l1EmptyCompId, brickSubIds, idxA, FlightVolume.GetLocalIndex(l1X + 1, l1Y, l1Z));
                    }

                    if (l1Y + 1 < FlightVolume.BLOCK_DIM)
                    {
                        UnionL1PairY(ufParent, l1EmptyCompId, brickSubIds, idxA, FlightVolume.GetLocalIndex(l1X, l1Y + 1, l1Z));
                    }

                    if (l1Z + 1 < FlightVolume.BLOCK_DIM)
                    {
                        UnionL1PairZ(ufParent, l1EmptyCompId, brickSubIds, idxA, FlightVolume.GetLocalIndex(l1X, l1Y, l1Z + 1));
                    }
                }
            }
        }

        var rootToLocalNode = new int[nextCompId];
        Array.Fill(rootToLocalNode, -1);
        var localNodeCount = 0;

        for (var i = 0; i < nextCompId; ++i)
        {
            var root = FindRoot(ufParent, i);

            if (rootToLocalNode[root] < 0)
            {
                rootToLocalNode[root] = localNodeCount++;
            }

            rootToLocalNode[i] = rootToLocalNode[root];
        }

        var centerSums   = new Vector3[localNodeCount];
        var centerCounts = new int[localNodeCount];

        for (var l1Y = 0; l1Y < FlightVolume.BLOCK_DIM; ++l1Y)
        {
            for (var l1Z = 0; l1Z < FlightVolume.BLOCK_DIM; ++l1Z)
            {
                for (var l1X = 0; l1X < FlightVolume.BLOCK_DIM; ++l1X)
                {
                    var idx = FlightVolume.GetLocalIndex(l1X, l1Y, l1Z);

                    if (l1EmptyCompId[idx] >= 0)
                    {
                        var node = rootToLocalNode[l1EmptyCompId[idx]];
                        centerSums[node]   += volume.L1ToWorldCenter(l0X, l0Y, l0Z, l1X, l1Y, l1Z);
                        centerCounts[node] += 1;
                    }
                    else if (brickSubIds[idx] is { } subIds)
                    {
                        var blockCenter = volume.L1ToWorldCenter(l0X, l0Y, l0Z, l1X, l1Y, l1Z);

                        foreach (var subId in subIds)
                        {
                            if (subId < 0)
                            {
                                continue;
                            }

                            var node = rootToLocalNode[subId];
                            centerSums[node]   += blockCenter;
                            centerCounts[node] += 1;
                            break;
                        }
                    }
                }
            }
        }

        var nodeCenters = new Vector3[localNodeCount];

        for (var i = 0; i < localNodeCount; ++i)
        {
            nodeCenters[i] = centerCounts[i] > 0 ?
                                 centerSums[i] / centerCounts[i] :
                                 volume.L0ToWorldCenter(l0X, l0Y, l0Z);
        }

        if (localNodeCount == 1)
        {
            return new(l0Index, nodeCenters, null, null, null);
        }

        var                           l1LocalLookup = new int[FlightVolume.BLOCK_CELL_COUNT];
        List<FlightGraph.SplitRange>? l2SplitRanges = null;
        List<FlightGraph.SplitSeed>?  l2SplitSeeds  = null;
        var                           seenSubComp   = new HashSet<int>();

        for (var idx = 0; idx < FlightVolume.BLOCK_CELL_COUNT; ++idx)
        {
            if (l1EmptyCompId[idx] >= 0)
            {
                l1LocalLookup[idx] = rootToLocalNode[l1EmptyCompId[idx]];
                continue;
            }

            if (brickSubIds[idx] is not { } subIds)
            {
                l1LocalLookup[idx] = FlightGraph.NO_NODE;
                continue;
            }

            var firstNode = FlightGraph.NO_NODE;
            var multiNode = false;

            foreach (var subId in subIds)
            {
                if (subId < 0)
                {
                    continue;
                }

                var node = rootToLocalNode[subId];

                if (firstNode == FlightGraph.NO_NODE)
                {
                    firstNode = node;
                }
                else if (firstNode != node)
                {
                    multiNode = true;
                    break;
                }
            }

            if (!multiNode)
            {
                l1LocalLookup[idx] = firstNode;
                continue;
            }

            l2SplitRanges ??= [];
            l2SplitSeeds  ??= [];
            seenSubComp.Clear();

            var seedStart = l2SplitSeeds.Count;

            for (var k = 0; k < subIds.Length; ++k)
            {
                var subId = subIds[k];

                if (subId < 0 ||
                    !seenSubComp.Add(subId))
                {
                    continue;
                }

                l2SplitSeeds.Add(new(k, rootToLocalNode[subId]));
            }

            var splitIdx = l2SplitRanges.Count;
            l2SplitRanges.Add(new(seedStart, l2SplitSeeds.Count - seedStart));
            l1LocalLookup[idx] = -splitIdx - 2;
        }

        return new(l0Index, nodeCenters, l1LocalLookup, l2SplitRanges, l2SplitSeeds);
    }

    private static void UnionL1PairX
    (
        int[]    ufParent,
        int[]    l1EmptyCompId,
        int[]?[] brickSubIds,
        int      idxA,
        int      idxB
    )
    {
        var emptyA = l1EmptyCompId[idxA];
        var emptyB = l1EmptyCompId[idxB];

        if (emptyA >= 0 &&
            emptyB >= 0)
        {
            Union(ufParent, emptyA, emptyB);
            return;
        }

        var subA = brickSubIds[idxA];
        var subB = brickSubIds[idxB];

        if ((emptyA < 0 && subA == null) ||
            (emptyB < 0 && subB == null))
        {
            return;
        }

        for (var vy = 0; vy < FlightVolume.BLOCK_DIM; ++vy)
        {
            for (var vz = 0; vz < FlightVolume.BLOCK_DIM; ++vz)
            {
                var compA = emptyA >= 0 ?
                                emptyA :
                                subA![FlightVolume.GetLocalIndex(FlightVolume.BLOCK_DIM - 1, vy, vz)];
                var compB = emptyB >= 0 ?
                                emptyB :
                                subB![FlightVolume.GetLocalIndex(0, vy, vz)];

                if (compA >= 0 &&
                    compB >= 0)
                {
                    Union(ufParent, compA, compB);
                }
            }
        }
    }

    private static void UnionL1PairY
    (
        int[]    ufParent,
        int[]    l1EmptyCompId,
        int[]?[] brickSubIds,
        int      idxA,
        int      idxB
    )
    {
        var emptyA = l1EmptyCompId[idxA];
        var emptyB = l1EmptyCompId[idxB];

        if (emptyA >= 0 &&
            emptyB >= 0)
        {
            Union(ufParent, emptyA, emptyB);
            return;
        }

        var subA = brickSubIds[idxA];
        var subB = brickSubIds[idxB];

        if ((emptyA < 0 && subA == null) ||
            (emptyB < 0 && subB == null))
        {
            return;
        }

        for (var vx = 0; vx < FlightVolume.BLOCK_DIM; ++vx)
        {
            for (var vz = 0; vz < FlightVolume.BLOCK_DIM; ++vz)
            {
                var compA = emptyA >= 0 ?
                                emptyA :
                                subA![FlightVolume.GetLocalIndex(vx, FlightVolume.BLOCK_DIM - 1, vz)];
                var compB = emptyB >= 0 ?
                                emptyB :
                                subB![FlightVolume.GetLocalIndex(vx, 0, vz)];

                if (compA >= 0 &&
                    compB >= 0)
                {
                    Union(ufParent, compA, compB);
                }
            }
        }
    }

    private static void UnionL1PairZ
    (
        int[]    ufParent,
        int[]    l1EmptyCompId,
        int[]?[] brickSubIds,
        int      idxA,
        int      idxB
    )
    {
        var emptyA = l1EmptyCompId[idxA];
        var emptyB = l1EmptyCompId[idxB];

        if (emptyA >= 0 &&
            emptyB >= 0)
        {
            Union(ufParent, emptyA, emptyB);
            return;
        }

        var subA = brickSubIds[idxA];
        var subB = brickSubIds[idxB];

        if ((emptyA < 0 && subA == null) ||
            (emptyB < 0 && subB == null))
        {
            return;
        }

        for (var vy = 0; vy < FlightVolume.BLOCK_DIM; ++vy)
        {
            for (var vx = 0; vx < FlightVolume.BLOCK_DIM; ++vx)
            {
                var compA = emptyA >= 0 ?
                                emptyA :
                                subA![FlightVolume.GetLocalIndex(vx, vy, FlightVolume.BLOCK_DIM - 1)];
                var compB = emptyB >= 0 ?
                                emptyB :
                                subB![FlightVolume.GetLocalIndex(vx, vy, 0)];

                if (compA >= 0 &&
                    compB >= 0)
                {
                    Union(ufParent, compA, compB);
                }
            }
        }
    }

    private static Dictionary<NodePairKey, PortalCandidate> BuildCrossRegionPortals
    (
        FlightVolume             volume,
        int[]                    l0NodeLookup,
        int[]                    l1NodeLookup,
        FlightGraph.SplitRange[] l2SplitRanges,
        FlightGraph.SplitSeed[]  l2SplitSeeds,
        CancellationToken        cancel
    )
    {
        var portals   = new Dictionary<NodePairKey, PortalCandidate>();
        var decodedA  = new int[FlightVolume.BLOCK_CELL_COUNT];
        var decodedB  = new int[FlightVolume.BLOCK_CELL_COUNT];
        var decodeBfs = new int[FlightVolume.BLOCK_CELL_COUNT];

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
                        ConnectFaceX
                        (
                            volume,
                            x,
                            y,
                            z,
                            entryA,
                            l0NodeLookup[volume.GetL0Index(x + 1, y, z)],
                            l1NodeLookup,
                            l2SplitRanges,
                            l2SplitSeeds,
                            decodedA,
                            decodedB,
                            decodeBfs,
                            portals
                        );
                    }

                    if (y + 1 < volume.L0CountY)
                    {
                        ConnectFaceY
                        (
                            volume,
                            x,
                            y,
                            z,
                            entryA,
                            l0NodeLookup[volume.GetL0Index(x, y + 1, z)],
                            l1NodeLookup,
                            l2SplitRanges,
                            l2SplitSeeds,
                            decodedA,
                            decodedB,
                            decodeBfs,
                            portals
                        );
                    }

                    if (z + 1 < volume.L0CountZ)
                    {
                        ConnectFaceZ
                        (
                            volume,
                            x,
                            y,
                            z,
                            entryA,
                            l0NodeLookup[volume.GetL0Index(x, y, z + 1)],
                            l1NodeLookup,
                            l2SplitRanges,
                            l2SplitSeeds,
                            decodedA,
                            decodedB,
                            decodeBfs,
                            portals
                        );
                    }
                }
            }
        }

        return portals;
    }

    private static void ConnectFaceX
    (
        FlightVolume                             volume,
        int                                      l0X,
        int                                      l0Y,
        int                                      l0Z,
        int                                      entryA,
        int                                      entryB,
        int[]                                    l1NodeLookup,
        FlightGraph.SplitRange[]                 l2SplitRanges,
        FlightGraph.SplitSeed[]                  l2SplitSeeds,
        int[]                                    decodedA,
        int[]                                    decodedB,
        int[]                                    decodeBfs,
        Dictionary<NodePairKey, PortalCandidate> portals
    )
    {
        if (entryB == FlightGraph.NO_NODE)
        {
            return;
        }

        var l0ValA = volume.L0Cells[volume.GetL0Index(l0X,     l0Y, l0Z)];
        var l0ValB = volume.L0Cells[volume.GetL0Index(l0X + 1, l0Y, l0Z)];

        if (l0ValA == FlightVolume.CELL_EMPTY &&
            l0ValB == FlightVolume.CELL_EMPTY)
        {
            var faceCenter = (volume.L0ToWorldCenter(l0X, l0Y, l0Z) + volume.L0ToWorldCenter(l0X + 1, l0Y, l0Z)) * 0.5f;
            AccumulatePortal(portals, entryA, entryB, faceCenter, true, 16);
            return;
        }

        var vxA    = ((l0X + 1) * FlightVolume.REGION_VOXEL_DIM) - 1;
        var vxB    = (l0X + 1) * FlightVolume.REGION_VOXEL_DIM;
        var baseVy = l0Y       * FlightVolume.REGION_VOXEL_DIM;
        var baseVz = l0Z       * FlightVolume.REGION_VOXEL_DIM;

        for (var l1Y = 0; l1Y < FlightVolume.BLOCK_DIM; ++l1Y)
        {
            for (var l1Z = 0; l1Z < FlightVolume.BLOCK_DIM; ++l1Z)
            {
                var l1ValA = GetL1Value(volume, l0ValA, FlightVolume.BLOCK_DIM - 1, l1Y, l1Z);
                var l1ValB = GetL1Value(volume, l0ValB, 0,                          l1Y, l1Z);

                if (l1ValA == FlightVolume.CELL_SOLID ||
                    l1ValB == FlightVolume.CELL_SOLID)
                {
                    continue;
                }

                var l1EntryA = ResolveL1Entry(entryA, l1NodeLookup, FlightVolume.BLOCK_DIM - 1, l1Y, l1Z);
                var l1EntryB = ResolveL1Entry(entryB, l1NodeLookup, 0,                          l1Y, l1Z);

                if (l1EntryA == FlightGraph.NO_NODE ||
                    l1EntryB == FlightGraph.NO_NODE)
                {
                    continue;
                }

                if (l1ValA   == FlightVolume.CELL_EMPTY &&
                    l1ValB   == FlightVolume.CELL_EMPTY &&
                    l1EntryA >= 0                       &&
                    l1EntryB >= 0)
                {
                    var midY = baseVy + (l1Y * FlightVolume.BLOCK_DIM) + (FlightVolume.BLOCK_DIM / 2);
                    var midZ = baseVz + (l1Z * FlightVolume.BLOCK_DIM) + (FlightVolume.BLOCK_DIM / 2);
                    var pt   = (volume.VoxelToWorldCenter(vxA, midY, midZ) + volume.VoxelToWorldCenter(vxB, midY, midZ)) * 0.5f;
                    AccumulatePortal(portals, l1EntryA, l1EntryB, pt, true, 16);
                    continue;
                }

                var splitA = l1EntryA <= -2;
                var splitB = l1EntryB <= -2;

                if (splitA)
                {
                    DecodeSplitBrick(volume, l1ValA, l2SplitRanges[-l1EntryA - 2], l2SplitSeeds, decodedA, decodeBfs);
                }

                if (splitB)
                {
                    DecodeSplitBrick(volume, l1ValB, l2SplitRanges[-l1EntryB - 2], l2SplitSeeds, decodedB, decodeBfs);
                }

                for (var dy = 0; dy < FlightVolume.BLOCK_DIM; ++dy)
                {
                    var vy = baseVy + (l1Y * FlightVolume.BLOCK_DIM) + dy;

                    for (var dz = 0; dz < FlightVolume.BLOCK_DIM; ++dz)
                    {
                        var vz = baseVz + (l1Z * FlightVolume.BLOCK_DIM) + dz;

                        if (volume.IsSolidVoxel(vxA, vy, vz) ||
                            volume.IsSolidVoxel(vxB, vy, vz))
                        {
                            continue;
                        }

                        var nodeA = splitA ?
                                        decodedA[FlightVolume.GetLocalIndex(FlightVolume.BLOCK_DIM - 1, dy, dz)] :
                                        l1EntryA;
                        var nodeB = splitB ?
                                        decodedB[FlightVolume.GetLocalIndex(0, dy, dz)] :
                                        l1EntryB;

                        if (nodeA >= 0 &&
                            nodeB >= 0)
                        {
                            var pt        = (volume.VoxelToWorldCenter(vxA, vy, vz) + volume.VoxelToWorldCenter(vxB, vy, vz)) * 0.5f;
                            var clearance = ScoreFaceClearanceX(volume, vxA, vxB, vy, vz);
                            AccumulatePortal(portals, nodeA, nodeB, pt, false, clearance);
                        }
                    }
                }
            }
        }
    }

    private static void ConnectFaceY
    (
        FlightVolume                             volume,
        int                                      l0X,
        int                                      l0Y,
        int                                      l0Z,
        int                                      entryA,
        int                                      entryB,
        int[]                                    l1NodeLookup,
        FlightGraph.SplitRange[]                 l2SplitRanges,
        FlightGraph.SplitSeed[]                  l2SplitSeeds,
        int[]                                    decodedA,
        int[]                                    decodedB,
        int[]                                    decodeBfs,
        Dictionary<NodePairKey, PortalCandidate> portals
    )
    {
        if (entryB == FlightGraph.NO_NODE)
        {
            return;
        }

        var l0ValA = volume.L0Cells[volume.GetL0Index(l0X, l0Y,     l0Z)];
        var l0ValB = volume.L0Cells[volume.GetL0Index(l0X, l0Y + 1, l0Z)];

        if (l0ValA == FlightVolume.CELL_EMPTY &&
            l0ValB == FlightVolume.CELL_EMPTY)
        {
            var faceCenter = (volume.L0ToWorldCenter(l0X, l0Y, l0Z) + volume.L0ToWorldCenter(l0X, l0Y + 1, l0Z)) * 0.5f;
            AccumulatePortal(portals, entryA, entryB, faceCenter, true, 16);
            return;
        }

        var baseVx = l0X * FlightVolume.REGION_VOXEL_DIM;
        var vyA    = ((l0Y + 1) * FlightVolume.REGION_VOXEL_DIM) - 1;
        var vyB    = (l0Y + 1) * FlightVolume.REGION_VOXEL_DIM;
        var baseVz = l0Z       * FlightVolume.REGION_VOXEL_DIM;

        for (var l1X = 0; l1X < FlightVolume.BLOCK_DIM; ++l1X)
        {
            for (var l1Z = 0; l1Z < FlightVolume.BLOCK_DIM; ++l1Z)
            {
                var l1ValA = GetL1Value(volume, l0ValA, l1X, FlightVolume.BLOCK_DIM - 1, l1Z);
                var l1ValB = GetL1Value(volume, l0ValB, l1X, 0,                          l1Z);

                if (l1ValA == FlightVolume.CELL_SOLID ||
                    l1ValB == FlightVolume.CELL_SOLID)
                {
                    continue;
                }

                var l1EntryA = ResolveL1Entry(entryA, l1NodeLookup, l1X, FlightVolume.BLOCK_DIM - 1, l1Z);
                var l1EntryB = ResolveL1Entry(entryB, l1NodeLookup, l1X, 0,                          l1Z);

                if (l1EntryA == FlightGraph.NO_NODE ||
                    l1EntryB == FlightGraph.NO_NODE)
                {
                    continue;
                }

                if (l1ValA   == FlightVolume.CELL_EMPTY &&
                    l1ValB   == FlightVolume.CELL_EMPTY &&
                    l1EntryA >= 0                       &&
                    l1EntryB >= 0)
                {
                    var midX = baseVx + (l1X * FlightVolume.BLOCK_DIM) + (FlightVolume.BLOCK_DIM / 2);
                    var midZ = baseVz + (l1Z * FlightVolume.BLOCK_DIM) + (FlightVolume.BLOCK_DIM / 2);
                    var pt   = (volume.VoxelToWorldCenter(midX, vyA, midZ) + volume.VoxelToWorldCenter(midX, vyB, midZ)) * 0.5f;
                    AccumulatePortal(portals, l1EntryA, l1EntryB, pt, true, 16);
                    continue;
                }

                var splitA = l1EntryA <= -2;
                var splitB = l1EntryB <= -2;

                if (splitA)
                {
                    DecodeSplitBrick(volume, l1ValA, l2SplitRanges[-l1EntryA - 2], l2SplitSeeds, decodedA, decodeBfs);
                }

                if (splitB)
                {
                    DecodeSplitBrick(volume, l1ValB, l2SplitRanges[-l1EntryB - 2], l2SplitSeeds, decodedB, decodeBfs);
                }

                for (var dz = 0; dz < FlightVolume.BLOCK_DIM; ++dz)
                {
                    var vz = baseVz + (l1Z * FlightVolume.BLOCK_DIM) + dz;

                    for (var dx = 0; dx < FlightVolume.BLOCK_DIM; ++dx)
                    {
                        var vx = baseVx + (l1X * FlightVolume.BLOCK_DIM) + dx;

                        if (volume.IsSolidVoxel(vx, vyA, vz) ||
                            volume.IsSolidVoxel(vx, vyB, vz))
                        {
                            continue;
                        }

                        var nodeA = splitA ?
                                        decodedA[FlightVolume.GetLocalIndex(dx, FlightVolume.BLOCK_DIM - 1, dz)] :
                                        l1EntryA;
                        var nodeB = splitB ?
                                        decodedB[FlightVolume.GetLocalIndex(dx, 0, dz)] :
                                        l1EntryB;

                        if (nodeA >= 0 &&
                            nodeB >= 0)
                        {
                            var pt        = (volume.VoxelToWorldCenter(vx, vyA, vz) + volume.VoxelToWorldCenter(vx, vyB, vz)) * 0.5f;
                            var clearance = ScoreFaceClearanceY(volume, vx, vyA, vyB, vz);
                            AccumulatePortal(portals, nodeA, nodeB, pt, false, clearance);
                        }
                    }
                }
            }
        }
    }

    private static void ConnectFaceZ
    (
        FlightVolume                             volume,
        int                                      l0X,
        int                                      l0Y,
        int                                      l0Z,
        int                                      entryA,
        int                                      entryB,
        int[]                                    l1NodeLookup,
        FlightGraph.SplitRange[]                 l2SplitRanges,
        FlightGraph.SplitSeed[]                  l2SplitSeeds,
        int[]                                    decodedA,
        int[]                                    decodedB,
        int[]                                    decodeBfs,
        Dictionary<NodePairKey, PortalCandidate> portals
    )
    {
        if (entryB == FlightGraph.NO_NODE)
        {
            return;
        }

        var l0ValA = volume.L0Cells[volume.GetL0Index(l0X, l0Y, l0Z)];
        var l0ValB = volume.L0Cells[volume.GetL0Index(l0X, l0Y, l0Z + 1)];

        if (l0ValA == FlightVolume.CELL_EMPTY &&
            l0ValB == FlightVolume.CELL_EMPTY)
        {
            var faceCenter = (volume.L0ToWorldCenter(l0X, l0Y, l0Z) + volume.L0ToWorldCenter(l0X, l0Y, l0Z + 1)) * 0.5f;
            AccumulatePortal(portals, entryA, entryB, faceCenter, true, 16);
            return;
        }

        var baseVx = l0X * FlightVolume.REGION_VOXEL_DIM;
        var baseVy = l0Y * FlightVolume.REGION_VOXEL_DIM;
        var vzA    = ((l0Z + 1) * FlightVolume.REGION_VOXEL_DIM) - 1;
        var vzB    = (l0Z + 1) * FlightVolume.REGION_VOXEL_DIM;

        for (var l1Y = 0; l1Y < FlightVolume.BLOCK_DIM; ++l1Y)
        {
            for (var l1X = 0; l1X < FlightVolume.BLOCK_DIM; ++l1X)
            {
                var l1ValA = GetL1Value(volume, l0ValA, l1X, l1Y, FlightVolume.BLOCK_DIM - 1);
                var l1ValB = GetL1Value(volume, l0ValB, l1X, l1Y, 0);

                if (l1ValA == FlightVolume.CELL_SOLID ||
                    l1ValB == FlightVolume.CELL_SOLID)
                {
                    continue;
                }

                var l1EntryA = ResolveL1Entry(entryA, l1NodeLookup, l1X, l1Y, FlightVolume.BLOCK_DIM - 1);
                var l1EntryB = ResolveL1Entry(entryB, l1NodeLookup, l1X, l1Y, 0);

                if (l1EntryA == FlightGraph.NO_NODE ||
                    l1EntryB == FlightGraph.NO_NODE)
                {
                    continue;
                }

                if (l1ValA   == FlightVolume.CELL_EMPTY &&
                    l1ValB   == FlightVolume.CELL_EMPTY &&
                    l1EntryA >= 0                       &&
                    l1EntryB >= 0)
                {
                    var midX = baseVx + (l1X * FlightVolume.BLOCK_DIM) + (FlightVolume.BLOCK_DIM / 2);
                    var midY = baseVy + (l1Y * FlightVolume.BLOCK_DIM) + (FlightVolume.BLOCK_DIM / 2);
                    var pt   = (volume.VoxelToWorldCenter(midX, midY, vzA) + volume.VoxelToWorldCenter(midX, midY, vzB)) * 0.5f;
                    AccumulatePortal(portals, l1EntryA, l1EntryB, pt, true, 16);
                    continue;
                }

                var splitA = l1EntryA <= -2;
                var splitB = l1EntryB <= -2;

                if (splitA)
                {
                    DecodeSplitBrick(volume, l1ValA, l2SplitRanges[-l1EntryA - 2], l2SplitSeeds, decodedA, decodeBfs);
                }

                if (splitB)
                {
                    DecodeSplitBrick(volume, l1ValB, l2SplitRanges[-l1EntryB - 2], l2SplitSeeds, decodedB, decodeBfs);
                }

                for (var dy = 0; dy < FlightVolume.BLOCK_DIM; ++dy)
                {
                    var vy = baseVy + (l1Y * FlightVolume.BLOCK_DIM) + dy;

                    for (var dx = 0; dx < FlightVolume.BLOCK_DIM; ++dx)
                    {
                        var vx = baseVx + (l1X * FlightVolume.BLOCK_DIM) + dx;

                        if (volume.IsSolidVoxel(vx, vy, vzA) ||
                            volume.IsSolidVoxel(vx, vy, vzB))
                        {
                            continue;
                        }

                        var nodeA = splitA ?
                                        decodedA[FlightVolume.GetLocalIndex(dx, dy, FlightVolume.BLOCK_DIM - 1)] :
                                        l1EntryA;
                        var nodeB = splitB ?
                                        decodedB[FlightVolume.GetLocalIndex(dx, dy, 0)] :
                                        l1EntryB;

                        if (nodeA >= 0 &&
                            nodeB >= 0)
                        {
                            var pt        = (volume.VoxelToWorldCenter(vx, vy, vzA) + volume.VoxelToWorldCenter(vx, vy, vzB)) * 0.5f;
                            var clearance = ScoreFaceClearanceZ(volume, vx, vy, vzA, vzB);
                            AccumulatePortal(portals, nodeA, nodeB, pt, false, clearance);
                        }
                    }
                }
            }
        }
    }

    private static void DecodeSplitBrick
    (
        FlightVolume            volume,
        int                     l1Val,
        FlightGraph.SplitRange  range,
        FlightGraph.SplitSeed[] allSeeds,
        int[]                   decoded,
        int[]                   bfsQueue
    )
    {
        Array.Fill(decoded, FlightGraph.NO_NODE);

        if (l1Val <= 0)
        {
            return;
        }

        var wordBase = (l1Val - 1) * FlightVolume.LEAF_WORDS_PER_BRICK;
        var seeds    = allSeeds.AsSpan(range.Start, range.Count);

        foreach (ref readonly var seed in seeds)
        {
            var start = seed.LocalVoxelIndex;

            if (decoded[start] != FlightGraph.NO_NODE)
            {
                continue;
            }

            var head = 0;
            var tail = 0;
            bfsQueue[tail++] = start;
            decoded[start]   = seed.NodeIndex;

            while (head < tail)
            {
                var curr = bfsQueue[head++];
                var lx   = curr                               & FlightVolume.BLOCK_MASK;
                var lz   = (curr >> FlightVolume.BLOCK_SHIFT) & FlightVolume.BLOCK_MASK;
                var ly   = curr >> (FlightVolume.BLOCK_SHIFT * 2);

                for (var dir = 0; dir < 6; ++dir)
                {
                    var nx = lx + NeighborDX[dir];
                    var ny = ly + NeighborDY[dir];
                    var nz = lz + NeighborDZ[dir];

                    if ((uint)nx >= FlightVolume.BLOCK_DIM ||
                        (uint)ny >= FlightVolume.BLOCK_DIM ||
                        (uint)nz >= FlightVolume.BLOCK_DIM)
                    {
                        continue;
                    }

                    var next = FlightVolume.GetLocalIndex(nx, ny, nz);

                    if (decoded[next] != FlightGraph.NO_NODE ||
                        IsBrickBitSolid(volume.L2Bits, wordBase, next))
                    {
                        continue;
                    }

                    decoded[next]    = seed.NodeIndex;
                    bfsQueue[tail++] = next;
                }
            }
        }
    }

    private static int ResolveL1Entry
    (
        int   l0Entry,
        int[] l1NodeLookup,
        int   l1X,
        int   l1Y,
        int   l1Z
    ) =>
        l0Entry switch
        {
            >= 0                => l0Entry,
            FlightGraph.NO_NODE => FlightGraph.NO_NODE,
            _                   => l1NodeLookup[((-l0Entry - 2) * FlightVolume.BLOCK_CELL_COUNT) + FlightVolume.GetLocalIndex(l1X, l1Y, l1Z)]
        };

    private static int GetL1Value
    (
        FlightVolume volume,
        int          l0Val,
        int          l1X,
        int          l1Y,
        int          l1Z
    ) =>
        l0Val switch
        {
            FlightVolume.CELL_EMPTY => FlightVolume.CELL_EMPTY,
            FlightVolume.CELL_SOLID => FlightVolume.CELL_SOLID,
            _                       => volume.L1Cells[((l0Val - 1) * FlightVolume.BLOCK_CELL_COUNT) + FlightVolume.GetLocalIndex(l1X, l1Y, l1Z)]
        };

    private static void AccumulatePortal
    (
        Dictionary<NodePairKey, PortalCandidate> portals,
        int                                      nodeA,
        int                                      nodeB,
        Vector3                                  point,
        bool                                     isOpenBlock,
        int                                      clearance
    )
    {
        var key = nodeA < nodeB ?
                      new NodePairKey(nodeA, nodeB) :
                      new NodePairKey(nodeB, nodeA);

        if (portals.TryGetValue(key, out var existing))
        {
            var better = (isOpenBlock                         && !existing.IsOpenBlock) ||
                         (isOpenBlock == existing.IsOpenBlock && clearance > existing.Clearance);

            if (better)
            {
                portals[key] = new(point, isOpenBlock, clearance);
            }
        }
        else
        {
            portals[key] = new(point, isOpenBlock, clearance);
        }
    }

    private static int ScoreFaceClearanceX
    (
        FlightVolume volume,
        int          vxA,
        int          vxB,
        int          vy,
        int          vz
    )
    {
        var score = 0;

        if (IsOpenPair(volume, vxA, vxB, vy + 1, vz))
        {
            score += 2;
        }

        if (IsOpenPair(volume, vxA, vxB, vy + 2, vz))
        {
            score += 2;
        }

        if (IsOpenPair(volume, vxA, vxB, vy - 1, vz))
        {
            score += 2;
        }

        if (IsOpenPair(volume, vxA, vxB, vy, vz + 1))
        {
            score += 1;
        }

        if (IsOpenPair(volume, vxA, vxB, vy, vz - 1))
        {
            score += 1;
        }

        return score;
    }

    private static int ScoreFaceClearanceY
    (
        FlightVolume volume,
        int          vx,
        int          vyA,
        int          vyB,
        int          vz
    )
    {
        var score = 0;

        if (IsOpenPairY(volume, vx + 1, vyA, vyB, vz))
        {
            score += 1;
        }

        if (IsOpenPairY(volume, vx - 1, vyA, vyB, vz))
        {
            score += 1;
        }

        if (IsOpenPairY(volume, vx, vyA, vyB, vz + 1))
        {
            score += 1;
        }

        if (IsOpenPairY(volume, vx, vyA, vyB, vz - 1))
        {
            score += 1;
        }

        return score;
    }

    private static int ScoreFaceClearanceZ
    (
        FlightVolume volume,
        int          vx,
        int          vy,
        int          vzA,
        int          vzB
    )
    {
        var score = 0;

        if (IsOpenPairZ(volume, vx, vy + 1, vzA, vzB))
        {
            score += 2;
        }

        if (IsOpenPairZ(volume, vx, vy + 2, vzA, vzB))
        {
            score += 2;
        }

        if (IsOpenPairZ(volume, vx, vy - 1, vzA, vzB))
        {
            score += 2;
        }

        if (IsOpenPairZ(volume, vx + 1, vy, vzA, vzB))
        {
            score += 1;
        }

        if (IsOpenPairZ(volume, vx - 1, vy, vzA, vzB))
        {
            score += 1;
        }

        return score;
    }

    private static bool IsOpenPair
    (
        FlightVolume volume,
        int          vxA,
        int          vxB,
        int          vy,
        int          vz
    ) =>
        (uint)vy < (uint)volume.TotalVoxelsY &&
        (uint)vz < (uint)volume.TotalVoxelsZ &&
        !volume.IsSolidVoxel(vxA, vy, vz)    &&
        !volume.IsSolidVoxel(vxB, vy, vz);

    private static bool IsOpenPairY
    (
        FlightVolume volume,
        int          vx,
        int          vyA,
        int          vyB,
        int          vz
    ) =>
        (uint)vx < (uint)volume.TotalVoxelsX &&
        (uint)vz < (uint)volume.TotalVoxelsZ &&
        !volume.IsSolidVoxel(vx, vyA, vz)    &&
        !volume.IsSolidVoxel(vx, vyB, vz);

    private static bool IsOpenPairZ
    (
        FlightVolume volume,
        int          vx,
        int          vy,
        int          vzA,
        int          vzB
    ) =>
        (uint)vx < (uint)volume.TotalVoxelsX &&
        (uint)vy < (uint)volume.TotalVoxelsY &&
        !volume.IsSolidVoxel(vx, vy, vzA)    &&
        !volume.IsSolidVoxel(vx, vy, vzB);

    private static bool IsBrickBitSolid
    (
        ulong[] l2Bits,
        int     wordBase,
        int     bitIndex
    ) =>
        (l2Bits[wordBase + (bitIndex >> 6)] & (1UL << (bitIndex & 63))) != 0UL;

    private static int FindRoot
    (
        int[] parent,
        int   x
    )
    {
        while (parent[x] != x)
        {
            parent[x] = parent[parent[x]];
            x         = parent[x];
        }

        return x;
    }

    private static void Union
    (
        int[] parent,
        int   a,
        int   b
    )
    {
        var ra = FindRoot(parent, a);
        var rb = FindRoot(parent, b);

        if (ra != rb)
        {
            parent[rb] = ra;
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
