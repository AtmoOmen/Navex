using System.Numerics;
using Navex.Core.Data;
using Navex.Core.Data.Flight;

namespace Navex.Core.Query.Flight;

public sealed class FlightSpatialQuery : IFlightSpatialQuery
{
    public Vector3? FindNearestOpenPoint
    (
        FlightNavData data,
        Vector3       point,
        Vector3       halfExtents
    )
    {
        ArgumentNullException.ThrowIfNull(data);
        return FindNearestOpenPoint(data.Volume, point, halfExtents);
    }

    public bool HasLineOfSight
    (
        FlightNavData data,
        Vector3       from,
        Vector3       to
    )
    {
        ArgumentNullException.ThrowIfNull(data);
        return HasLineOfSight(data.Volume, from, to, null);
    }

    public bool IsConnected
    (
        FlightNavData data,
        Vector3       from,
        Vector3       to
    )
    {
        ArgumentNullException.ThrowIfNull(data);

        return data.Graph.TryFindNode(data.Volume, from, out var nodeA) &&
               data.Graph.TryFindNode(data.Volume, to,   out var nodeB) &&
               data.Graph.AreConnected(nodeA, nodeB);
    }

    internal static Vector3? FindNearestOpenPoint
    (
        FlightVolume volume,
        Vector3      point,
        Vector3      halfExtents
    )
    {
        if (volume.TryWorldToVoxel(point, out var cx, out var cy, out var cz) &&
            !volume.IsSolidVoxel(cx, cy, cz))
        {
            return point;
        }

        var clampedX = Math.Clamp(point.X, volume.BoundsMin.X, volume.BoundsMax.X);
        var clampedY = Math.Clamp(point.Y, volume.BoundsMin.Y, volume.BoundsMax.Y);
        var clampedZ = Math.Clamp(point.Z, volume.BoundsMin.Z, volume.BoundsMax.Z);
        cx = Math.Clamp((int)MathF.Floor((clampedX - volume.BoundsMin.X) * volume.InvLeafCellSize),   0, volume.TotalVoxelsX - 1);
        cy = Math.Clamp((int)MathF.Floor((clampedY - volume.BoundsMin.Y) * volume.InvLeafCellHeight), 0, volume.TotalVoxelsY - 1);
        cz = Math.Clamp((int)MathF.Floor((clampedZ - volume.BoundsMin.Z) * volume.InvLeafCellSize),   0, volume.TotalVoxelsZ - 1);

        if (!volume.IsSolidVoxel(cx, cy, cz))
        {
            return volume.VoxelToWorldCenter(cx, cy, cz);
        }

        var maxRx = Math.Max(0,     (int)MathF.Ceiling(halfExtents.X * volume.InvLeafCellSize));
        var maxRy = Math.Max(0,     (int)MathF.Ceiling(halfExtents.Y * volume.InvLeafCellHeight));
        var maxRz = Math.Max(0,     (int)MathF.Ceiling(halfExtents.Z * volume.InvLeafCellSize));
        var maxR  = Math.Max(maxRx, Math.Max(maxRy, maxRz));

        for (var r = 1; r <= maxR; ++r)
        {
            var found      = false;
            var bestDistSq = float.MaxValue;
            var bestPoint  = Vector3.Zero;

            var minX = Math.Max(0, cx               - Math.Min(r,         maxRx));
            var maxX = Math.Min(volume.TotalVoxelsX - 1, cx + Math.Min(r, maxRx));
            var minY = Math.Max(0, cy               - Math.Min(r,         maxRy));
            var maxY = Math.Min(volume.TotalVoxelsY - 1, cy + Math.Min(r, maxRy));
            var minZ = Math.Max(0, cz               - Math.Min(r,         maxRz));
            var maxZ = Math.Min(volume.TotalVoxelsZ - 1, cz + Math.Min(r, maxRz));

            for (var y = minY; y <= maxY; ++y)
            {
                var onYBorder = Math.Abs(y - cy) == r;

                for (var z = minZ; z <= maxZ; ++z)
                {
                    var onZBorder = Math.Abs(z - cz) == r;

                    for (var x = minX; x <= maxX; ++x)
                    {
                        if (!onYBorder &&
                            !onZBorder &&
                            Math.Abs(x - cx) != r)
                        {
                            continue;
                        }

                        if (volume.IsSolidVoxel(x, y, z))
                        {
                            continue;
                        }

                        var candidate = volume.VoxelToWorldCenter(x, y, z);
                        var distSq    = Vector3.DistanceSquared(point, candidate);

                        if (distSq < bestDistSq)
                        {
                            bestDistSq = distSq;
                            bestPoint  = candidate;
                            found      = true;
                        }
                    }
                }
            }

            if (found)
            {
                return bestPoint;
            }
        }

        return null;
    }

