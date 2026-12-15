using Navex.Core.Build.Flight;

namespace Navex.Core.Navigation.Flight.Models;

public readonly record struct VoxelID
(
    ulong Value
)
{
    public ushort L0Index
    {
        get
        {
            var temp = Value;
            return VoxelMap.DecodeIndex(ref temp);
        }
    }

    public bool IsCoarseNeighbour
    {
        get
        {
            var temp = Value;
            VoxelMap.DecodeIndex(ref temp);
            VoxelMap.DecodeIndex(ref temp);
            return VoxelMap.DecodeIndex(ref temp) == VoxelMap.INDEX_LEVEL_MASK;
        }
    }

    public bool TryGetL1Parent
    (
        out ulong l1Voxel
    )
    {
        var temp = Value;
        var l0   = VoxelMap.DecodeIndex(ref temp);
        var l1   = VoxelMap.DecodeIndex(ref temp);

        if (l1 == VoxelMap.INDEX_LEVEL_MASK)
        {
            l1Voxel = VoxelMap.INVALID_VOXEL;
            return false;
        }

        l1Voxel = VoxelMap.EncodeIndex(l1);
        l1Voxel = VoxelMap.EncodeIndex(l0, l1Voxel);
        return true;
    }

    public bool TryGetL2IndexWithinL1
    (
        ulong      expectedL1,
        out ushort l2Index
    )
    {
        var temp    = Value;
        var l0Index = VoxelMap.DecodeIndex(ref temp);
        var l1Index = VoxelMap.DecodeIndex(ref temp);
        l2Index = VoxelMap.DecodeIndex(ref temp);

        if (l2Index == VoxelMap.INDEX_LEVEL_MASK)
            return false;

        var l1Voxel = VoxelMap.EncodeIndex(l1Index);
        l1Voxel = VoxelMap.EncodeIndex(l0Index, l1Voxel);
        return l1Voxel == expectedL1;
    }
}
