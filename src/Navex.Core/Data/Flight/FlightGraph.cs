using System.Numerics;

namespace Navex.Core.Data.Flight;

public sealed class FlightGraph
{
    public const int NO_NODE = -1;

    public FlightNode[] Nodes { get; }

    public FlightPortal[] Portals { get; }

    public int[] L0NodeLookup { get; }

    public int[] L1NodeLookup { get; }

    public int ComponentCount { get; }

    public FlightGraph
    (
        FlightNode[]   nodes,
        FlightPortal[] portals,
        int[]          l0NodeLookup,
        int[]          l1NodeLookup,
        int            componentCount
    )
    {
        Nodes          = nodes;
        Portals        = portals;
        L0NodeLookup   = l0NodeLookup;
        L1NodeLookup   = l1NodeLookup;
        ComponentCount = componentCount;
    }

    public bool TryFindNode
    (
        FlightVolume volume,
        Vector3      point,
        out int      nodeIndex
    )
    {
        nodeIndex = NO_NODE;

        if (!volume.TryWorldToVoxel(point, out var vx, out var vy, out var vz))
        {
            return false;
        }

        var l0Index = volume.GetL0Index(vx >> FlightVolume.REGION_VOXEL_SHIFT, vy >> FlightVolume.REGION_VOXEL_SHIFT, vz >> FlightVolume.REGION_VOXEL_SHIFT);
        var entry   = L0NodeLookup[l0Index];
        nodeIndex = entry switch
        {
            NO_NODE => NO_NODE,
            >= 0    => entry,
            _       => LookupL1Node(-entry - 2, vx, vy, vz)
        };
        return nodeIndex >= 0;
    }

    private int LookupL1Node
    (
        int blockIndex,
        int vx,
        int vy,
        int vz
    )
    {
        var l1Local = FlightVolume.GetLocalIndex
        (
            (vx >> FlightVolume.BLOCK_SHIFT) & FlightVolume.BLOCK_MASK,
            (vy >> FlightVolume.BLOCK_SHIFT) & FlightVolume.BLOCK_MASK,
            (vz >> FlightVolume.BLOCK_SHIFT) & FlightVolume.BLOCK_MASK
        );
        return L1NodeLookup[(blockIndex * FlightVolume.BLOCK_CELL_COUNT) + l1Local];
    }

    public bool AreConnected
    (
        int nodeA,
        int nodeB
    ) =>
        (uint)nodeA              < (uint)Nodes.Length &&
        (uint)nodeB              < (uint)Nodes.Length &&
        Nodes[nodeA].ComponentId == Nodes[nodeB].ComponentId;

    public ReadOnlySpan<FlightPortal> GetPortals
    (
        int nodeIndex
    )
    {
        ref readonly var node = ref Nodes[nodeIndex];
        return Portals.AsSpan(node.PortalStart, node.PortalCount);
    }
}
