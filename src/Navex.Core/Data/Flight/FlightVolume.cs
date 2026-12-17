using System.Numerics;
using System.Runtime.CompilerServices;

namespace Navex.Core.Data.Flight;

public sealed class FlightVolume
{
    public const int BLOCK_DIM = 8;

    public const int BLOCK_SHIFT = 3;

    public const int BLOCK_MASK = BLOCK_DIM - 1;

    public const int BLOCK_CELL_COUNT = BLOCK_DIM * BLOCK_DIM * BLOCK_DIM;

    public const int LEAF_WORDS_PER_BRICK = BLOCK_CELL_COUNT / 64;

    public const int REGION_VOXEL_DIM = BLOCK_DIM * BLOCK_DIM;

    public const int REGION_VOXEL_SHIFT = 6;

    public const int CELL_EMPTY = 0;

    public const int CELL_SOLID = -1;

    public Vector3 BoundsMin { get; }

    public Vector3 BoundsMax { get; }

    public float LeafCellSize { get; }

    public float LeafCellHeight { get; }

    public float InvLeafCellSize { get; }

    public float InvLeafCellHeight { get; }

    public int L0CountX { get; }

    public int L0CountY { get; }

    public int L0CountZ { get; }

    public int TotalVoxelsX => L0CountX * REGION_VOXEL_DIM;

    public int TotalVoxelsY => L0CountY * REGION_VOXEL_DIM;

    public int TotalVoxelsZ => L0CountZ * REGION_VOXEL_DIM;

    public int[] L0Cells { get; }

    public int[] L1Cells { get; }

    public ulong[] L2Bits { get; }