    internal static bool HasLineOfSight
    (
        FlightVolume         volume,
        Vector3              from,
        Vector3              to,
        AvoidanceConstraint? avoidance
    )
    {
        if (avoidance is { IsActive: true } avoid &&
            SegmentIntersectsSphere(from, to, avoid.Center, avoid.Radius))
        {
            return false;
        }

        if (!volume.TryWorldToVoxel(from, out var vx,   out var vy,   out var vz) ||
            !volume.TryWorldToVoxel(to,   out var endX, out var endY, out var endZ))
        {
            return false;
        }

        if (volume.IsSolidVoxel(vx,   vy,   vz) ||
            volume.IsSolidVoxel(endX, endY, endZ))
        {
            return false;
        }

        if (vx == endX &&
            vy == endY &&
            vz == endZ)
        {
            return true;
        }

        var delta = to - from;
        var sx    = MathF.Sign(delta.X);
        var sy    = MathF.Sign(delta.Y);
        var sz    = MathF.Sign(delta.Z);

        var invDx = sx != 0 ?
                        MathF.Abs(volume.LeafCellSize / delta.X) :
                        float.PositiveInfinity;
        var invDy = sy != 0 ?
                        MathF.Abs(volume.LeafCellHeight / delta.Y) :
                        float.PositiveInfinity;
        var invDz = sz != 0 ?
                        MathF.Abs(volume.LeafCellSize / delta.Z) :
                        float.PositiveInfinity;

        var t              = 0f;
        var ddaInitialized = false;
        var nextTx         = 0f;
        var nextTy         = 0f;
        var nextTz         = 0f;

        while (t < 1f)
        {
            var l0X   = vx >> FlightVolume.REGION_VOXEL_SHIFT;
            var l0Y   = vy >> FlightVolume.REGION_VOXEL_SHIFT;
            var l0Z   = vz >> FlightVolume.REGION_VOXEL_SHIFT;
            var l0Val = volume.L0Cells[volume.GetL0Index(l0X, l0Y, l0Z)];

            switch (l0Val)
            {
                case FlightVolume.CELL_SOLID:
                    return false;

                case FlightVolume.CELL_EMPTY:
                {
                    if (l0X == endX >> FlightVolume.REGION_VOXEL_SHIFT &&
                        l0Y == endY >> FlightVolume.REGION_VOXEL_SHIFT &&
                        l0Z == endZ >> FlightVolume.REGION_VOXEL_SHIFT)
                    {
                        return true;
                    }

                    t = AdvanceToBlockExit(from, delta, volume, l0X, l0Y, l0Z, FlightVolume.REGION_VOXEL_DIM, sx, sy, sz, t);

                    if (t >= 1f)
                    {
                        return true;
                    }

                    var nextPos = from + (delta * t);

                    if (!volume.TryWorldToVoxel(nextPos, out vx, out vy, out vz))
                    {
                        return false;
                    }

                    ddaInitialized = false;
                    continue;
                }
            }

            var l1X     = (vx >> FlightVolume.BLOCK_SHIFT) & FlightVolume.BLOCK_MASK;
            var l1Y     = (vy >> FlightVolume.BLOCK_SHIFT) & FlightVolume.BLOCK_MASK;
            var l1Z     = (vz >> FlightVolume.BLOCK_SHIFT) & FlightVolume.BLOCK_MASK;
            var l1Local = FlightVolume.GetLocalIndex(l1X, l1Y, l1Z);
            var l1Val   = volume.L1Cells[((l0Val - 1) * FlightVolume.BLOCK_CELL_COUNT) + l1Local];

            switch (l1Val)
            {
                case FlightVolume.CELL_SOLID:
                    return false;

                case FlightVolume.CELL_EMPTY:
                {
                    var g1X = (l0X * FlightVolume.BLOCK_DIM) + l1X;
                    var g1Y = (l0Y * FlightVolume.BLOCK_DIM) + l1Y;
                    var g1Z = (l0Z * FlightVolume.BLOCK_DIM) + l1Z;

                    if (g1X == endX >> FlightVolume.BLOCK_SHIFT &&
                        g1Y == endY >> FlightVolume.BLOCK_SHIFT &&
                        g1Z == endZ >> FlightVolume.BLOCK_SHIFT)
                    {
                        return true;
                    }

                    t = AdvanceToBlockExit(from, delta, volume, g1X, g1Y, g1Z, FlightVolume.BLOCK_DIM, sx, sy, sz, t);

                    if (t >= 1f)
                    {
                        return true;
                    }

                    var nextPos = from + (delta * t);

                    if (!volume.TryWorldToVoxel(nextPos, out vx, out vy, out vz))
                    {
                        return false;
                    }

                    ddaInitialized = false;
                    continue;
                }
            }

            var bitIndex = FlightVolume.GetLocalIndex(vx & FlightVolume.BLOCK_MASK, vy & FlightVolume.BLOCK_MASK, vz & FlightVolume.BLOCK_MASK);
            var word     = volume.L2Bits[((l1Val - 1) * FlightVolume.LEAF_WORDS_PER_BRICK) + (bitIndex >> 6)];

            if ((word & (1UL << (bitIndex & 63))) != 0UL)
            {
                return false;
            }

            if (vx == endX &&
                vy == endY &&
                vz == endZ)
            {
                return true;
            }

            if (!ddaInitialized)
            {
                nextTx         = ComputeNextAxisT(from.X, delta.X, volume.BoundsMin.X, volume.LeafCellSize,   vx, sx, invDx);
                nextTy         = ComputeNextAxisT(from.Y, delta.Y, volume.BoundsMin.Y, volume.LeafCellHeight, vy, sy, invDy);
                nextTz         = ComputeNextAxisT(from.Z, delta.Z, volume.BoundsMin.Z, volume.LeafCellSize,   vz, sz, invDz);
                ddaInitialized = true;
            }

            if (nextTx <= nextTy &&
                nextTx <= nextTz)
            {
                vx     += sx;
                t      =  nextTx;
                nextTx += invDx;
            }
            else if (nextTy <= nextTz)
            {
                vy     += sy;
                t      =  nextTy;
                nextTy += invDy;
            }
            else
            {
                vz     += sz;
                t      =  nextTz;
                nextTz += invDz;
            }

            if ((uint)vx >= (uint)volume.TotalVoxelsX ||
                (uint)vy >= (uint)volume.TotalVoxelsY ||
                (uint)vz >= (uint)volume.TotalVoxelsZ)
            {
                return false;
            }
        }

        return true;
    }

