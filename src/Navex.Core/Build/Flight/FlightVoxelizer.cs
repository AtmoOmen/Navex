using System.Buffers;
using System.Numerics;
using System.Runtime.InteropServices;
using Navex.Core.Build.Abstractions;
using Navex.Core.Build.Enums;
using Navex.Core.Build.Ground;
using Navex.Core.Build.Models;
using Navex.Core.Data.Flight;
using Navex.Core.Geometry;
using Navex.Core.World;

namespace Navex.Core.Build.Flight;

internal static class FlightVoxelizer
{
    private readonly record struct RegionJob
    (
        MeshPart     Part,
        MeshInstance Instance,
        AABB         WorldBounds
    );

    private sealed class RegionBuildResult
    (
        int      l0Value,
        int[]?   l1Cells,
        ulong[]? l2Bits
    )
    {
        public int L0Value { get; } = l0Value;

        public int[]? L1Cells { get; } = l1Cells;

        public ulong[]? L2Bits { get; } = l2Bits;
    }

    private readonly record struct GridSpec
    (
        Vector3 BoundsMin,
        float   LeafCellSize,
        float   LeafCellHeight,
        float   InvLeafCellSize,
        float   InvLeafCellHeight,
        float   ClearanceRadius,
        float   ClearanceHeight,
        float   RegionSizeX,
        float   RegionSizeY,
        float   RegionSizeZ,
        int     L0CountX,
        int     L0CountY,
        int     L0CountZ
    );

    public static FlightVolume Build
    (
        BuildScene              scene,
        FlightBuildOptions      options,
        IBuildProgressReporter? progress,
        CancellationToken       cancel
    )
    {
        var spec    = CreateGridSpec(options);
        var l0Total = spec.L0CountX * spec.L0CountY * spec.L0CountZ;
        var buckets = BucketScene(scene, spec, l0Total);

        var activeRegions = new List<int>();

        for (var i = 0; i < l0Total; ++i)
        {
            if (buckets[i] is { Count: > 0 })
            {
                activeRegions.Add(i);
            }
        }

        activeRegions.Sort((lhs, rhs) => buckets[rhs]!.Count.CompareTo(buckets[lhs]!.Count));

        var results   = new RegionBuildResult?[activeRegions.Count];
        var completed = 0;

        if (activeRegions.Count > 0)
        {
            var parallelOptions = new ParallelOptions
            {
                MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount),
                CancellationToken      = cancel
            };

            Parallel.For
            (
                0,
                activeRegions.Count,
                parallelOptions,
                index =>
                {
                    var l0Index = activeRegions[index];
                    DecodeL0Index(l0Index, spec.L0CountX, spec.L0CountZ, out var l0X, out var l0Y, out var l0Z);
                    results[index] = BuildRegion(l0X, l0Y, l0Z, buckets[l0Index]!, spec);

                    var done = Interlocked.Increment(ref completed);
                    progress?.Report(done / (double)activeRegions.Count * 0.75d);
                }
            );
        }
        else
        {
            progress?.Report(0.75d);
        }

        var l0Cells     = new int[l0Total];
        var l1BlockList = new List<int[]>();
        var l2WordCount = 0;

        for (var i = 0; i < activeRegions.Count; ++i)
        {
            var region = results[i];

            if (region == null)
            {
                continue;
            }

            var l0Index = activeRegions[i];

            if (region.L1Cells == null)
            {
                l0Cells[l0Index] = region.L0Value;
                continue;
            }

            var l1BlockIndex = l1BlockList.Count;
            l0Cells[l0Index] = l1BlockIndex + 1;
            l1BlockList.Add(region.L1Cells);

            if (region.L2Bits != null)
            {
                l2WordCount += region.L2Bits.Length;
            }
        }

        var l1Cells      = new int[l1BlockList.Count * FlightVolume.BLOCK_CELL_COUNT];
        var l2Bits       = new ulong[l2WordCount];
        var l2BrickCount = 0;