    public FlightVolume
    (
        Vector3 boundsMin,
        float   leafCellSize,
        float   leafCellHeight,
        int     l0CountX,
        int     l0CountY,
        int     l0CountZ,
        int[]   l0Cells,
        int[]   l1Cells,
        ulong[] l2Bits
    )
    {
        BoundsMin         = boundsMin;
        LeafCellSize      = leafCellSize;
        LeafCellHeight    = leafCellHeight;
        InvLeafCellSize   = 1f / leafCellSize;
        InvLeafCellHeight = 1f / leafCellHeight;
        L0CountX          = l0CountX;
        L0CountY          = l0CountY;
        L0CountZ          = l0CountZ;
        BoundsMax = new
        (
            boundsMin.X + (l0CountX * REGION_VOXEL_DIM * leafCellSize),
            boundsMin.Y + (l0CountY * REGION_VOXEL_DIM * leafCellHeight),
            boundsMin.Z + (l0CountZ * REGION_VOXEL_DIM * leafCellSize)
        );
        L0Cells = l0Cells;
        L1Cells = l1Cells;
        L2Bits  = l2Bits;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int GetL0Index
    (
        int l0X,
        int l0Y,
        int l0Z
    ) =>
        (((l0Y * L0CountZ) + l0Z) * L0CountX) + l0X;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int GetLocalIndex
    (
        int x,
        int y,
        int z
    ) =>
        (((y << BLOCK_SHIFT) | z) << BLOCK_SHIFT) | x;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TryWorldToVoxel
    (
        Vector3 point,
        out int vx,
        out int vy,
        out int vz
    )
    {
        vx = (int)MathF.Floor((point.X - BoundsMin.X) * InvLeafCellSize);
        vy = (int)MathF.Floor((point.Y - BoundsMin.Y) * InvLeafCellHeight);
        vz = (int)MathF.Floor((point.Z - BoundsMin.Z) * InvLeafCellSize);
        return (uint)vx < (uint)TotalVoxelsX &&
               (uint)vy < (uint)TotalVoxelsY &&
               (uint)vz < (uint)TotalVoxelsZ;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Vector3 VoxelToWorldCenter
    (
        int vx,
        int vy,
        int vz
    ) =>
        new
        (
            BoundsMin.X + ((vx + 0.5f) * LeafCellSize),
            BoundsMin.Y + ((vy + 0.5f) * LeafCellHeight),
            BoundsMin.Z + ((vz + 0.5f) * LeafCellSize)
        );

    public Vector3 L0ToWorldCenter
    (
        int l0X,
        int l0Y,
        int l0Z
    ) =>
        new
        (
            BoundsMin.X + ((l0X + 0.5f) * REGION_VOXEL_DIM * LeafCellSize),
            BoundsMin.Y + ((l0Y + 0.5f) * REGION_VOXEL_DIM * LeafCellHeight),
            BoundsMin.Z + ((l0Z + 0.5f) * REGION_VOXEL_DIM * LeafCellSize)
        );

    public Vector3 L1ToWorldCenter
    (
        int l0X,
        int l0Y,
        int l0Z,
        int l1X,
        int l1Y,
        int l1Z
    ) =>
        new
        (
            BoundsMin.X + (((l0X * BLOCK_DIM) + l1X + 0.5f) * BLOCK_DIM * LeafCellSize),
            BoundsMin.Y + (((l0Y * BLOCK_DIM) + l1Y + 0.5f) * BLOCK_DIM * LeafCellHeight),
            BoundsMin.Z + (((l0Z * BLOCK_DIM) + l1Z + 0.5f) * BLOCK_DIM * LeafCellSize)
        );

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool IsSolidWorld
    (
        Vector3 point
    ) =>
        !TryWorldToVoxel(point, out var vx, out var vy, out var vz) ||
        IsSolidVoxel(vx, vy, vz);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool IsSolidVoxel
    (
        int vx,
        int vy,
        int vz
    )
    {
        if ((uint)vx >= (uint)TotalVoxelsX ||
            (uint)vy >= (uint)TotalVoxelsY ||
            (uint)vz >= (uint)TotalVoxelsZ)
        {
            return true;
        }

        var l0Val = L0Cells[GetL0Index(vx >> REGION_VOXEL_SHIFT, vy >> REGION_VOXEL_SHIFT, vz >> REGION_VOXEL_SHIFT)];
        return l0Val switch
        {
            CELL_EMPTY => false,
            CELL_SOLID => true,
            _          => IsSolidInL1(l0Val, vx, vy, vz)
        };
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private bool IsSolidInL1
    (
        int l0Val,
        int vx,
        int vy,
        int vz
    )
    {
        var l1Local = GetLocalIndex((vx >> BLOCK_SHIFT) & BLOCK_MASK, (vy >> BLOCK_SHIFT) & BLOCK_MASK, (vz >> BLOCK_SHIFT) & BLOCK_MASK);
        var l1Val   = L1Cells[((l0Val - 1) * BLOCK_CELL_COUNT) + l1Local];
        return l1Val switch
        {
            CELL_EMPTY => false,
            CELL_SOLID => true,
            _          => IsSolidInL2(l1Val, vx, vy, vz)
        };
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private bool IsSolidInL2
    (
        int l1Val,
        int vx,
        int vy,
        int vz
    )
    {
        var bitIndex = GetLocalIndex(vx & BLOCK_MASK, vy & BLOCK_MASK, vz & BLOCK_MASK);
        var word     = L2Bits[((l1Val - 1) * LEAF_WORDS_PER_BRICK) + (bitIndex >> 6)];
        return (word & (1UL << (bitIndex & 63))) != 0UL;
    }

    public bool HasAnyEmptyVoxelInL1
    (
        int l1Val
    ) =>
        l1Val switch
        {
            CELL_EMPTY => true,
            CELL_SOLID => false,
            _          => HasAnyEmptyVoxelInL2(l1Val)
        };

    private bool HasAnyEmptyVoxelInL2
    (
        int l1Val
    )
    {
        var wordBase = (l1Val - 1) * LEAF_WORDS_PER_BRICK;

        for (var i = 0; i < LEAF_WORDS_PER_BRICK; ++i)
        {
            if (L2Bits[wordBase + i] != ulong.MaxValue)
            {
                return true;
            }
        }

        return false;
    }
}