    internal static bool SegmentIntersectsSphere
    (
        Vector3 a,
        Vector3 b,
        Vector3 center,
        float   radius
    )
    {
        var ab    = b - a;
        var lenSq = ab.LengthSquared();
        var t = lenSq > 1e-6f ?
                    Math.Clamp(Vector3.Dot(center - a, ab) / lenSq, 0f, 1f) :
                    0f;
        var closest = a + (ab * t);
        return Vector3.DistanceSquared(closest, center) < radius * radius;
    }

    private static float AdvanceToBlockExit
    (
        Vector3      from,
        Vector3      delta,
        FlightVolume volume,
        int          blockX,
        int          blockY,
        int          blockZ,
        int          voxelsPerBlock,
        int          sx,
        int          sy,
        int          sz,
        float        currentT
    )
    {
        var sizeX = voxelsPerBlock * volume.LeafCellSize;
        var sizeY = voxelsPerBlock * volume.LeafCellHeight;
        var sizeZ = voxelsPerBlock * volume.LeafCellSize;

        var tx = ComputeBlockBoundaryT(from.X, delta.X, volume.BoundsMin.X, sizeX, blockX, sx);
        var ty = ComputeBlockBoundaryT(from.Y, delta.Y, volume.BoundsMin.Y, sizeY, blockY, sy);
        var tz = ComputeBlockBoundaryT(from.Z, delta.Z, volume.BoundsMin.Z, sizeZ, blockZ, sz);

        var exitT = MathF.Min(tx, MathF.Min(ty, tz));
        return MathF.Max(exitT + 1e-5f, currentT + 1e-5f);
    }

    private static float ComputeBlockBoundaryT
    (
        float origin,
        float dir,
        float boundsMin,
        float blockSize,
        int   blockIndex,
        int   step
    )
    {
        if (step == 0)
        {
            return float.PositiveInfinity;
        }

        var boundary = step > 0 ?
                           boundsMin + ((blockIndex + 1) * blockSize) :
                           boundsMin + (blockIndex       * blockSize);
        return (boundary - origin) / dir;
    }

    private static float ComputeNextAxisT
    (
        float origin,
        float dir,
        float boundsMin,
        float cellSize,
        int   voxel,
        int   step,
        float fallback
    )
    {
        if (step == 0)
        {
            return fallback;
        }

        var boundary = step > 0 ?
                           boundsMin + ((voxel + 1) * cellSize) :
                           boundsMin + (voxel       * cellSize);
        return (boundary - origin) / dir;
    }
}