        for (var i = 0; i < activeRegions.Count; ++i)
        {
            var region = results[i];

            if (region?.L1Cells == null)
            {
                continue;
            }

            var l0Index      = activeRegions[i];
            var l1BlockIndex = l0Cells[l0Index] - 1;
            var l1Base       = l1BlockIndex * FlightVolume.BLOCK_CELL_COUNT;
            var srcL1        = region.L1Cells;

            for (var local = 0; local < FlightVolume.BLOCK_CELL_COUNT; ++local)
            {
                var val = srcL1[local];
                l1Cells[l1Base + local] = val > 0 ?
                                              val + l2BrickCount :
                                              val;
            }

            if (region.L2Bits is { Length: > 0 } srcL2)
            {
                Array.Copy(srcL2, 0, l2Bits, l2BrickCount * FlightVolume.LEAF_WORDS_PER_BRICK, srcL2.Length);
                l2BrickCount += srcL2.Length / FlightVolume.LEAF_WORDS_PER_BRICK;
            }
        }

        return new
        (
            spec.BoundsMin,
            spec.LeafCellSize,
            spec.LeafCellHeight,
            spec.L0CountX,
            spec.L0CountY,
            spec.L0CountZ,
            l0Cells,
            l1Cells,
            l2Bits
        );
    }

    private static GridSpec CreateGridSpec
    (
        FlightBuildOptions options
    )
    {
        if (!float.IsFinite(options.LeafCellSize)   ||
            options.LeafCellSize <= 0f              ||
            !float.IsFinite(options.LeafCellHeight) ||
            options.LeafCellHeight <= 0f)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "LeafCellSize 与 LeafCellHeight 必须是有限正数");
        }

        var padY            = MathF.Max(0f,                          options.VerticalPadding);
        var clearanceRadius = MathF.Max(options.LeafCellSize * 0.5f, options.ClearanceRadius);
        var clearanceHeight = MathF.Max(options.LeafCellHeight,      options.ClearanceHeight);
        var boundsMin       = new Vector3(WorldBounds.MIN, WorldBounds.MIN - padY, WorldBounds.MIN);
        var extentY         = WorldBounds.EXTENT + (2f * padY);
        var regionSizeX     = options.LeafCellSize   * FlightVolume.REGION_VOXEL_DIM;
        var regionSizeY     = options.LeafCellHeight * FlightVolume.REGION_VOXEL_DIM;
        var regionSizeZ     = options.LeafCellSize   * FlightVolume.REGION_VOXEL_DIM;
        var l0CountX        = Math.Max(1, (int)MathF.Ceiling(WorldBounds.EXTENT / regionSizeX));
        var l0CountY        = Math.Max(1, (int)MathF.Ceiling(extentY            / regionSizeY));
        var l0CountZ        = Math.Max(1, (int)MathF.Ceiling(WorldBounds.EXTENT / regionSizeZ));

        return new
        (
            boundsMin,
            options.LeafCellSize,
            options.LeafCellHeight,
            1f / options.LeafCellSize,
            1f / options.LeafCellHeight,
            clearanceRadius,
            clearanceHeight,
            regionSizeX,
            regionSizeY,
            regionSizeZ,
            l0CountX,
            l0CountY,
            l0CountZ
        );
    }

    private static List<RegionJob>?[] BucketScene
    (
        BuildScene scene,
        GridSpec   spec,
        int        l0Total
    )
    {
        var buckets = new List<RegionJob>?[l0Total];
        var invX    = 1f / spec.RegionSizeX;
        var invY    = 1f / spec.RegionSizeY;
        var invZ    = 1f / spec.RegionSizeZ;
        var maxPosX = spec.BoundsMin.X + (spec.L0CountX * spec.RegionSizeX);
        var maxPosY = spec.BoundsMin.Y + (spec.L0CountY * spec.RegionSizeY);
        var maxPosZ = spec.BoundsMin.Z + (spec.L0CountZ * spec.RegionSizeZ);

        foreach (var mesh in scene.Meshes.Values)
        {
            foreach (var instance in mesh.Instances)
            {
                foreach (var part in mesh.Parts)
                {
                    if (part.Vertices.Count   == 0 ||
                        part.Primitives.Count == 0)
                    {
                        continue;
                    }

                    var rawBounds = GroundRasterizer.TransformBounds(instance.WorldTransform, part.LocalBounds);
                    var worldBounds = new AABB
                    (
                        new(rawBounds.Min.X - spec.ClearanceRadius, rawBounds.Min.Y                  - spec.ClearanceHeight, rawBounds.Min.Z - spec.ClearanceRadius),
                        new(rawBounds.Max.X + spec.ClearanceRadius, rawBounds.Max.Y, rawBounds.Max.Z + spec.ClearanceRadius)
                    );

                    if (worldBounds.Max.X < spec.BoundsMin.X ||
                        worldBounds.Min.X > maxPosX          ||
                        worldBounds.Max.Y < spec.BoundsMin.Y ||
                        worldBounds.Min.Y > maxPosY          ||
                        worldBounds.Max.Z < spec.BoundsMin.Z ||
                        worldBounds.Min.Z > maxPosZ)
                    {
                        continue;
                    }

                    var minX = Math.Clamp((int)MathF.Floor((worldBounds.Min.X - spec.BoundsMin.X) * invX), 0, spec.L0CountX - 1);
                    var maxX = Math.Clamp((int)MathF.Floor((worldBounds.Max.X - spec.BoundsMin.X) * invX), 0, spec.L0CountX - 1);
                    var minY = Math.Clamp((int)MathF.Floor((worldBounds.Min.Y - spec.BoundsMin.Y) * invY), 0, spec.L0CountY - 1);
                    var maxY = Math.Clamp((int)MathF.Floor((worldBounds.Max.Y - spec.BoundsMin.Y) * invY), 0, spec.L0CountY - 1);
                    var minZ = Math.Clamp((int)MathF.Floor((worldBounds.Min.Z - spec.BoundsMin.Z) * invZ), 0, spec.L0CountZ - 1);
                    var maxZ = Math.Clamp((int)MathF.Floor((worldBounds.Max.Z - spec.BoundsMin.Z) * invZ), 0, spec.L0CountZ - 1);

                    var job = new RegionJob(part, instance, worldBounds);

                    for (var y = minY; y <= maxY; ++y)
                    {
                        var yBase = y * spec.L0CountZ;

                        for (var z = minZ; z <= maxZ; ++z)
                        {
                            var rowBase = (yBase + z) * spec.L0CountX;

                            for (var x = minX; x <= maxX; ++x)
                            {
                                var idx = rowBase + x;
                                buckets[idx] ??= [];
                                buckets[idx]!.Add(job);
                            }
                        }
                    }
                }
            }
        }

        return buckets;
    }

    private static RegionBuildResult BuildRegion
    (
        int             l0X,
        int             l0Y,
        int             l0Z,
        List<RegionJob> jobs,
        GridSpec        spec
    )
    {
        var regMinX = spec.BoundsMin.X + (l0X * spec.RegionSizeX);
        var regMinY = spec.BoundsMin.Y + (l0Y * spec.RegionSizeY);
        var regMinZ = spec.BoundsMin.Z + (l0Z * spec.RegionSizeZ);
        var regMaxX = regMinX          + spec.RegionSizeX;
        var regMaxY = regMinY          + spec.RegionSizeY;
        var regMaxZ = regMinZ          + spec.RegionSizeZ;

        var l1Cells    = new int[FlightVolume.BLOCK_CELL_COUNT];
        var l2Bricks   = new List<ulong[]>();
        var halfHeight = spec.ClearanceHeight * 0.5f;
        var halfExtent = new Vector3(spec.ClearanceRadius, halfHeight, spec.ClearanceRadius);
        var jobSpan    = CollectionsMarshal.AsSpan(jobs);

        foreach (ref readonly var job in jobSpan)
        {
            if (job.WorldBounds.Max.X < regMinX ||
                job.WorldBounds.Min.X > regMaxX ||
                job.WorldBounds.Max.Y < regMinY ||
                job.WorldBounds.Min.Y > regMaxY ||
                job.WorldBounds.Max.Z < regMinZ ||
                job.WorldBounds.Min.Z > regMaxZ)
            {
                continue;
            }

            var vertices   = job.Part.VertexSpan;
            var primitives = job.Part.PrimitiveSpan;
            var worldVerts = ArrayPool<Vector3>.Shared.Rent(vertices.Length);

            try
            {
                var transform = job.Instance.WorldTransform;

                for (var i = 0; i < vertices.Length; ++i)
                {
                    worldVerts[i] = transform.TransformCoordinate(vertices[i]);
                }

                foreach (ref readonly var prim in primitives)
                {
                    var flags = job.Instance.GetPrimitiveFlags(prim);

                    if ((flags & (PrimitiveFlags.Ignore | PrimitiveFlags.FlyThrough)) != 0)
                    {
                        continue;
                    }

                    var v0 = worldVerts[prim.V1];
                    var v1 = worldVerts[prim.V2];
                    var v2 = worldVerts[prim.V3];

                    var triMin = Vector3.Min(v0, Vector3.Min(v1, v2));
                    var triMax = Vector3.Max(v0, Vector3.Max(v1, v2));

                    if (triMax.X + spec.ClearanceRadius < regMinX ||
                        triMin.X - spec.ClearanceRadius > regMaxX ||
                        triMax.Y                        < regMinY ||
                        triMin.Y - spec.ClearanceHeight > regMaxY ||
                        triMax.Z + spec.ClearanceRadius < regMinZ ||
                        triMin.Z - spec.ClearanceRadius > regMaxZ)
                    {
                        continue;
                    }

                    var minVx = Math.Clamp
                        ((int)MathF.Floor((triMin.X - spec.ClearanceRadius - regMinX) * spec.InvLeafCellSize), 0, FlightVolume.REGION_VOXEL_DIM - 1);
                    var maxVx = Math.Clamp
                        ((int)MathF.Floor((triMax.X + spec.ClearanceRadius - regMinX) * spec.InvLeafCellSize), 0, FlightVolume.REGION_VOXEL_DIM - 1);
                    var minVy = Math.Clamp
                        ((int)MathF.Floor((triMin.Y - spec.ClearanceHeight - regMinY) * spec.InvLeafCellHeight), 0, FlightVolume.REGION_VOXEL_DIM - 1);
                    var maxVy = Math.Clamp((int)MathF.Floor((triMax.Y - regMinY) * spec.InvLeafCellHeight), 0, FlightVolume.REGION_VOXEL_DIM - 1);
                    var minVz = Math.Clamp
                        ((int)MathF.Floor((triMin.Z - spec.ClearanceRadius - regMinZ) * spec.InvLeafCellSize), 0, FlightVolume.REGION_VOXEL_DIM - 1);
                    var maxVz = Math.Clamp
                        ((int)MathF.Floor((triMax.Z + spec.ClearanceRadius - regMinZ) * spec.InvLeafCellSize), 0, FlightVolume.REGION_VOXEL_DIM - 1);

                    for (var vy = minVy; vy <= maxVy; ++vy)
                    {
                        var boxCenterY = regMinY + ((vy + 0.5f) * spec.LeafCellHeight) + halfHeight;

                        for (var vz = minVz; vz <= maxVz; ++vz)
                        {
                            var centerZ = regMinZ + ((vz + 0.5f) * spec.LeafCellSize);

                            for (var vx = minVx; vx <= maxVx; ++vx)
                            {
                                var l1Local = FlightVolume.GetLocalIndex
                                    (vx >> FlightVolume.BLOCK_SHIFT, vy >> FlightVolume.BLOCK_SHIFT, vz >> FlightVolume.BLOCK_SHIFT);
                                var l1Val   = l1Cells[l1Local];
                                var bitIdx  = FlightVolume.GetLocalIndex(vx & FlightVolume.BLOCK_MASK, vy & FlightVolume.BLOCK_MASK, vz & FlightVolume.BLOCK_MASK);
                                var wordIdx = bitIdx >> 6;
                                var bitMask = 1UL    << (bitIdx & 63);

                                if (l1Val                                    > 0 &&
                                    (l2Bricks[l1Val - 1][wordIdx] & bitMask) != 0UL)
                                {
                                    continue;
                                }

                                var center = new Vector3(regMinX + ((vx + 0.5f) * spec.LeafCellSize), boxCenterY, centerZ);

                                if (!TriangleIntersectsBox(v0, v1, v2, center, halfExtent))
                                {
                                    continue;
                                }

                                if (l1Val == FlightVolume.CELL_EMPTY)
                                {
                                    l2Bricks.Add(new ulong[FlightVolume.LEAF_WORDS_PER_BRICK]);
                                    l1Val            = l2Bricks.Count;
                                    l1Cells[l1Local] = l1Val;
                                }

                                l2Bricks[l1Val - 1][wordIdx] |= bitMask;
                            }
                        }
                    }
                }
            }
            finally
            {
                ArrayPool<Vector3>.Shared.Return(worldVerts);
            }
        }

        if (l2Bricks.Count == 0)
        {
            return new(FlightVolume.CELL_EMPTY, null, null);
        }

        var compactedL2 = new List<ulong>(l2Bricks.Count * FlightVolume.LEAF_WORDS_PER_BRICK);
        var allEmpty    = true;
        var allSolid    = true;

        for (var local = 0; local < FlightVolume.BLOCK_CELL_COUNT; ++local)
        {
            var val = l1Cells[local];

            if (val == FlightVolume.CELL_EMPTY)
            {
                allSolid = false;
                continue;
            }

            var brick      = l2Bricks[val - 1];
            var brickEmpty = true;
            var brickSolid = true;

            for (var w = 0; w < FlightVolume.LEAF_WORDS_PER_BRICK; ++w)
            {
                var word = brick[w];

                if (word != 0UL)
                {
                    brickEmpty = false;
                }

                if (word != ulong.MaxValue)
                {
                    brickSolid = false;
                }
            }

            if (brickEmpty)
            {
                l1Cells[local] = FlightVolume.CELL_EMPTY;
                allSolid       = false;
            }
            else if (brickSolid)
            {
                l1Cells[local] = FlightVolume.CELL_SOLID;
                allEmpty       = false;
            }
            else
            {
                allEmpty = false;
                allSolid = false;
                var newBrickIdx = (compactedL2.Count / FlightVolume.LEAF_WORDS_PER_BRICK) + 1;
                l1Cells[local] = newBrickIdx;

                for (var w = 0; w < FlightVolume.LEAF_WORDS_PER_BRICK; ++w)
                {
                    compactedL2.Add(brick[w]);
                }
            }
        }

        if (allEmpty)
        {
            return new(FlightVolume.CELL_EMPTY, null, null);
        }

        if (allSolid)
        {
            return new(FlightVolume.CELL_SOLID, null, null);
        }

        return new
        (
            1,
            l1Cells,
            compactedL2.Count > 0 ?
                [.. compactedL2] :
                null
        );
    }

    private static bool TriangleIntersectsBox
    (
        Vector3 v0,
        Vector3 v1,
        Vector3 v2,
        Vector3 boxCenter,
        Vector3 boxHalfSize
    )
    {
        var a = v0 - boxCenter;
        var b = v1 - boxCenter;
        var c = v2 - boxCenter;

        var e0 = b - a;
        var e1 = c - b;
        var e2 = a - c;

        if (!AxisTestX(e0.Z, e0.Y, MathF.Abs(e0.Z), MathF.Abs(e0.Y), a, c, boxHalfSize) ||
            !AxisTestY(e0.Z, e0.X, MathF.Abs(e0.Z), MathF.Abs(e0.X), a, c, boxHalfSize) ||
            !AxisTestZ(e0.Y, e0.X, MathF.Abs(e0.Y), MathF.Abs(e0.X), b, c, boxHalfSize))
        {
            return false;
        }

        if (!AxisTestX(e1.Z, e1.Y, MathF.Abs(e1.Z), MathF.Abs(e1.Y), a, c, boxHalfSize) ||
            !AxisTestY(e1.Z, e1.X, MathF.Abs(e1.Z), MathF.Abs(e1.X), a, c, boxHalfSize) ||
            !AxisTestZ(e1.Y, e1.X, MathF.Abs(e1.Y), MathF.Abs(e1.X), a, b, boxHalfSize))
        {
            return false;
        }

        if (!AxisTestX(e2.Z, e2.Y, MathF.Abs(e2.Z), MathF.Abs(e2.Y), a, b, boxHalfSize) ||
            !AxisTestY(e2.Z, e2.X, MathF.Abs(e2.Z), MathF.Abs(e2.X), a, b, boxHalfSize) ||
            !AxisTestZ(e2.Y, e2.X, MathF.Abs(e2.Y), MathF.Abs(e2.X), b, c, boxHalfSize))
        {
            return false;
        }

        if (MathF.Min(a.X, MathF.Min(b.X, c.X)) > boxHalfSize.X  ||
            MathF.Max(a.X, MathF.Max(b.X, c.X)) < -boxHalfSize.X ||
            MathF.Min(a.Y, MathF.Min(b.Y, c.Y)) > boxHalfSize.Y  ||
            MathF.Max(a.Y, MathF.Max(b.Y, c.Y)) < -boxHalfSize.Y ||
            MathF.Min(a.Z, MathF.Min(b.Z, c.Z)) > boxHalfSize.Z  ||
            MathF.Max(a.Z, MathF.Max(b.Z, c.Z)) < -boxHalfSize.Z)
        {
            return false;
        }

        var normal = Vector3.Cross(e0, e1);
        var d      = Vector3.Dot(normal, a);
        var r      = (boxHalfSize.X * MathF.Abs(normal.X)) + (boxHalfSize.Y * MathF.Abs(normal.Y)) + (boxHalfSize.Z * MathF.Abs(normal.Z));
        return MathF.Abs(d) <= r;
    }

    private static bool AxisTestX
    (
        float   aVal,
        float   bVal,
        float   fa,
        float   fb,
        Vector3 v0,
        Vector3 v2,
        Vector3 half
    )
    {
        var p0  = (aVal * v0.Y) - (bVal * v0.Z);
        var p2  = (aVal * v2.Y) - (bVal * v2.Z);
        var min = MathF.Min(p0, p2);
        var max = MathF.Max(p0, p2);
        var rad = (fa * half.Y) + (fb * half.Z);
        return min <= rad &&
               max >= -rad;
    }

    private static bool AxisTestY
    (
        float   aVal,
        float   bVal,
        float   fa,
        float   fb,
        Vector3 v0,
        Vector3 v2,
        Vector3 half
    )
    {
        var p0  = (-aVal * v0.X) + (bVal * v0.Z);
        var p2  = (-aVal * v2.X) + (bVal * v2.Z);
        var min = MathF.Min(p0, p2);
        var max = MathF.Max(p0, p2);
        var rad = (fa * half.X) + (fb * half.Z);
        return min <= rad &&
               max >= -rad;
    }

    private static bool AxisTestZ
    (
        float   aVal,
        float   bVal,
        float   fa,
        float   fb,
        Vector3 v1,
        Vector3 v2,
        Vector3 half
    )
    {
        var p1  = (aVal * v1.X) - (bVal * v1.Y);
        var p2  = (aVal * v2.X) - (bVal * v2.Y);
        var min = MathF.Min(p1, p2);
        var max = MathF.Max(p1, p2);
        var rad = (fa * half.X) + (fb * half.Y);
        return min <= rad &&
               max >= -rad;
    }

    private static void DecodeL0Index
    (
        int     index,
        int     countX,
        int     countZ,
        out int l0X,
        out int l0Y,
        out int l0Z
    )
    {
        l0X = index % countX;
        var rem = index / countX;
        l0Z = rem % countZ;
        l0Y = rem / countZ;
    }
}
